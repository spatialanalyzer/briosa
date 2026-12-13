using Briosa.Worker.Control;
using Briosa.Worker.Sdk;

namespace Briosa.Worker.Tests;

public sealed class ReferenceListCodecTests
{
    // Exercise the Cartesian product, including consecutive separators around
    // an empty member and interior single colons next to non-ASCII characters.
    [Fact]
    public void EncodableComponentsRoundTripInEveryListFamily()
    {
        string[] valid = ["", " ", "x", "A:B", "C:D:E", "Å:点"];
        foreach (var collection in valid)
        {
            var instrument = new WorkerCollectionInstrumentIdValue(collection, 42);
            Assert.True(SdkReferenceListCodec.TryParseInstrumentIds(Wrap(SdkReferenceListCodec.Format(instrument)), out var instruments));
            Assert.Equal(instrument, Assert.Single(instruments!.Values));

            foreach (var member in valid)
            {
                var group = new WorkerCollectionGroupNameValue(collection, member);
                Assert.True(SdkReferenceListCodec.TryParseGroupNames(Wrap(SdkReferenceListCodec.Format(group)), out var groups));
                Assert.Equal(group, Assert.Single(groups!.Values));

                var vectorGroup = new WorkerCollectionVectorGroupNameValue(collection, member);
                Assert.True(SdkReferenceListCodec.TryParseVectorGroupNames(Wrap(SdkReferenceListCodec.Format(vectorGroup)), out var vectorGroups));
                Assert.Equal(vectorGroup, Assert.Single(vectorGroups!.Values));

                var item = new WorkerCollectionItemNameValue(collection, member, WorkerItemTypeValue.Relationship);
                Assert.True(SdkReferenceListCodec.TryParseItemNames(Wrap(SdkReferenceListCodec.Format(item)), out var items));
                Assert.Equal(item, Assert.Single(items!.Values));

                var obj = new WorkerCollectionObjectNameValue(collection, member, WorkerObjectTypeValue.Plane);
                Assert.True(SdkReferenceListCodec.TryParseObjectNames(Wrap(SdkReferenceListCodec.Format(obj)), out var objects));
                Assert.Equal(obj, Assert.Single(objects!.Values));

                foreach (var name in valid)
                {
                    var point = new WorkerPointNameValue(collection, member, name);
                    Assert.True(SdkReferenceListCodec.TryParsePointNames(Wrap(SdkReferenceListCodec.Format(point)), out var points));
                    Assert.Equal(point, Assert.Single(points!.Values));
                    var vector = new WorkerVectorNameValue(collection, member, name);
                    Assert.True(SdkReferenceListCodec.TryParseVectorNames(Wrap(SdkReferenceListCodec.Format(vector)), out var vectors));
                    Assert.Equal(vector, Assert.Single(vectors!.Values));
                }
            }
        }

        static object Wrap(string text) => SdkReferenceListCodec.ToComValue([text]);
    }

    [Theory]
    [InlineData(":")]
    [InlineData("C:")]
    [InlineData(":G")]
    [InlineData("A::B")]
    [InlineData("A:::B")]
    public void AmbiguousNamesAreRefusedEvenIfTheServerIsBypassed(string name)
    {
        Assert.Throws<ArgumentException>(() => SdkReferenceListCodec.Format(new WorkerPointNameValue(name, "G", "P")));
        Assert.Throws<ArgumentException>(() => SdkReferenceListCodec.Format(new WorkerPointNameValue("C", name, "P")));
        Assert.Throws<ArgumentException>(() => SdkReferenceListCodec.Format(new WorkerPointNameValue("C", "G", name)));
        Assert.Throws<ArgumentException>(() => SdkReferenceListCodec.Format(new WorkerVectorNameValue("C", name, "V")));
        Assert.Throws<ArgumentException>(() => SdkReferenceListCodec.Format(new WorkerCollectionGroupNameValue("C", name)));
        Assert.Throws<ArgumentException>(() => SdkReferenceListCodec.Format(new WorkerCollectionVectorGroupNameValue("C", name)));
        Assert.Throws<ArgumentException>(() => SdkReferenceListCodec.Format(new WorkerCollectionInstrumentIdValue(name, 1)));
        Assert.Throws<ArgumentException>(() => SdkReferenceListCodec.Format(
            new WorkerCollectionObjectNameValue("C", name, WorkerObjectTypeValue.Any)));
        Assert.Throws<ArgumentException>(() => SdkReferenceListCodec.Format(
            new WorkerCollectionItemNameValue("C", name, WorkerItemTypeValue.Any)));
    }
}
