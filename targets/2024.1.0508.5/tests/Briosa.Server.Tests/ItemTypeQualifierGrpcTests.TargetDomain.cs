using Api = global::Briosa;

namespace Briosa.Server.Tests;

// SpatialAnalyzer 2024.1.0508.5 has no Enhanced Cloud. The protocol reserves its numbers, 10
// for an item type and 5 for an object type, so a request that sends one fails before dispatch.
public sealed partial class ItemTypeQualifierGrpcTests
{
    private const int ReservedEnhancedCloudItemType = 10;
    private const int ReservedEnhancedCloudObjectType = 5;

    [Theory]
    [MemberData(nameof(ListRouteNames))]
    public async Task ListEntryWithTheReservedEnhancedCloudNumberFailsBeforeDispatch(string name)
    {
        var route = ListRoutes()[name];
        var worker = new DispatchRecorder();
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        await AssertRejectedBeforeDispatchAsync(worker,
            () => route.Call(host.Channel, [MixedEntries[0], Entry("A", "E1", ReservedEnhancedCloudItemType)]),
            $"{route.FieldPath}.item_type", Api.RequestFieldConstraint.SupportedChoice).ConfigureAwait(true);
        Assert.Empty(worker.Commands);
    }

    [Theory]
    [MemberData(nameof(ScalarSlotNames))]
    public async Task ReferenceWithTheReservedEnhancedCloudNumberFailsBeforeDispatch(string name)
    {
        var slot = ScalarSlots()[name];
        var worker = new DispatchRecorder();
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        var number = slot.IsItem ? ReservedEnhancedCloudItemType : ReservedEnhancedCloudObjectType;

        await AssertRejectedBeforeDispatchAsync(worker, () => slot.Call(host.Channel, number),
            slot.TypePath, Api.RequestFieldConstraint.SupportedChoice).ConfigureAwait(true);
        Assert.Empty(worker.Commands);
    }
}
