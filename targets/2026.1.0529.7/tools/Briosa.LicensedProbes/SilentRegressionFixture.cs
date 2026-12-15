using Api = global::Briosa;

namespace Briosa.LicensedProbes;

/// <summary>
/// The scratch names of one sweep. A new token is drawn for every sweep, so no name is ever used
/// twice, and none depends on the fixture of another probe.
/// </summary>
internal sealed class SilentRegressionNames
{
    private readonly string _token = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();

    /// <summary>
    /// The scratch collection the sweep makes active. The sweep constructs only the second point group
    /// in it, and it is not the collection constructed last, so a collection name that was dropped on
    /// the way is visible.
    /// </summary>
    public string ActiveCollection => "SILENTA" + _token;

    /// <summary>The scratch collection that holds every other object the sweep constructs. It is never active.</summary>
    public string GeometryCollection => "SILENTG" + _token;

    public string Variable(string kind) => "SILENTV" + kind + _token;

    public Api.CollectionObjectName PointGroup => Object(GeometryCollection, "SILENTPOINTS", Api.ObjectType.PointGroup);

    /// <summary>A group in the other scratch collection, so that a list can hold two collections and two groups.</summary>
    public Api.CollectionObjectName SecondPointGroup => Object(ActiveCollection, "SILENTMORE", Api.ObjectType.PointGroup);

    public Api.CollectionObjectName Plane => Object(GeometryCollection, "SILENTPLANE", Api.ObjectType.Plane);

    public Api.CollectionObjectName Frame => Object(GeometryCollection, "SILENTFRAME", Api.ObjectType.Frame);

    /// <summary>The plane again, as the item it also is.</summary>
    public Api.CollectionItemName PlaneItem => new()
    {
        CollectionName = Plane.CollectionName,
        ItemName = Plane.ObjectName,
        ItemType = Api.ItemType.Plane
    };

    public Api.PointName Point(string target) => Point(PointGroup, target);

    /// <summary>The one point of the second group. Only its collection and its group tell it from the first point.</summary>
    public Api.PointName SecondPoint => Point(SecondPointGroup, SilentRegressionFixture.Points[0].Target);

    private static Api.PointName Point(Api.CollectionObjectName group, string target) => new()
    {
        CollectionName = group.CollectionName,
        GroupName = group.ObjectName,
        TargetName = target
    };

    private static Api.CollectionObjectName Object(string collection, string name, Api.ObjectType type) => new()
    {
        CollectionName = collection,
        ObjectName = name,
        ObjectType = type
    };
}

/// <summary>Three coordinates of a point, a direction or a vector.</summary>
internal readonly record struct SilentRegressionVector(double X, double Y, double Z)
{
    /// <summary>The returned vector, or null when it or one of its components is absent.</summary>
    public static SilentRegressionVector? Read(Api.Vector? vector) =>
        vector is { HasX: true, HasY: true, HasZ: true } ? new(vector.X, vector.Y, vector.Z) : null;

    public Api.Vector ToProtocol() => new() { X = X, Y = Y, Z = Z };

    public double Dot(SilentRegressionVector other) => X * other.X + Y * other.Y + Z * other.Z;

    public SilentRegressionVector Minus(SilentRegressionVector other) => new(X - other.X, Y - other.Y, Z - other.Z);

    // A not-a-number component fails every comparison, so it never matches.
    public bool Matches(SilentRegressionVector? other, double tolerance) =>
        other is { } value &&
        Math.Abs(X - value.X) <= tolerance && Math.Abs(Y - value.Y) <= tolerance && Math.Abs(Z - value.Z) <= tolerance;
}

/// <summary>
/// The fixed values of the sweep, in the job's default units and its default identity working frame.
/// Every value is known by arithmetic, not by an earlier SpatialAnalyzer result.
/// </summary>
internal static class SilentRegressionFixture
{
    /// <summary>The tolerance for a value that is stored and read back.</summary>
    public const double RoundTripTolerance = 1e-6;

    /// <summary>The tolerance for the fitted plane, which SpatialAnalyzer computes.</summary>
    public const double FitTolerance = 1e-5;

    /// <summary>The most collections the disposable job may hold when the sweep starts.</summary>
    public const int MaximumInitialCollections = 8;

