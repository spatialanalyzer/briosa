using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Loader;
using Briosa.Cli.CommandLine;
using Briosa.Cli.Engine;
using Briosa.Server.Services;

namespace Briosa.Server.Tests;

/// <summary>
/// The server and the CLI's MCP server build every protocol descriptor at start-up, on
/// one thread, before they serve anything; a descriptor that cannot be built stops them
/// (#537). The failure tests run a fresh copy of Briosa and Google.Protobuf, in which no
/// descriptor exists yet, with the extension cache already corrupt as the race leaves it.
/// </summary>
public sealed class ProtocolDescriptorStartupTests
{
    [Fact]
    public void TheServerBuildsEveryProtocolFile() =>
        Assert.Equal(ProtocolFiles(), ProtocolDescriptors.BuildAll().Select(file => file.Name).Order(StringComparer.Ordinal));

    [Fact]
    public void TheMcpServerBuildsEveryProtocolFile() =>
        Assert.Equal(ProtocolFiles(), ProtocolCatalog.Instance.Files.Select(file => file.Name).Order(StringComparer.Ordinal));

    [Fact]
    public void ADescriptorThatCannotBeBuiltStopsTheServerBeforeItBuildsItsHost()
    {
        var copy = new FreshCopy();
        try
        {
            copy.CorruptExtensionCache();
            using var host = new HostBuildingProbe();
            var entryPoint = copy.LoadFromAssemblyName(new AssemblyName("Briosa.Server")).EntryPoint!;
            string[] arguments =
            [
                $"--Briosa:Endpoint:Port={ReserveLoopbackPort()}",
                "--Briosa:Desktop:Mode=Disabled",
                "--Briosa:Logging:ConsoleEnabled=false"
            ];

            var error = Assert.Throws<TargetInvocationException>(() => entryPoint.Invoke(null, [arguments]));

            Assert.False(host.Building);
            var failure = Assert.IsType<InvalidOperationException>(error.InnerException);
            Assert.Matches(
                @"^Briosa cannot start: the protocol descriptor in 'Briosa\.\w+Reflection' could not be built\.$",
                failure.Message);
            Assert.IsType<TypeInitializationException>(failure.InnerException);
        }
        finally
        {
            copy.Unload();
        }
    }

    [Fact]
    public async Task ADescriptorThatCannotBeBuiltStopsTheMcpServerBeforeItReadsAMessage()
    {
        var copy = new FreshCopy();
        try
        {
            copy.CorruptExtensionCache();
            var cli = copy.LoadFromAssemblyName(new AssemblyName("Briosa.Cli"));
            var hostType = cli.GetType("Briosa.Cli.CommandLine.CliHost", throwOnError: true)!;
            var environment = cli.GetType("Briosa.Cli.Engine.BridgeEnvironment", throwOnError: true)!
                .GetProperty("Default", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
            using var output = new MemoryStream();
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            var inputOpened = false;
            var host = Activator.CreateInstance(hostType, output, error, environment)!;
            hostType.GetProperty("OpenStandardInput")!.SetValue(host, (Func<Stream>)(() =>
            {
                inputOpened = true;
                return Stream.Null;
            }));
            var run = cli.GetType("Briosa.Cli.CommandLine.CliApplication", throwOnError: true)!
                .GetMethod("RunAsync", BindingFlags.Public | BindingFlags.Static)!;
            string[] arguments = ["mcp", "--endpoint", $"http://127.0.0.1:{ReserveLoopbackPort()}"];

            var exitCode = await ((Task<int>)run.Invoke(null, [arguments, host, CancellationToken.None])!)
                .ConfigureAwait(true);

            Assert.False(inputOpened);
            Assert.Equal(0, output.Length);
            Assert.Equal("briosa-cli mcp: internal_error (mcp-server-failed)" + Environment.NewLine, error.ToString());
            Assert.Equal(ExitCodes.For(BridgeOutcome.InternalError), exitCode);
        }
        finally
        {
            copy.Unload();
        }
    }

    private static string[] ProtocolFiles()
    {
        var root = Path.Combine(TargetRoot(), "proto");
        return [.. Directory.EnumerateFiles(root, "*.proto", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal)];
    }

    private static string TargetRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Briosa.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory.FullName;
    }

    private static int ReserveLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>
    /// A new copy of Briosa's assemblies and of Google.Protobuf, so that no descriptor
    /// exists yet. Everything else comes from the test's own context.
    /// </summary>
    private sealed class FreshCopy() : AssemblyLoadContext("briosa-protocol-descriptors", isCollectible: true)
    {
        /// <summary>
        /// Leaves the entry for <c>briosa/operation_outcomes.proto</c> in Google.Protobuf
        /// 3.36's extension cache corrupt, as concurrent first builds can, so that the
        /// first generated file that imports it cannot be built.
        /// </summary>
        public void CorruptExtensionCache()
        {
            var cache = LoadFromAssemblyName(new AssemblyName("Google.Protobuf"))
                .GetType("Google.Protobuf.Reflection.FileDescriptor", throwOnError: true)!
                .GetField("allDependedExtensionsCache", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            Assert.IsAssignableFrom<IDictionary>(cache)["briosa/operation_outcomes.proto"] = null;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var path = Path.Combine(AppContext.BaseDirectory, assemblyName.Name + ".dll");
            return (assemblyName.Name == "Google.Protobuf" ||
                    assemblyName.Name?.StartsWith("Briosa.", StringComparison.Ordinal) == true) && File.Exists(path)
                ? LoadFromAssemblyPath(path)
                : null;
        }
    }

    /// <summary>
    /// Records whether a host starts building on this thread, and stops it there, so that
    /// a server that went on would neither listen nor run its hosted services.
    /// </summary>
    private sealed class HostBuildingProbe :
        IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private readonly List<IDisposable> _subscriptions = [];

        public HostBuildingProbe() => _subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));

        public bool Building { get; private set; }

        public void OnNext(DiagnosticListener value)
        {
            // Only this thread's host matters, and only this thread may touch the list:
            // another test building a host calls this while .NET holds its listener lock.
            if (value.Name == "Microsoft.Extensions.Hosting" && Environment.CurrentManagedThreadId == _thread)
            {
                lock (_subscriptions)
                {
                    _subscriptions.Add(value.Subscribe(this));
                }
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key == "HostBuilding" && Environment.CurrentManagedThreadId == _thread)
            {
                Building = true;
                throw new OperationCanceledException("The test stops the host before it is built.");
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void Dispose()
        {
            lock (_subscriptions)
            {
                _subscriptions.ForEach(subscription => subscription.Dispose());
            }
        }
    }
}
