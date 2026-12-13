using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Briosa.Server.Tests;

/// <summary>
/// Runs the real <c>Briosa.Server.exe</c> from the test output. It starts inert: no worker,
/// SDK, or SpatialAnalyzer process is started, and its endpoint is loopback only.
/// </summary>
internal static class InertServerProcess
{
    public static readonly TimeSpan ExitBound = TimeSpan.FromSeconds(60);

    private static readonly string[] InheritedHostSettings =
    [
        "ASPNETCORE_CONTENTROOT", "DOTNET_CONTENTROOT", "ASPNETCORE_URLS", "URLS", "ASPNETCORE_HTTP_PORTS",
        "HTTP_PORTS", "ASPNETCORE_HTTPS_PORTS", "HTTPS_PORTS", "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT"
    ];

    public static string Executable => Path.Combine(AppContext.BaseDirectory, "Briosa.Server.exe");

    public static ProcessStartInfo StartInfo(params string[] arguments)
    {
        var start = new ProcessStartInfo(Executable)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        RemoveInheritedSettings(start, keepDesktopOwnership: false);
        return start;
    }

    /// <summary>The child sees none of this machine's Briosa or host URL settings.</summary>
    public static void RemoveInheritedSettings(ProcessStartInfo start, bool keepDesktopOwnership)
    {
        ArgumentNullException.ThrowIfNull(start);
        foreach (var key in start.Environment.Keys.ToArray())
        {
            var desktopOwnership = key is "BRIOSA_DESKTOP_INSTANCE" or "BRIOSA_DESKTOP_CREDENTIAL" or "Briosa__Desktop__Mode";
            if ((key.StartsWith("Briosa__", StringComparison.OrdinalIgnoreCase) ||
                 key.StartsWith("BRIOSA_", StringComparison.OrdinalIgnoreCase)) && !(keepDesktopOwnership && desktopOwnership))
                start.Environment.Remove(key);
        }
        foreach (var key in InheritedHostSettings) start.Environment.Remove(key);
        start.Environment["Briosa__SpatialAnalyzer__ExecutablePath"] =
            Path.Combine(AppContext.BaseDirectory, "absent", "Spatial Analyzer64.exe");
    }

    public static async Task<InertServerRun> RunToExitAsync(ProcessStartInfo start)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The server did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var bound = new CancellationTokenSource(ExitBound);
        try
        {
            await process.WaitForExitAsync(bound.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (bound.IsCancellationRequested)
        {
            // Only the process this test started.
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().ConfigureAwait(true);
            Assert.Fail($"The server was still running after {ExitBound.TotalSeconds} s.{Environment.NewLine}{await error.ConfigureAwait(true)}");
        }

        return new(process.ExitCode, await output.ConfigureAwait(true), await error.ConfigureAwait(true));
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "TcpListener is deterministically stopped in the finally block.")]
    public static int ReserveLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>The JSONL records the server wrote below <paramref name="directory"/>, in file order.</summary>
    public static IReadOnlyList<(string Name, string? StartupFailure)> ReadEvents(string directory, string? rejectedValue = null)
    {
        if (!Directory.Exists(directory)) return [];
        var events = new List<(string, string?)>();
        foreach (var path in Directory.GetFiles(directory, "briosa-*.jsonl").Order(StringComparer.Ordinal))
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                if (rejectedValue is not null)
                {
                    Assert.DoesNotContain(JsonSerializer.Serialize(rejectedValue), line, StringComparison.Ordinal);
                    if (!int.TryParse(rejectedValue, System.Globalization.CultureInfo.InvariantCulture, out _))
                        Assert.DoesNotContain(rejectedValue, line, StringComparison.Ordinal);
                }
                try
                {
                    using var record = JsonDocument.Parse(line);
                    var properties = record.RootElement.GetProperty("Properties");
                    events.Add((record.RootElement.GetProperty("MessageTemplate").GetString() ?? "",
                        properties.TryGetProperty("StartupFailure", out var failure) ? failure.GetString() : null));
                }
                catch (JsonException)
                {
                    // A record still being written.
                }
            }
        }
        return events;
    }
}

internal sealed record InertServerRun(int ExitCode, string StandardOutput, string StandardError);
