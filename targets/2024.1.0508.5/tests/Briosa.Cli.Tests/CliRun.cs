using System.Text;
using System.Text.Json.Nodes;
using Briosa.Cli.CommandLine;
using Briosa.Cli.Engine;
using Microsoft.Win32.SafeHandles;

namespace Briosa.Cli.Tests;

/// <summary>Runs the real CLI entry point in process and captures what it wrote.</summary>
internal sealed class CliRun
{
    private CliRun(int exitCode, byte[] standardOutput, string standardError)
    {
        ExitCode = exitCode;
        StandardOutputBytes = standardOutput;
        StandardOutput = Encoding.UTF8.GetString(standardOutput);
        StandardError = standardError;
        Envelope = JsonNode.Parse(StandardOutput)!.AsObject();
    }

    public int ExitCode { get; }

    public byte[] StandardOutputBytes { get; }

    public string StandardOutput { get; }

    public string StandardError { get; }

    public JsonObject Envelope { get; }

    public string Outcome => Envelope["outcome"]!.GetValue<string>();

    public string? DiagnosticCode => Envelope["failure"]?["diagnostic_code"]?.GetValue<string>();

    public JsonObject Data => Envelope["data"]!.AsObject();

    public JsonObject Execution => Envelope["execution"]!.AsObject();

    /// <summary>
    /// The longest one run may take before its test fails. The CLI sets no default
    /// deadline on an MP call, so a run whose fake server never answered would otherwise
    /// wait, and hold the whole assembly, forever. A run here takes well under a second;
    /// the longest bounded wait inside one is two 15-second discovery deadlines and a
    /// 5-second connect timeout.
    /// </summary>
    internal const int BoundSeconds = 60;

    /// <summary>
    /// How long a run that missed <see cref="BoundSeconds"/> gets, from the moment it is
    /// cancelled, for the cancellation callbacks and the run itself to end.
    /// </summary>
    internal const int CleanupSeconds = 30;

    private const string Holds = "An MP call has no default deadline, so a fake server that never answers holds the run.";

