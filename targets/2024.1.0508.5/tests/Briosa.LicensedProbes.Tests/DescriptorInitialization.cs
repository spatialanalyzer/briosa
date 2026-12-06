using System.Reflection;
using System.Runtime.CompilerServices;
using Briosa.Protocol;
using Google.Protobuf.Reflection;

namespace Briosa.LicensedProbes.Tests;

/// <summary>
/// Builds every generated protobuf file descriptor of Briosa.Protocol once, on one
/// thread, before any test runs (#533).
/// </summary>
/// <remarks>
/// Google.Protobuf 3.36 writes a static cache without a lock when it first builds
/// a generated file's descriptor (protocolbuffers/protobuf#29696; the upstream fix
/// ships in 3.37.0). xUnit runs test classes in parallel, so two classes that
/// first touched two different generated files at the same moment could corrupt
/// that cache, and the descriptor whose type initializer threw stayed broken for
/// the rest of the run. A module initializer runs before any other code in this
/// assembly, so no test starts until every descriptor exists.
/// </remarks>
internal static class DescriptorInitialization
{
    [ModuleInitializer]
    internal static void BuildEveryDescriptor()
    {
        var files = ProtocolAssembly.MarkerType.Assembly.GetTypes()
            .Select(type => type.GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static))
            .Where(property => property?.PropertyType == typeof(FileDescriptor))
            .OrderBy(property => property!.DeclaringType!.FullName, StringComparer.Ordinal);
        foreach (var file in files)
        {
            _ = file!.GetValue(null);
        }
    }
}
