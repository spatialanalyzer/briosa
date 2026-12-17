using System.Text.Json.Serialization;

namespace Briosa.Worker.Control;

public sealed record WorkerMpOutputArgument(
    string Name,
    WorkerMpValueKind Kind,
    string? SdkBinding = null,
    WorkerObjectTypeValue? ObjectTypeWhenOmitted = null,
    int? ArraySize = null,
    // Some references can store an explicit Any. It never supplies a missing type.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool AllowAnyNameType = false);
