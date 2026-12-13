namespace Briosa.Worker.Control;

/// <summary>The SDK joins these components without an escape convention.</summary>
public static class WorkerReferenceComponent
{
    public const string Separator = "::";

    public static bool CanJoin(string? value) =>
        value is not null && !value.StartsWith(':') && !value.EndsWith(':') &&
        !value.Contains(Separator, StringComparison.Ordinal);
}
