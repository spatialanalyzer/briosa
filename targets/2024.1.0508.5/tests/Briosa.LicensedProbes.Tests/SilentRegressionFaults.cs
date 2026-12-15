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

    public static IReadOnlyDictionary<string, (int Position, Action<SilentRegressionFakeServer> Arrange)> All { get; } =
        new Dictionary<string, (int, Action<SilentRegressionFakeServer>)>(StringComparer.Ordinal)
        {
            ["initial count is zero"] = (1, Reply<Api.GetNumberOfCollectionsResult>(1, static r => r.TotalCount = 0)),
            ["initial count is negative"] = (1, Reply<Api.GetNumberOfCollectionsResult>(1, static r => r.TotalCount = -1)),
            ["initial count is above the bound"] = (1, Reply<Api.GetNumberOfCollectionsResult>(1, static r => r.TotalCount = 9)),
            ["initial name is blank"] = (2, Reply<Api.GetIthCollectionNameResult>(2, static r => r.ResultantName = " ")),
            ["initial enumeration ignores the index"] = (2, Reply<Api.GetIthCollectionNameResult>(2, static r => r.ResultantName = "Main")),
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

            ["point is written with Y and Z swapped"] = (13, Request<Api.ConstructPointInWorkingCoordinatesRequest>(1, static r =>
                (r.WorkingCoordinates.Y, r.WorkingCoordinates.Z) = (r.WorkingCoordinates.Z, r.WorkingCoordinates.Y))),
            ["last point loses its sign"] = (13, Request<Api.ConstructPointInWorkingCoordinatesRequest>(5, static r => r.WorkingCoordinates.Y = 6.5)),
            ["scalar X reads Y"] = (13, Reply<Api.GetPointCoordinateResult>(1, static r => r.XValue = r.YValue)),
            ["scalar Y reads Z"] = (13, Reply<Api.GetPointCoordinateResult>(1, static r => r.YValue = r.ZValue)),
            ["scalar Z reads X"] = (13, Reply<Api.GetPointCoordinateResult>(1, static r => r.ZValue = r.XValue)),
            ["vector X reads Y"] = (13, Reply<Api.GetPointCoordinateResult>(5, static r => r.VectorRepresentation.X = r.VectorRepresentation.Y)),
            ["vector Y reads Z"] = (13, Reply<Api.GetPointCoordinateResult>(5, static r => r.VectorRepresentation.Y = r.VectorRepresentation.Z)),
            ["vector Z is slightly wrong"] = (13, Reply<Api.GetPointCoordinateResult>(2, static r => r.VectorRepresentation.Z += 1e-4)),
            ["vector Z is absent"] = (13, Reply<Api.GetPointCoordinateResult>(2, static r => r.VectorRepresentation.ClearZ())),
            ["point count misses a point"] = (14, Reply<Api.GetNumberOfPointsInGroupResult>(1, static r => r.TotalCount--)),
            ["point count has another point"] = (14, Reply<Api.GetNumberOfPointsInGroupResult>(1, static r => r.TotalCount++)),
            ["point names miss a point"] = (15, PointNames(static names => names.RemoveAt(4))),
            ["point names repeat a point instead of another"] = (15, PointNames(static names => names[4] = names[0].Clone())),
            ["point names hold a point twice"] = (15, PointNames(static names => names.Add(names[0].Clone()))),
            ["point names lose the collection"] = (15, PointNames(static names => names[1].ClearCollectionName())),
            ["point names have another group"] = (15, PointNames(static names => names[1].GroupName = Other)),
            ["point names change a target"] = (15, PointNames(static names => names[1].TargetName = "p2")),
            ["every point name uses the active collection"] = (15, UseActiveCollectionForPoints),
            ["object list loses the type"] = (16, Objects(1, static names => names[0].ObjectType = Api.ObjectType.Any)),
            ["object list loses the collection"] = (16, Objects(1, static names => names[0].ClearCollectionName())),
            ["object list has another object"] = (16, Objects(1, static names => names.Add(new Api.CollectionObjectName { ObjectName = Other }))),

            ["plane normal is not a unit vector"] = (18, Plane(static r => Scale(r.NormalDirection, 2))),
            ["plane normal is tilted"] = (18, Plane(static r => r.NormalDirection.X += 1e-3)),
            ["plane normal has X and Y swapped"] = (18, Plane(static r =>
                (r.NormalDirection.X, r.NormalDirection.Y) = (r.NormalDirection.Y, r.NormalDirection.X))),
            ["plane normal has one wrong sign"] = (18, Plane(static r => r.NormalDirection.Y = -r.NormalDirection.Y)),
            ["plane normal lacks a component"] = (18, Plane(static r => r.NormalDirection.ClearX())),
            ["plane is parallel but moved"] = (18, Plane(static r => r.PointOnPlane.Z += 1e-3)),
            // Read as zero, the absent components would give a point of the fixture plane.
            ["plane point lacks components that could be zero"] = (18, Plane(static r => r.PointOnPlane = new Api.Vector { X = 42 })),
            ["plane point reads the normal"] = (18, Plane(static r => r.PointOnPlane = r.NormalDirection.Clone())),
            ["plane D is not a number"] = (18, Plane(static r => r.DParameter = double.NaN)),
            ["plane D is infinite"] = (18, Plane(static r => r.DParameter = double.PositiveInfinity)),
            ["fit leaves another plane"] = (19, Objects(2, static names => names.Add(new Api.CollectionObjectName { ObjectName = Other }))),
            ["plane filter returns the point group type"] = (19, Objects(2, static names => names[0].ObjectType = Api.ObjectType.PointGroup)),

            ["frame transform is transposed"] = (21, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => Transpose(r.Transform))),
            ["frame is written transposed"] = (21, Request<Api.ConstructFrameRequest>(1, static r => Transpose(r.TransformInWorkingCoordinates))),
            ["frame rotation alone is transposed"] = (21, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => TransposeRotation(r.Transform))),
            ["frame loses its translation"] = (21, Request<Api.ConstructFrameRequest>(1, static r => r.TransformInWorkingCoordinates.Values[7] = 0)),
            ["frame transform lacks a value"] = (21, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => r.Transform.Values.RemoveAt(15))),
            ["frame transform has another value"] = (21, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => r.Transform.Values.Add(0))),
            ["frame transform has one wrong value"] = (21, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => r.Transform.Values[10] += 1e-4)),
            ["frame transform is not a number"] = (21, Reply<Api.GetWorkingTransformOfObjectFixedXyzResult>(1, static r => r.Transform.Values[0] = double.NaN)),
            ["frame filter returns another type"] = (22, Objects(3, static names => names[0].ObjectType = Api.ObjectType.FrameSet)),

            ["Boolean is stuck at false"] = (24, Reply<Api.GetBooleanVariableResult>(1, static r => r.Value = false)),
            ["Boolean is stuck at true"] = (26, Reply<Api.GetBooleanVariableResult>(2, static r => r.Value = true)),
            ["Boolean is not written again"] = (26, Ignored<Api.SetBooleanVariableRequest>(2)),
            ["integer is cut to 16 bits"] = (28, Request<Api.SetIntegerVariableRequest>(1, static r => r.Value = unchecked((short)r.Value))),
            ["integer loses its sign"] = (28, Reply<Api.GetIntegerVariableResult>(1, static r => r.Value = -r.Value)),
            ["double is cut to single precision"] = (30, Request<Api.SetDoubleVariableRequest>(1, static r => r.Value = (float)r.Value)),
            ["double is not a number"] = (30, Reply<Api.GetDoubleVariableResult>(1, static r => r.Value = double.NaN)),
            ["text ends at the comma"] = (32, Request<Api.SetStringVariableRequest>(1, static r => r.Value = r.Value.Split(',')[0])),
            ["text changes case"] = (32, Reply<Api.GetStringVariableResult>(1, static r => r.Value = r.Value.ToUpperInvariant())),
            ["vector is cut to single precision"] = (34, Request<Api.SetVectorVariableRequest>(1, static r => r.Value.Y = (float)r.Value.Y)),
            ["vector has X and Z swapped"] = (34, Reply<Api.GetVectorVariableResult>(1, static r => (r.Value.X, r.Value.Z) = (r.Value.Z, r.Value.X))),
            ["vector lacks a component"] = (34, Reply<Api.GetVectorVariableResult>(1, static r => r.Value.ClearX())),
            ["text list is sorted"] = (36, Reply<Api.GetStringRefListVariableResult>(1, static r => Replace(r.Value, r.Value.Order(StringComparer.OrdinalIgnoreCase)))),
            ["text list splits at the comma"] = (36, Reply<Api.GetStringRefListVariableResult>(1, static r =>
                Replace(r.Value, r.Value.SelectMany(static text => text.Split(", "))))),
            ["text list loses its last entry"] = (36, Request<Api.SetStringRefListVariableRequest>(1, static r => r.Value.RemoveAt(2))),
            ["double list is sorted"] = (38, Reply<Api.GetNamedDoubleListVariableResult>(1, static r => Replace(r.DoubleListVariable, r.DoubleListVariable.Order()))),
            ["double list is cut to single precision"] = (38, Request<Api.SetNamedDoubleListVariableRequest>(1, static r =>
                r.DoubleListVariable[2] = (float)r.DoubleListVariable[2])),
            ["double list loses its last entry"] = (38, Reply<Api.GetNamedDoubleListVariableResult>(1, static r => r.DoubleListVariable.RemoveAt(3))),
            ["double list has another entry"] = (38, Reply<Api.GetNamedDoubleListVariableResult>(1, static r => r.DoubleListVariable.Add(0.125))),
            ["minimum reads the first entry"] = (39, Reply<Api.GetNamedDoubleListVariableMinMaxResult>(1, static r => r.MinimumValue = 4.5)),
            ["maximum reads the last entry"] = (39, Reply<Api.GetNamedDoubleListVariableMinMaxResult>(1, static r => r.MaximumValue = 0.125)),
            ["transform variable is cut to single precision"] = (41, Request<Api.SetTransformVariableRequest>(1, static r =>
                r.Value.Values[7] = (float)r.Value.Values[7])),
            ["transform variable is transposed"] = (41, Reply<Api.GetTransformVariableResult>(1, static r => Transpose(r.Value))),

            ["origin reads the bottom row"] = (42, Decomposed(static r => r.Origin = new Api.Vector { X = 0, Y = 0, Z = 0 })),
            ["X axis reads the first row"] = (42, Decomposed(static r => r.XAxis = new Api.Vector { X = 2d / 7, Y = 3d / 7, Z = 6d / 7 })),
            ["Y axis reads the Z axis"] = (42, Decomposed(static r => r.YAxis = r.ZAxis.Clone())),
            ["Z axis is reversed"] = (42, Decomposed(static r => Scale(r.ZAxis, -1))),
            ["point variable names another point"] = (44, Reply<Api.GetPointNameVariableResult>(1, static r => r.Value.TargetName = "P1")),
            ["point variable loses the collection"] = (44, Request<Api.SetPointNameVariableRequest>(1, static r => r.Value.ClearCollectionName())),
            ["point list variable loses an entry"] = (46, Request<Api.SetPointNameRefListVariableRequest>(1, static r => r.Value.RemoveAt(0))),
            ["point list variable repeats an entry"] = (46, Reply<Api.GetPointNameRefListVariableResult>(1, static r => r.Value[1] = r.Value[0].Clone())),
            ["object list variable loses a type"] = (48, Reply<Api.GetCollectionObjectRefListVariableResult>(1, static r => r.Value[2].ObjectType = Api.ObjectType.Any)),
            ["object list variable swaps two types"] = (48, Request<Api.SetCollectionObjectRefListVariableRequest>(1, static r =>
                (r.Value[1].ObjectType, r.Value[2].ObjectType) = (r.Value[2].ObjectType, r.Value[1].ObjectType))),
            ["object list variable loses an entry"] = (48, Reply<Api.GetCollectionObjectRefListVariableResult>(1, static r => r.Value.RemoveAt(1)))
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

    private static Action<SilentRegressionFakeServer> Plane(Action<Api.GetPlanePropertiesResult> alter) => Reply(1, alter);

    private static Action<SilentRegressionFakeServer> Decomposed(Action<Api.DecomposeTransformIntoVectorsOriginAndAxesResult> alter) => Reply(1, alter);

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