    // Runs abandoned still running after a timeout, so that a later failure says so.
    private static int _abandonedRuns;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The streams and the token source are disposed when the run ends, which can be after this returns.")]
    public static async Task<CliRun> RunAsync(IReadOnlyList<string> arguments, BridgeEnvironment? environment = null,
        CancellationToken cancellationToken = default)
    {
        var output = new MemoryStream();
        var error = new StringWriter();
        // The CLI sees the caller's token through a test-owned one, which is cancelled
        // only after the run has missed its bound; until then the run is unchanged.
        var harness = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var cancelled = Task.CompletedTask;
        // On the thread pool, so the bound also covers synchronous work before the CLI's first await.
        var run = Task.Run(() => CliApplication.RunAsync(arguments,
            new CliHost(output, error, environment ?? TestEnvironment.Shared.Environment), harness.Token),
            CancellationToken.None);
        try
        {
            var exitCode = await run.WaitAsync(TimeSpan.FromSeconds(BoundSeconds), CancellationToken.None)
                .ConfigureAwait(true);
            return new CliRun(exitCode, output.ToArray(), error.ToString());
        }
        catch (TimeoutException exception)
        {
            // The timeout stays the test's failure. One deadline, started before the
            // cancellation, covers both its callbacks and the run's end, so neither a callback
            // blocked on a lock nor a stalled synchronous step, such as a file flush, holds
            // the test past it.
            var deadline = Task.Delay(TimeSpan.FromSeconds(CleanupSeconds), CancellationToken.None);
            cancelled = harness.CancelAsync();
            var cleanup = Task.WhenAll(cancelled, run);
            if (await Task.WhenAny(cleanup, deadline).ConfigureAwait(true) == cleanup)
            {
                throw new TimeoutException($"A CLI run did not finish within {BoundSeconds} seconds; it was cancelled " +
                    $"and then ended.{StillRunning(Volatile.Read(ref _abandonedRuns))} {Holds}", exception);
            }

            // In process the run cannot be stopped: only a process boundary, a child process
            // to end and wait for, would guarantee that it releases what it holds. It is left
            // running, and this failure and every later timeout say so.
            var abandoned = Interlocked.Increment(ref _abandonedRuns);
            _ = run.ContinueWith(static _ => Interlocked.Decrement(ref _abandonedRuns), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw new TimeoutException($"A CLI run did not finish within {BoundSeconds} seconds and had not ended " +
                $"{CleanupSeconds} seconds after it was cancelled. It was abandoned still running and may still hold files " +
                "it created, such as an --output or spill file, so a later failure in this assembly may come from it." +
                $"{StillRunning(abandoned)} {Holds}", exception);
        }
        finally
        {
            // Whenever the run and its cancellation end, their outcomes are observed and only
            // then are the streams and the token source disposed, so a late reply never
            // writes to a disposed stream.
            var cancellation = cancelled;
            _ = Task.WhenAll(run, cancellation).ContinueWith(ended =>
            {
                _ = ended.Exception;
                _ = run.Exception;
                _ = cancellation.Exception;
                output.Dispose();
                error.Dispose();
                harness.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private static string StillRunning(int abandoned) => abandoned == 0
        ? string.Empty
        : $" {abandoned} abandoned CLI run(s) in this assembly are still running and may still hold files.";
}

/// <summary>A per-test spill directory and file system.</summary>
internal sealed class TestEnvironment : IDisposable
{
    private TestEnvironment(string root, IResultFileSystem files, Func<byte[], byte[]>? sha256)
    {
        Root = root;
        SpillDirectory = Path.Combine([root, .. SpillComponents]);
        Environment = new BridgeEnvironment(files, root, SpillComponents, TimeProvider.System, sha256);
    }

    /// <summary>The managed directories below the test root, as below %LOCALAPPDATA%.</summary>
    public static IReadOnlyList<string> SpillComponents { get; } = ["Briosa", "cli", "results"];

    public string Root { get; }

    public string SpillDirectory { get; }

    public BridgeEnvironment Environment { get; }

    /// <summary>For tests that never deliver a result to a file.</summary>
    public static TestEnvironment Shared { get; } = Create();

    public static TestEnvironment Create(IResultFileSystem? files = null, Func<byte[], byte[]>? sha256 = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "briosa-cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return new TestEnvironment(root, files ?? ResultFileSystem.Instance, sha256);
    }

    public string[] SpilledFiles() =>
        Directory.Exists(SpillDirectory) ? Directory.GetFiles(SpillDirectory) : [];

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Where a <see cref="FailingWriteFileSystem"/> makes a result file fail.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Maintainability", "CA1515:Consider making public types internal",
    Justification = "xUnit theories take it as a parameter of their public test methods.")]
public enum WriteFault
{
    /// <summary>The write fails before any byte reaches the file.</summary>
    BeforeAnyByte,

    /// <summary>Three bytes reach the file, then the write fails.</summary>
    AfterPrefix,

    /// <summary>Three bytes reach the file and it is made read-only, so the operating system refuses to remove it, then the write fails.</summary>
    AfterPrefixUnremovable,

    /// <summary>The whole result reaches the file, then the flush to disk fails.</summary>
    AtFlush,

    /// <summary>The whole result reaches the file and is flushed, then the close fails.</summary>
    AtClose,

    /// <summary>The whole result reaches the file, but reading it back through its handle fails.</summary>
    ReadBack
}

/// <summary>A file system whose result files fail at one point, to prove how each failure is delivered.</summary>
internal sealed class FailingWriteFileSystem(Func<string, bool> failsFor, WriteFault fault = WriteFault.BeforeAnyByte)
    : IResultFileSystem
{
    public ResultFile CreateNew(string path) => For(path).CreateNew(path);

    public ResultFile CreatePrivate(string baseDirectory, IReadOnlyList<string> components, string fileName) =>
        For(Path.Combine([baseDirectory, .. components, fileName])).CreatePrivate(baseDirectory, components, fileName);

    private ResultFileSystem For(string path) =>
        failsFor(path) ? new ResultFileSystem(io: new FailingIo(fault)) : ResultFileSystem.Instance;

    private sealed class FailingIo(WriteFault fault) : IResultFileIo
    {
        private static SystemResultFileIo Real => SystemResultFileIo.Instance;

        public void Write(SafeFileHandle file, ReadOnlySpan<byte> bytes, long offset)
        {
            switch (fault)
            {
                case WriteFault.BeforeAnyByte:
                    throw new IOException("There is not enough space on the disk.");
                case WriteFault.AfterPrefix or WriteFault.AfterPrefixUnremovable:
                    Real.Write(file, bytes[..Math.Min(3, bytes.Length)], offset);
                    if (fault == WriteFault.AfterPrefixUnremovable)
                    {
                        File.SetAttributes(file, FileAttributes.ReadOnly);
                    }

                    throw new IOException("There is not enough space on the disk.");
                default:
                    Real.Write(file, bytes, offset);
                    break;
            }
        }

        public long GetLength(SafeFileHandle file) => Real.GetLength(file);

        public int Read(SafeFileHandle file, Span<byte> buffer, long offset) =>
            fault == WriteFault.ReadBack ? throw new IOException("The read failed.") : Real.Read(file, buffer, offset);

        public void FlushToDisk(SafeFileHandle file)
        {
            Real.FlushToDisk(file);
            if (fault == WriteFault.AtFlush)
            {
                throw new IOException("The flush failed.");
            }
        }

        public void DeleteOnClose(SafeFileHandle file) => Real.DeleteOnClose(file);

        public void Close(SafeFileHandle file)
        {
            Real.Close(file);
            if (fault == WriteFault.AtClose)
            {
                throw new IOException("The close failed.");
            }
        }
    }
}

/// <summary>
/// Puts a new, empty file at a reservation's path the moment the CLI closes the
/// reservation's handle, as a concurrent process could. A release that deletes by
/// name after closing would delete that file; one that deletes through the handle
/// cannot.
/// </summary>
internal sealed class ReplacingFileSystem : IResultFileSystem
{
    public ResultFile CreateNew(string path) => new ResultFileSystem(io: new ReplacingIo(path)).CreateNew(path);

    public ResultFile CreatePrivate(string baseDirectory, IReadOnlyList<string> components, string fileName) =>
        ResultFileSystem.Instance.CreatePrivate(baseDirectory, components, fileName);

    private sealed class ReplacingIo(string path) : IResultFileIo
    {
        private static SystemResultFileIo Real => SystemResultFileIo.Instance;

        public void Write(SafeFileHandle file, ReadOnlySpan<byte> bytes, long offset) => Real.Write(file, bytes, offset);

        public long GetLength(SafeFileHandle file) => Real.GetLength(file);

        public int Read(SafeFileHandle file, Span<byte> buffer, long offset) => Real.Read(file, buffer, offset);

        public void FlushToDisk(SafeFileHandle file) => Real.FlushToDisk(file);

        public void DeleteOnClose(SafeFileHandle file) => Real.DeleteOnClose(file);

        public void Close(SafeFileHandle file)
        {
            Real.Close(file);
            // The handle is closed: someone else now creates a file of the same name.
            File.WriteAllBytes(path, []);
        }
    }
}
