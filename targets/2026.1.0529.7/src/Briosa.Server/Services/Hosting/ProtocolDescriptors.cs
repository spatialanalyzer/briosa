using Google.Protobuf.Reflection;
using Api = global::Briosa;

namespace Briosa.Server.Services;

/// <summary>
/// Builds the descriptor of every generated protocol file at start-up, on one thread,
/// before the server can serve anything (#537).
/// </summary>
/// <remarks>
/// Google.Protobuf 3.36 writes a static cache without a lock the first time it builds a
/// generated file's descriptor (protocolbuffers/protobuf#29696). Built on demand, two
/// first requests could build two files at once, corrupt that cache, and leave a
/// descriptor broken until the server restarts. The list names each file, one per
/// <c>.proto</c> file of the protocol, because the server runtime does not use
/// reflection; a test fails when a file is missing. The other generated files the
/// server uses, such as the gRPC health service's, import nothing and never write the
/// cache.
/// </remarks>
internal static class ProtocolDescriptors
{
    /// <summary>
    /// Builds them all and returns them, or throws, naming the generated type whose
    /// descriptor could not be built.
    /// </summary>
    public static IReadOnlyList<FileDescriptor> BuildAll()
    {
        try
        {
            return
            [
                Api.AnalysisOperationsReflection.Descriptor,
                Api.CloudAndMeshOperationsReflection.Descriptor,
                Api.ConstructionOperationsReflection.Descriptor,
                Api.DimensionOperationsReflection.Descriptor,
                Api.DiscoveryReflection.Descriptor,
                Api.EventOperationsReflection.Descriptor,
                Api.FileOperationsReflection.Descriptor,
                Api.GdtOperationsReflection.Descriptor,
                Api.InstrumentOperationsReflection.Descriptor,
                Api.LifecycleReflection.Descriptor,
                Api.MpSubroutinesReflection.Descriptor,
                Api.MpTaskOverviewReflection.Descriptor,
                Api.OperationOutcomesReflection.Descriptor,
                Api.ProcessFlowOperationsReflection.Descriptor,
                Api.RelationshipOperationsReflection.Descriptor,
                Api.ReportingOperationsReflection.Descriptor,
                Api.RobotCalibrationApplianceNodeOperationsReflection.Descriptor,
                Api.RobotOperationsReflection.Descriptor,
                Api.ScaleBarOperationsReflection.Descriptor,
                Api.SpatialAnalyzerValuesReflection.Descriptor,
                Api.UtilityOperationsReflection.Descriptor,
                Api.VariablesReflection.Descriptor,
                Api.VectorOperationsReflection.Descriptor,
                Api.VersionCoordinatesReflection.Descriptor,
                Api.ViewControlReflection.Descriptor
            ];
        }
        catch (TypeInitializationException exception)
        {
            throw new InvalidOperationException(
                $"Briosa cannot start: the protocol descriptor in '{exception.TypeName}' could not be built.",
                exception);
        }
    }
}
