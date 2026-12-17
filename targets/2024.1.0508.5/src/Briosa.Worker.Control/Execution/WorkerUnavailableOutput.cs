using System.Text.Json.Serialization;

namespace Briosa.Worker.Control;

public sealed record WorkerUnavailableOutput : WorkerMpOutputValue
{
    public WorkerUnavailableOutput(
        string name,
        WorkerMpValueKind kind,
        string? diagnosticCode = null,
        WorkerUnavailableOutputReason reason = WorkerUnavailableOutputReason.None)
        : base(name, kind, NameDiagnostic(kind, reason) ?? diagnosticCode)
    {
        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason), "The unavailable-output reason is unknown.");
        }

        Reason = reason;
    }

    // Unlike the worker-local diagnostic code, the reason is part of the private
    // protocol. The default is omitted so ordinary unavailable outputs keep their
    // existing encoding.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public WorkerUnavailableOutputReason Reason { get; }

    public string? NameFailureCode() => NameDiagnostic(Kind, Reason);

    // A value-free code can be reconstructed on either side of the channel.
    // Never forward a worker-local string to describe another output.
    private static string? NameDiagnostic(WorkerMpValueKind kind, WorkerUnavailableOutputReason reason)
    {
        var item = kind == WorkerMpValueKind.CollectionItemName;
        var diagnostic = reason switch
        {
            WorkerUnavailableOutputReason.NameGetterRejected => "sdk-output-getter-rejected",
            WorkerUnavailableOutputReason.NameCollectionMissing => item
                ? "sdk-output-collection-item-collection-missing" : "sdk-output-collection-object-collection-missing",
            WorkerUnavailableOutputReason.NameMissing => item
                ? "sdk-output-collection-item-name-missing" : "sdk-output-collection-object-name-missing",
            WorkerUnavailableOutputReason.NameTypeOmitted => item
                ? "sdk-output-collection-item-type-omitted" : "sdk-output-collection-object-type-omitted",
            WorkerUnavailableOutputReason.NameTypeUnrecognized => item
                ? "sdk-output-collection-item-type-unrecognized" : "sdk-output-collection-object-type-unrecognized",
            _ => null
        };
        if (diagnostic is not null && !item && kind != WorkerMpValueKind.CollectionObjectName)
        {
            throw new ArgumentException("A single-name failure needs a single-name output.", nameof(kind));
        }

        return diagnostic;
    }
}
