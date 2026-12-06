using System.Diagnostics.CodeAnalysis;
using Briosa.Cli.CommandLine;
using Briosa.Cli.Engine;

namespace Briosa.Cli.Mcp;

/// <summary>
/// <c>Briosa.Cli mcp [--endpoint URL] [--max-inline-bytes N]</c>. Standard output is
/// reserved for JSON-RPC from the first byte, so a command line that cannot be used is
/// reported on standard error only, with a value-free line, and standard output stays
/// empty.
/// </summary>
internal static class McpCommand
{
    public const string MaximumInlineBytesOption = "--max-inline-bytes";

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "An unexpected fault ends the server with a value-free line and exit code 1.")]
    public static async Task<int> RunAsync(IReadOnlyList<string> arguments, CliHost host, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        var command = CommandParser.Parse(arguments, out var usageCode);
        if (command is null)
        {
            return await RefuseAsync(host, BridgeOutcome.UsageError, usageCode!).ConfigureAwait(false);
        }

        if (!LoopbackEndpoint.TryParse(command.Option(CommandParser.EndpointOption) ?? LoopbackEndpoint.DefaultText,
                out var endpoint))
        {
            return await RefuseAsync(host, BridgeOutcome.RejectedLocally, "endpoint-not-loopback").ConfigureAwait(false);
        }

        if (!CliApplication.TryReadInteger(command.Option(MaximumInlineBytesOption), 0,
                ResultDelivery.MaximumInlineBytesLimit, McpServerSettings.DefaultMaximumInlineBytes, out var maximumInline))
        {
            return await RefuseAsync(host, BridgeOutcome.UsageError, "usage-invalid-value").ConfigureAwait(false);
        }

        try
        {
            // Every protocol descriptor is built here, on this thread, before the server reads
            // a message: it can work on several tool calls at once (#537).
            _ = ProtocolCatalog.Instance;
            var input = host.OpenStandardInput?.Invoke() ?? Stream.Null;
            await using (input.ConfigureAwait(false))
            {
                return await McpServerHost.RunAsync(input, host.StandardOutput, host.StandardError,
                    new McpServerSettings(endpoint!, host.Environment, maximumInline, ConnectionOptions.Attachment)
                    {
                        Allowed = command.Values(BridgeGrants.Option)
                    },
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            await host.StandardError.WriteLineAsync("briosa-cli mcp: internal_error (mcp-server-failed)").ConfigureAwait(false);
            await host.StandardError.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            return ExitCodes.For(BridgeOutcome.InternalError);
        }
    }

    private static async Task<int> RefuseAsync(CliHost host, BridgeOutcome outcome, string code)
    {
        await host.StandardError.WriteLineAsync("briosa-cli mcp: " + BridgeOutcomes.Name(outcome) + " (" + code + ")")
            .ConfigureAwait(false);
        await host.StandardError.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        return ExitCodes.For(outcome);
    }
}
