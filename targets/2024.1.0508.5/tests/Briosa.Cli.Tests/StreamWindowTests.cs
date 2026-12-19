using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Briosa.Cli.Engine;

namespace Briosa.Cli.Tests;

/// <summary>
/// The CLI grants every response an HTTP/2 stream window larger than the largest
/// unary response it accepts, so the server never waits on that window in the middle of
/// such a response. With the ASP.NET Core 10.0.15 runtime that earlier servers shipped,
/// such a wait could leave the next response on the connection unsent
/// (dotnet/aspnetcore#70124). In local runs that left the MP call <c>call</c> sends right
/// after the capability listing without an answer; the hang in #467 is attributed to it
/// by its symptoms, not by a trace. The CLI keeps the window, and this test holds,
/// whichever runtime the server ships.
/// </summary>
public sealed class StreamWindowTests
{
    private const int SettingsFrame = 0x4;
    private const int InitialWindowSizeSetting = 0x4;

    [Fact]
    public async Task TheCliGrantsAStreamWindowAboveTheLargestResponseItAccepts()
    {
        // A listener that plays the server only far enough to read what the CLI sends
        // first: the HTTP/2 connection preface and its SETTINGS frame.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = CliRun.RunAsync(["status", "--endpoint", endpoint]);

        uint? window;
        using (var connection = await listener.AcceptTcpClientAsync(timeout.Token))
        {
            window = await ReadInitialWindowSizeAsync(connection.GetStream(), timeout.Token);
        }

        // The connection closed without an answer, so discovery failed and nothing was sent.
        var result = await run;
        Assert.Equal("server_unreachable", result.Outcome);
        const long LargestResponse = BridgeContract.ClientReceiveLimitBytes + 5L;
        Assert.True(window is { } granted && granted > LargestResponse,
            $"The CLI granted a stream window of {window?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "65,535 (the default)"} " +
            $"bytes, not more than the largest response it accepts ({LargestResponse} bytes).");
    }

    // Reads the client connection preface and the client's first SETTINGS frame, and
    // returns its SETTINGS_INITIAL_WINDOW_SIZE, or null when the frame leaves the default.
    private static async Task<uint?> ReadInitialWindowSizeAsync(Stream stream, CancellationToken cancellationToken)
    {
        var preface = new byte[24];
        await stream.ReadExactlyAsync(preface, cancellationToken);
        Assert.Equal("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n"u8.ToArray(), preface);
        var header = new byte[9];
        await stream.ReadExactlyAsync(header, cancellationToken);
        Assert.Equal(SettingsFrame, header[3]);
        var payload = new byte[(header[0] << 16) | (header[1] << 8) | header[2]];
        await stream.ReadExactlyAsync(payload, cancellationToken);
        uint? window = null;
        for (var offset = 0; offset + 6 <= payload.Length; offset += 6)
        {
            if (BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(offset)) == InitialWindowSizeSetting)
            {
                window = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(offset + 2));
            }
        }

        return window;
    }
}
