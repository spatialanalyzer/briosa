using Google.Protobuf.Collections;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

/// <summary>
/// One wrong SpatialAnalyzer or codec behavior for each assertion of the Silent regression sweep. A
/// setter fault changes the request before the model applies it; a getter fault changes the reply.
/// The position is the step that has to see it.
/// </summary>
internal static class SilentRegressionFaults
{
    private const string Other = "Other";

    private const double Huge = 1L << 60;

    public static IReadOnlyDictionary<string, (int Position, Action<SilentRegressionFakeServer> Arrange)> All { get; } =
        new Dictionary<string, (int, Action<SilentRegressionFakeServer>)>(StringComparer.Ordinal)
        {
            ["initial count is zero"] = (1, Reply<Api.GetNumberOfCollectionsResult>(1, static r => r.TotalCount = 0)),
            ["initial count is negative"] = (1, Reply<Api.GetNumberOfCollectionsResult>(1, static r => r.TotalCount = -1)),
            ["initial count is above the bound"] = (1, Reply<Api.GetNumberOfCollectionsResult>(1, static r => r.TotalCount = 9)),
            ["initial name is blank"] = (2, Reply<Api.GetIthCollectionNameResult>(2, static r => r.ResultantName = " ")),
            ["initial enumeration ignores the index"] = (2, Reply<Api.GetIthCollectionNameResult>(2, static r => r.ResultantName = "Main")),
            ["initial name is empty"] = (2, Reply<Api.GetIthCollectionNameResult>(1, static r => r.ResultantName = string.Empty)),
            ["initial active collection is unknown"] = (3, Reply<Api.GetActiveCollectionNameResult>(1, static r => r.CurrentlyActiveCollectionName = Other)),
            ["initial active collection has another case"] = (3, Reply<Api.GetActiveCollectionNameResult>(1, static r => r.CurrentlyActiveCollectionName = "main")),

            ["second collection is not constructed"] = (6, Ignored<Api.ConstructCollectionRequest>(2)),
            ["count includes another collection"] = (6, Reply<Api.GetNumberOfCollectionsResult>(2, static r => r.TotalCount++)),
            ["first collection name is cut"] = (7, Request<Api.ConstructCollectionRequest>(1, static r => r.CollectionName.Name = r.CollectionName.Name[..8])),
            ["second collection name is cut"] = (7, Request<Api.ConstructCollectionRequest>(2, static r => r.CollectionName.Name = r.CollectionName.Name[..8])),
            ["an earlier collection was renamed"] = (7, Reply<Api.GetIthCollectionNameResult>(3, static r => r.ResultantName = "Renamed")),
            ["later enumeration repeats a name"] = (7, Reply<Api.GetIthCollectionNameResult>(6, static r => r.ResultantName = "Main")),
            ["make-default is sent as true"] = (8, Request<Api.ConstructCollectionRequest>(2, static r => r.MakeDefaultCollection = true)),

            ["collection is not selected"] = (10, Ignored<Api.SetOrConstructDefaultCollectionRequest>(1)),
            ["selection constructs another collection"] = (10, Request<Api.SetOrConstructDefaultCollectionRequest>(1, static r => r.CollectionName.Name = Other)),
            ["active name has another case"] = (10, Reply<Api.GetActiveCollectionNameResult>(3, static r =>
                r.CurrentlyActiveCollectionName = "silent" + r.CurrentlyActiveCollectionName[6..])),
            ["selection also constructs a collection"] = (11, Reply<Api.GetNumberOfCollectionsResult>(3, static r => r.TotalCount++)),

            ["Boolean is stuck at false"] = (13, Reply<Api.GetBooleanVariableResult>(1, static r => r.Value = false)),
            ["Boolean is stuck at true"] = (15, Reply<Api.GetBooleanVariableResult>(2, static r => r.Value = true)),
            ["Boolean is not written again"] = (15, Ignored<Api.SetBooleanVariableRequest>(2)),
            ["integer is cut to 16 bits"] = (17, Request<Api.SetIntegerVariableRequest>(1, static r => r.Value = unchecked((short)r.Value))),
            ["integer loses its sign"] = (17, Reply<Api.GetIntegerVariableResult>(1, static r => r.Value = -r.Value)),
            ["double is cut to single precision"] = (19, Request<Api.SetDoubleVariableRequest>(1, static r => r.Value = (float)r.Value)),
            ["double is not a number"] = (19, Reply<Api.GetDoubleVariableResult>(1, static r => r.Value = double.NaN)),
            ["text ends at the comma"] = (21, Request<Api.SetStringVariableRequest>(1, static r => r.Value = r.Value.Split(',')[0])),
            ["text changes case"] = (21, Reply<Api.GetStringVariableResult>(1, static r => r.Value = r.Value.ToUpperInvariant())),
            ["vector is cut to single precision"] = (23, Request<Api.SetVectorVariableRequest>(1, static r => r.Value.Y = (float)r.Value.Y)),
            ["vector has X and Z swapped"] = (23, Reply<Api.GetVectorVariableResult>(1, static r => (r.Value.X, r.Value.Z) = (r.Value.Z, r.Value.X))),
            ["vector lacks a component"] = (23, Reply<Api.GetVectorVariableResult>(1, static r => r.Value.ClearX())),
            ["text list is sorted"] = (25, Reply<Api.GetStringRefListVariableResult>(1, static r => Replace(r.Value, r.Value.Order(StringComparer.OrdinalIgnoreCase)))),
            ["text list splits at the comma"] = (25, Reply<Api.GetStringRefListVariableResult>(1, static r =>
                Replace(r.Value, r.Value.SelectMany(static text => text.Split(", "))))),
            ["text list loses its last entry"] = (25, Request<Api.SetStringRefListVariableRequest>(1, static r => r.Value.RemoveAt(2))),
            ["double list is sorted"] = (27, Reply<Api.GetNamedDoubleListVariableResult>(1, static r => Replace(r.DoubleListVariable, r.DoubleListVariable.Order()))),
            ["double list is cut to single precision"] = (27, Request<Api.SetNamedDoubleListVariableRequest>(1, static r =>
                r.DoubleListVariable[2] = (float)r.DoubleListVariable[2])),
            ["double list loses its last entry"] = (27, Reply<Api.GetNamedDoubleListVariableResult>(1, static r => r.DoubleListVariable.RemoveAt(3))),
            ["double list has another entry"] = (27, Reply<Api.GetNamedDoubleListVariableResult>(1, static r => r.DoubleListVariable.Add(0.125))),
            ["minimum reads the first entry"] = (28, Reply<Api.GetNamedDoubleListVariableMinMaxResult>(1, static r => r.MinimumValue = 4.5)),
            ["maximum reads the last entry"] = (28, Reply<Api.GetNamedDoubleListVariableMinMaxResult>(1, static r => r.MaximumValue = 0.125)),
            ["transform variable is cut to single precision"] = (30, Request<Api.SetTransformVariableRequest>(1, static r =>
                r.Value.Values[7] = (float)r.Value.Values[7])),
            ["transform variable is transposed"] = (30, Reply<Api.GetTransformVariableResult>(1, static r => Transpose(r.Value))),

            ["point is written with Y and Z swapped"] = (36, Request<Api.ConstructPointInWorkingCoordinatesRequest>(1, static r =>
                (r.WorkingCoordinates.Y, r.WorkingCoordinates.Z) = (r.WorkingCoordinates.Z, r.WorkingCoordinates.Y))),
            ["last point loses its sign"] = (36, Request<Api.ConstructPointInWorkingCoordinatesRequest>(5, static r => r.WorkingCoordinates.Y = 6.5)),
            ["scalar X reads Y"] = (36, Reply<Api.GetPointCoordinateResult>(1, static r => r.XValue = r.YValue)),
            ["scalar Y reads Z"] = (36, Reply<Api.GetPointCoordinateResult>(1, static r => r.YValue = r.ZValue)),
            ["scalar Z reads X"] = (36, Reply<Api.GetPointCoordinateResult>(1, static r => r.ZValue = r.XValue)),
            ["vector X reads Y"] = (36, Reply<Api.GetPointCoordinateResult>(5, static r => r.VectorRepresentation.X = r.VectorRepresentation.Y)),
            ["vector Y reads Z"] = (36, Reply<Api.GetPointCoordinateResult>(5, static r => r.VectorRepresentation.Y = r.VectorRepresentation.Z)),
            ["vector Z is slightly wrong"] = (36, Reply<Api.GetPointCoordinateResult>(2, static r => r.VectorRepresentation.Z += 1e-4)),
            ["vector Z is absent"] = (36, Reply<Api.GetPointCoordinateResult>(2, static r => r.VectorRepresentation.ClearZ())),
            ["point count misses a point"] = (37, Reply<Api.GetNumberOfPointsInGroupResult>(1, static r => r.TotalCount--)),
            ["point count has another point"] = (37, Reply<Api.GetNumberOfPointsInGroupResult>(1, static r => r.TotalCount++)),
            ["point names miss a point"] = (38, PointNames(static names => names.RemoveAt(4))),
            ["point names repeat a point instead of another"] = (38, PointNames(static names => names[4] = names[0].Clone())),
            ["point names hold a point twice"] = (38, PointNames(static names => names.Add(names[0].Clone()))),
            ["point names lose the collection"] = (38, PointNames(static names => names[1].ClearCollectionName())),
            ["point names have another group"] = (38, PointNames(static names => names[1].GroupName = Other)),
            ["point names change a target"] = (38, PointNames(static names => names[1].TargetName = "p2")),
            ["every point name uses the active collection"] = (38, UseActiveCollectionForPoints),
            ["object list loses the type"] = (39, Objects(1, static names => names[0].ObjectType = Api.ObjectType.Any)),
            ["object list loses the collection"] = (39, Objects(1, static names => names[0].ClearCollectionName())),
            ["object list has another object"] = (39, Objects(1, static names => names.Add(new Api.CollectionObjectName { ObjectName = Other }))),

            ["point variable names another point"] = (41, Reply<Api.GetPointNameVariableResult>(1, static r => r.Value.TargetName = "P1")),
            ["point variable loses the collection"] = (41, Request<Api.SetPointNameVariableRequest>(1, static r => r.Value.ClearCollectionName())),
            ["second point is written with X and Y swapped"] = (43, Request<Api.ConstructPointInWorkingCoordinatesRequest>(6, static r =>
                (r.WorkingCoordinates.X, r.WorkingCoordinates.Y) = (r.WorkingCoordinates.Y, r.WorkingCoordinates.X))),
            ["second point reads the point of the same name"] = (43, Request<Api.GetPointCoordinateRequest>(6, static r => r.PointName = FirstPoint(r.PointName))),
            ["point list variable loses an entry"] = (45, Request<Api.SetPointNameRefListVariableRequest>(1, static r => r.Value.RemoveAt(0))),
            ["point list variable repeats an entry"] = (45, Reply<Api.GetPointNameRefListVariableResult>(1, static r => r.Value[1] = r.Value[0].Clone())),
            ["point list is written with the first collection"] = (45, Request<Api.SetPointNameRefListVariableRequest>(1, static r => UseFirst(r.Value, collection: true, group: false))),
            ["point list is written with the first group"] = (45, Request<Api.SetPointNameRefListVariableRequest>(1, static r => UseFirst(r.Value, collection: false, group: true))),
            ["point list is read with the first collection"] = (45, Reply<Api.GetPointNameRefListVariableResult>(1, static r => UseFirst(r.Value, collection: true, group: false))),
            ["point list is read with the first group"] = (45, Reply<Api.GetPointNameRefListVariableResult>(1, static r => UseFirst(r.Value, collection: false, group: true))),
            ["point list is read with the first collection and group"] = (45, Reply<Api.GetPointNameRefListVariableResult>(1, static r => UseFirst(r.Value, collection: true, group: true))),

            ["plane normal is not a unit vector"] = (47, Plane(static r => Scale(r.NormalDirection, 2))),
            ["plane normal is tilted"] = (47, Plane(static r => r.NormalDirection.X += 1e-3)),
            ["plane normal has X and Y swapped"] = (47, Plane(static r =>
                (r.NormalDirection.X, r.NormalDirection.Y) = (r.NormalDirection.Y, r.NormalDirection.X))),
            ["plane normal has one wrong sign"] = (47, Plane(static r => r.NormalDirection.Y = -r.NormalDirection.Y)),
            ["plane normal lacks a component"] = (47, Plane(static r => r.NormalDirection.ClearX())),
            ["plane is parallel but moved"] = (47, Plane(static r => r.PointOnPlane.Z += 1e-3)),
            // Read as zero, the absent components would give a point of the fixture plane.
            ["plane point lacks components that could be zero"] = (47, Plane(static r => r.PointOnPlane = new Api.Vector { X = 42 })),
            ["plane point reads the normal"] = (47, Plane(static r => r.PointOnPlane = r.NormalDirection.Clone())),
            ["plane D is not a number"] = (47, Plane(static r => r.DParameter = double.NaN)),
            ["plane D is infinite"] = (47, Plane(static r => r.DParameter = double.PositiveInfinity)),
            // Every coordinate is so large that the fixture disappears in the rounding. The parts cancel to
            // zero, not to the constant of the plane.
            ["plane point is huge and its parts cancel"] = (47, Plane(static r => r.PointOnPlane = Position(3 * Huge, 2 * Huge, -2 * Huge))),
            // Here the plane equation itself rounds to its constant. The exact sum is 83.5.
            ["plane point is too large to be checked"] = (47, Plane(static r => r.PointOnPlane = Position(9.5, 4503599627370500, -2251799813685239.25))),
            ["a tilted normal hides a plane point beside the plane"] = (47, Plane(static r => Tilt(r, besideThePlane: true))),
            ["a tilted normal moves the plane off the points"] = (47, Plane(static r => Tilt(r, besideThePlane: false))),
            ["wildcard returns an unexpected plane"] = (48, Objects(2, static names => names.Add(new Api.CollectionObjectName { ObjectName = Other }))),
            ["plane filter returns the point group type"] = (48, Objects(2, static names => names[0].ObjectType = Api.ObjectType.PointGroup)),

            ["origin reads the bottom row"] = (49, Decomposed(static r => r.Origin = new Api.Vector { X = 0, Y = 0, Z = 0 })),
            ["X axis reads the first row"] = (49, Decomposed(static r => r.XAxis = new Api.Vector { X = 2d / 7, Y = 3d / 7, Z = 6d / 7 })),
            ["Y axis reads the Z axis"] = (49, Decomposed(static r => r.YAxis = r.ZAxis.Clone())),
            ["Z axis is reversed"] = (49, Decomposed(static r => Scale(r.ZAxis, -1))),
            ["frame transform is transposed"] = (51, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => Transpose(r.Transform))),
            ["frame is written transposed"] = (51, Request<Api.ConstructFrameRequest>(1, static r => Transpose(r.TransformInWorkingCoordinates))),
            ["frame rotation alone is transposed"] = (51, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => TransposeRotation(r.Transform))),
            ["frame loses its translation"] = (51, Request<Api.ConstructFrameRequest>(1, static r => r.TransformInWorkingCoordinates.Values[7] = 0)),
            ["frame transform lacks a value"] = (51, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => r.Transform.Values.RemoveAt(15))),
            ["frame transform has another value"] = (51, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => r.Transform.Values.Add(0))),
            ["frame transform has one wrong value"] = (51, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => r.Transform.Values[10] += 1e-4)),
            ["frame transform is not a number"] = (51, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => r.Transform.Values[0] = double.NaN)),
            ["frame filter returns another type"] = (52, Objects(3, static names => names[0].ObjectType = Api.ObjectType.FrameSet)),

            ["object list variable loses a type"] = (54, Reply<Api.GetCollectionObjectRefListVariableResult>(1, static r => r.Value[2].ObjectType = Api.ObjectType.Any)),
            ["object list variable swaps two types"] = (54, Request<Api.SetCollectionObjectRefListVariableRequest>(1, static r =>
                (r.Value[1].ObjectType, r.Value[2].ObjectType) = (r.Value[2].ObjectType, r.Value[1].ObjectType))),
            ["object list variable loses an entry"] = (54, Reply<Api.GetCollectionObjectRefListVariableResult>(1, static r => r.Value.RemoveAt(1))),
            ["object list is written with the first collection"] = (54, Request<Api.SetCollectionObjectRefListVariableRequest>(1, static r => UseFirst(r.Value))),
            ["object list is read with the first collection"] = (54, Reply<Api.GetCollectionObjectRefListVariableResult>(1, static r => UseFirst(r.Value))),
            ["item list loses the type"] = (55, Items(static names => names[0].ItemType = Api.ItemType.Any)),
            ["item list loses the collection"] = (55, Items(static names => names[0].ClearCollectionName())),
            ["item list has another item"] = (55, Items(static names => names.Add(new Api.CollectionItemName { ItemName = Other }))),
            ["item type has the number of the object type"] = (55, Items(static names => names[0].ItemType = (Api.ItemType)(int)Api.ObjectType.Plane)),
            ["object variable loses the type"] = (57, Reply<Api.GetCollectionObjectNameVariableResult>(1, static r => r.Value.ObjectType = Api.ObjectType.Any)),
            ["object variable is written without the collection"] = (57, Request<Api.SetCollectionObjectNameVariableRequest>(1, static r => r.Value.ClearCollectionName())),
            ["object variable names another object"] = (57, Reply<Api.GetCollectionObjectNameVariableResult>(1, static r => r.Value.ObjectName = Other))
        };

    /// <summary>Alters the given occurrence of one reply type.</summary>
    public static Action<SilentRegressionFakeServer> Reply<T>(int occurrence, Action<T> alter) => fake =>
    {
        var seen = 0;
        fake.Alter = (_, reply) =>
        {
            if (reply is T typed && ++seen == occurrence)
            {
                alter(typed);
            }
        };
    };

    /// <summary>Changes the given occurrence of one request type before the model applies it.</summary>
    public static Action<SilentRegressionFakeServer> Request<T>(int occurrence, Action<T> distort) => fake =>
    {
        var seen = 0;
        fake.Distort = request =>
        {
            if (request is T typed && ++seen == occurrence)
            {
                distort(typed);
            }

            return true;
        };
    };

    public static void Scale(Api.Vector vector, double factor) =>
        (vector.X, vector.Y, vector.Z) = (vector.X * factor, vector.Y * factor, vector.Z * factor);

    public static void Replace<T>(RepeatedField<T> field, IEnumerable<T> values)
    {
        var copy = values.ToArray();
        field.Clear();
        field.AddRange(copy);
    }

    // SpatialAnalyzer reports success, but the job is unchanged.
    private static Action<SilentRegressionFakeServer> Ignored<T>(int occurrence) => fake =>
    {
        var seen = 0;
        fake.Distort = request => request is not T || ++seen != occurrence;
    };

    private static Action<SilentRegressionFakeServer> PointNames(Action<RepeatedField<Api.PointName>> alter) =>
        Reply<Api.MakePointNameRefListFromGroupResult>(1, reply => alter(reply.ResultantPointNameList));

    private static Action<SilentRegressionFakeServer> Objects(int occurrence, Action<RepeatedField<Api.CollectionObjectName>> alter) =>
        Reply<Api.MakeCollectionObjectNameRefListWildcardSelectionResult>(occurrence, reply => alter(reply.ResultantCollectionObjectNameRefList));

    private static Action<SilentRegressionFakeServer> Items(Action<RepeatedField<Api.CollectionItemName>> alter) =>
        Reply<Api.MakeCollectionItemNameRefListWildcardSelectionResult>(1, reply => alter(reply.ResultantCollectionItemNameRefList));

    private static Action<SilentRegressionFakeServer> Plane(Action<Api.GetPlanePropertiesResult> alter) => Reply(1, alter);

    private static Action<SilentRegressionFakeServer> Decomposed(Action<Api.DecomposeTransformIntoVectorsOriginAndAxesResult> alter) => Reply(1, alter);

    private static Api.Vector Position(double x, double y, double z) => new() { X = x, Y = y, Z = z };

    private static Api.PointName FirstPoint(Api.PointName name) =>
        new() { CollectionName = name.CollectionName.Replace("SILENTA", "SILENTG", StringComparison.Ordinal), GroupName = "SILENTPOINTS", TargetName = name.TargetName };

    // A codec that reads the qualifiers of a list once and gives them to every entry.
    private static void UseFirst(RepeatedField<Api.PointName> names, bool collection, bool group)
    {
        foreach (var name in names)
        {
            name.CollectionName = collection ? names[0].CollectionName : name.CollectionName;
            name.GroupName = group ? names[0].GroupName : name.GroupName;
        }
    }

    private static void UseFirst(RepeatedField<Api.CollectionObjectName> names)
    {
        foreach (var name in names)
        {
            name.CollectionName = names[0].CollectionName;
        }
    }

    // The normal is within its tolerance, but the returned point is so far away that the tilt counts for
    // about 0.18 units. Beside the fixture plane, the reply describes a plane that holds the fixture
    // points. In the fixture plane, it describes one that does not.
    private static void Tilt(Api.GetPlanePropertiesResult plane, bool besideThePlane)
    {
        const double tilt = 2e-7;
        const double distance = 900_000;
        // A direction within the plane.
        var (x, y) = (3 / Math.Sqrt(13), -2 / Math.Sqrt(13));
        var normal = SilentRegressionFixture.Normal;
        var start = SilentRegressionFixture.Points[0].Position;
        plane.NormalDirection = Position(normal.X + tilt * x, normal.Y + tilt * y, normal.Z);
        var offset = besideThePlane ? -distance * tilt : 0;
        plane.PointOnPlane = Position(
            start.X + distance * x + offset * normal.X, start.Y + distance * y + offset * normal.Y, start.Z + offset * normal.Z);
    }

    // A collection name that every setter drops: each read agrees with each write, but the names that
    // come back show the collection SpatialAnalyzer really used.
    private static void UseActiveCollectionForPoints(SilentRegressionFakeServer fake) => fake.Distort = request =>
    {
        switch (request)
        {
            case Api.ConstructPointInWorkingCoordinatesRequest construct:
                construct.PointName.CollectionName = fake.ActiveCollection;
                break;
            case Api.GetPointCoordinateRequest read:
                read.PointName.CollectionName = fake.ActiveCollection;
                break;
            case Api.GetNumberOfPointsInGroupRequest count:
                count.GroupName.CollectionName = fake.ActiveCollection;
                break;
            case Api.MakePointNameRefListFromGroupRequest names:
                names.GroupName.CollectionName = fake.ActiveCollection;
                break;
        }

        return true;
    };

    private static void Transpose(Api.Transform transform)
    {
        var values = transform.Values.ToArray();
        for (var index = 0; index < values.Length; index++)
        {
            transform.Values[index] = values[index % 4 * 4 + index / 4];
        }
    }

    private static void TransposeRotation(Api.Transform transform)
    {
        var values = transform.Values;
        (values[1], values[4]) = (values[4], values[1]);
        (values[2], values[8]) = (values[8], values[2]);
        (values[6], values[9]) = (values[9], values[6]);
    }
}
