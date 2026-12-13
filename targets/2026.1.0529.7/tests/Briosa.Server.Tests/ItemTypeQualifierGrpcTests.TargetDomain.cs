using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

// SpatialAnalyzer 2026.1.0529.7 defines Enhanced Cloud in both the item and the object
// domain, at number 10 for an item type and 5 for an object type.
public sealed partial class ItemTypeQualifierGrpcTests
{
    [Theory]
    [MemberData(nameof(ListRouteNames))]
    public async Task ListEntryTypedEnhancedCloudReachesTheSetter(string name)
    {
        var route = ListRoutes()[name];
        var worker = new DispatchRecorder();
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);

        await route.Call(host.Channel, [Entry("A", "E1", (int)Api.ItemType.EnhancedCloud)]).ConfigureAwait(true);

        var list = Assert.Single(Assert.Single(worker.Commands).InputArguments, input => input.Name == route.Label);
        Assert.Equal(WorkerItemTypeValue.EnhancedCloud,
            Assert.Single(Assert.IsType<WorkerCollectionItemNameListValue>(list.Value).Values).ItemType);
        Assert.Contains($"SetCollectionObjectNameRefListArg(\"{route.Label}\", [\"A::E1::Enhanced Cloud\"])",
            ProductionWorkerAdapterRecorder.Record(worker.Commands[0]));
    }

    [Theory]
    [MemberData(nameof(ScalarSlotNames))]
    public async Task ReferenceTypedEnhancedCloudReachesTheSetter(string name)
    {
        var slot = ScalarSlots()[name];
        var worker = new DispatchRecorder();
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        var number = slot.IsItem ? (int)Api.ItemType.EnhancedCloud : (int)Api.ObjectType.EnhancedCloud;

        AssertSlot(slot, await DispatchAsync(worker, () => slot.Call(host.Channel, number)).ConfigureAwait(true),
            "Enhanced Cloud");
    }
}
