using Briosa.Worker.Control;

namespace Briosa.Server.Operations.Values;

internal static class JoinedReference
{
    // Only fields combined into a single SDK string need this check. The
    // ordinary single-reference setters pass their components separately.
    public static string Component(string value, string parent, string member)
    {
        if (!WorkerReferenceComponent.CanJoin(value))
            throw RequestFieldViolation.SupportedChoice(RequestFieldViolation.Path(parent, member));

        return value;
    }
}
