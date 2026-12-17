using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.InstrumentOperations;

internal static class ConstructTcpFixtureOperation
{
    public static OperationDescriptor Descriptor { get; } = InstrumentOperationDescriptor.Mutating(
        "instrument_operations.construct_tcp_fixture", "Construct TCP Fixture", "ConstructTcpFixture");

    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } =
        [new("resulting_tcp_fixture_item", "Resulting TCP Fixture", WorkerMpValueKind.CollectionItemName)];

    public static IReadOnlyList<OperationOutputContract> LegacyOutputContracts { get; } =
        [new("resulting_tcp_fixture", "Resulting TCP Fixture", WorkerMpValueKind.CollectionItemName)];

    public static WorkerMpCommand CreateCommand(Api.ConstructTcpFixtureRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(Descriptor.OperationId, Descriptor.MpStep,
            [
                new("Requested TCP Fixture", WorkerMpValueKind.CollectionItemName,
                    CollectionItemNameMapper.RequiredItemOrLegacyObject(
                        request.RequestedTcpFixtureItem, "requested_tcp_fixture_item",
                        request.RequestedTcpFixture, "requested_tcp_fixture"),
                    "SetCollectionObjectNameArg2"),
                new("Point Match Threshold", WorkerMpValueKind.FloatingPoint,
                    new WorkerDoubleValue(request.PointMatchThreshold), "SetDoubleArg"),
                new("Replace Existing TCP Fixture", WorkerMpValueKind.Logical,
                    new WorkerBooleanValue(request.HasReplaceExistingTcpFixture && request.ReplaceExistingTcpFixture), "SetBoolArg")
            ],
            [new("Resulting TCP Fixture", WorkerMpValueKind.CollectionItemName, "GetObjectNameArg", AllowAnyNameType: true)]);
    }

    public static Api.ConstructTcpFixtureResult CreateResult(SuccessfulOperationExecution completed) => new()
    {
        ResultingTcpFixtureItem = CollectionItemNameMapper.ToProtocol(
            completed.Execution.OutputValues[0].RequireValue<WorkerCollectionItemNameValue>()),
        Execution = completed.Details
    };

    // A legacy client can receive only a genuine shared type. Never turn an
    // item-only type into Any or reinterpret its number as an object type.
    // OperationExecutor preserves completed MP evidence if this projection fails.
    public static Api.ConstructTcpFixtureResult CreateLegacyResult(SuccessfulOperationExecution completed)
    {
        var fixture = completed.Execution.OutputValues[0].RequireValue<WorkerCollectionItemNameValue>();
        if (!Enum.IsDefined(fixture.ItemType) ||
            !Enum.TryParse<WorkerObjectTypeValue>(fixture.ItemType.ToString(), out var type))
        {
            throw new InvalidOperationException("The returned item has no legacy object representation.");
        }

        return new()
        {
            ResultingTcpFixture = CollectionObjectNameMapper.ToProtocol(
                new(fixture.CollectionName, fixture.ItemName, type)),
            Execution = completed.Details
        };
    }
}
