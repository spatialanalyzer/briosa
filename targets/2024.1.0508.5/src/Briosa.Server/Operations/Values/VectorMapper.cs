using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.Values;

internal static class VectorMapper
{
    public static WorkerVectorValue Required(Api.Vector? value, string fieldName)
    {
        if (value is null)
        {
            throw RequestFieldViolation.Required(fieldName);
        }

        // Each coordinate is required. A present 0 is sent as given.
        return new(
            RequiredValueMapper.Double(value.HasX, value.X, RequestFieldViolation.Path(fieldName, "x")).Value,
            RequiredValueMapper.Double(value.HasY, value.Y, RequestFieldViolation.Path(fieldName, "y")).Value,
            RequiredValueMapper.Double(value.HasZ, value.Z, RequestFieldViolation.Path(fieldName, "z")).Value);
    }

    public static Api.Vector ToProtocol(WorkerVectorValue value) => new() { X = value.X, Y = value.Y, Z = value.Z };
}
