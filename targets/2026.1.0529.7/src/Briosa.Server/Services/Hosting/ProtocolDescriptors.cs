using System.Reflection;
using Briosa.Protocol;
using Google.Protobuf.Reflection;

namespace Briosa.Server.Services;

/// <summary>
/// Builds the descriptor of every generated protocol file at start-up, on one thread,
/// before the server can serve anything (#537).
/// </summary>
/// <remarks>
/// Google.Protobuf 3.36 writes a static cache without a lock the first time it builds a
/// generated file's descriptor (protocolbuffers/protobuf#29696). Built on demand, two
/// first requests could build two files at once, corrupt that cache, and leave a
/// descriptor broken until the server restarts. The other generated files the server
/// uses, such as the gRPC health service's, import nothing and never write the cache.
/// </remarks>
internal static class ProtocolDescriptors
{
    /// <summary>
    /// Builds them all and returns them, or throws, naming the generated type whose
    /// descriptor could not be built.
    /// </summary>
    public static IReadOnlyList<FileDescriptor> BuildAll()
    {
        var files = new List<FileDescriptor>();
        foreach (var property in ProtocolAssembly.MarkerType.Assembly.GetTypes()
            .Select(type => type.GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static))
            .Where(property => property?.PropertyType == typeof(FileDescriptor)))
        {
            try
            {
                files.Add((FileDescriptor)property!.GetValue(null)!);
            }
            catch (TargetInvocationException exception)
            {
                throw new InvalidOperationException(
                    $"Briosa cannot start: the protocol descriptor in '{property!.DeclaringType!.FullName}' could not be built.",
                    exception.InnerException);
            }
        }

        return files;
    }
}