    /// <summary>
    /// The largest coordinate at which the plane equation is checked. There its rounding error is below
    /// 1e-8. At much larger coordinates the sum can round to the right constant for a point that is not
    /// in the plane.
    /// </summary>
    public const double MaximumPlaneCoordinate = 1e6;

    // A value with more digits than a single-precision number can hold.
    private const double DoublePrecision = 1234567.890625;

    /// <summary>The unit normal of the plane 2x + 3y + 6z = 84, up to its sign.</summary>
    public static SilentRegressionVector Normal { get; } = new(2d / 7, 3d / 7, 6d / 7);

    /// <summary>
    /// Five points of that plane, no three on one line. All coordinates are non-zero and differ
    /// within each point, so a swapped, dropped or repeated component is visible.
    /// </summary>
    public static IReadOnlyList<(string Target, SilentRegressionVector Position)> Points { get; } =
    [
        ("P1", new(3.75, 10.5, 7.5)),
        ("P2", new(15.75, 4.5, 6.5)),
        ("P3", new(6.75, 20.5, 1.5)),
        ("P4", new(-9.75, 12.5, 11)),
        ("P5", new(21.75, -6.5, 10))
    ];

    /// <summary>The position of the second group's point. It is not in that plane.</summary>
    public static SilentRegressionVector SecondPosition { get; } = new(-5.25, 8.5, 2.75);

    // The axes of both transforms. They are orthonormal and right-handed, and the matrix they form is
    // not symmetric, so a transposed transform is visible.
    public static SilentRegressionVector XAxis { get; } = new(2d / 7, 6d / 7, -3d / 7);

    public static SilentRegressionVector YAxis { get; } = new(3d / 7, 2d / 7, 6d / 7);

    public static SilentRegressionVector ZAxis { get; } = new(6d / 7, -3d / 7, -2d / 7);

    public static IReadOnlyList<double> FrameTransform { get; } = Transform(new(11.25, -7.5, 4.75));

    /// <summary>The origin of the transform variable. It differs from the frame's origin.</summary>
    public static SilentRegressionVector VariableOrigin { get; } = new(-21.5, DoublePrecision, 8.25);

    public static IReadOnlyList<double> VariableTransform { get; } = Transform(VariableOrigin);

    public const int Integer = -1234567;

    public const double Double = -DoublePrecision;

    public const string Text = "Silent sweep, text value 42";

    public static SilentRegressionVector Vector { get; } = new(-3.5, DoublePrecision, 0.625);

    /// <summary>Not in alphabetical order, and with a comma inside one entry.</summary>
    public static IReadOnlyList<string> Texts { get; } = ["Delta", "alpha one", "Charlie, two"];

    /// <summary>Neither its first nor its last entry is the minimum or the maximum.</summary>
    public static IReadOnlyList<double> Doubles { get; } = [4.5, -2.25, DoublePrecision, 0.125];

    public const double DoublesMinimum = -2.25;

    public const double DoublesMaximum = DoublePrecision;

    public static bool Near(double expected, double actual) => Math.Abs(expected - actual) <= RoundTripTolerance;

    public static bool Near(IReadOnlyList<double> expected, IReadOnlyList<double>? actual) =>
        actual is not null && expected.Count == actual.Count && expected.Zip(actual, Near).All(static near => near);

    /// <summary>Whether a point is in the plane 2x + 3y + 6z = 84, whose normal has the length 7.</summary>
    public static bool IsInPlane(SilentRegressionVector point) =>
        Math.Max(Math.Abs(point.X), Math.Max(Math.Abs(point.Y), Math.Abs(point.Z))) <= MaximumPlaneCoordinate &&
        Math.Abs(2 * point.X + 3 * point.Y + 6 * point.Z - 84) <= 7 * FitTolerance;

    /// <summary>Whether two lists hold the same entries, each once, in any order.</summary>
    public static bool SameSet<T>(IReadOnlyCollection<T> expected, IReadOnlyCollection<T> actual) =>
        expected.Count == actual.Count && expected.ToHashSet().SetEquals(actual);

    // Row by row, with the axes as columns and the origin in the fourth column.
    private static double[] Transform(SilentRegressionVector origin) =>
    [
        XAxis.X, YAxis.X, ZAxis.X, origin.X,
        XAxis.Y, YAxis.Y, ZAxis.Y, origin.Y,
        XAxis.Z, YAxis.Z, ZAxis.Z, origin.Z,
        0, 0, 0, 1
    ];
}
