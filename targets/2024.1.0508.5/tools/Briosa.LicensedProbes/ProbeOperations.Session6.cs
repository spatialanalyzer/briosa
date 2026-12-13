using Briosa.Worker.Control;
using Grpc.Core;
using Api = global::Briosa;
using Ops = Briosa.Server.Operations;

namespace Briosa.LicensedProbes;

/// <summary>
/// The operations of licensed session 6 (#573) that both targets ship. Every observer keeps
/// returned values in memory and records only flags and counts.
/// </summary>
internal static partial class ProbeOperations
{
    // Probe 51 (worker): the radial projection whose axis choice the shipped mapping sends signed.
    public static ProbeOperation ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis { get; } = Op<Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest, Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisResult>(
        Ops.ConstructionOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisOperation.Descriptor,
        Ops.ConstructionOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisAsync(request, options),
        static result => result.Execution);

    // Probe 51 (worker): an object's working transform, read in either phase and kept in memory.
    public static ProbeOperation WorkingTransformRead(Func<IReadOnlyList<double>, IReadOnlyDictionary<string, string>> observe)
    {
        ArgumentNullException.ThrowIfNull(observe);
        return Op<Api.GetWorkingTransformOfObjectFixedXyzRequest, Api.GetWorkingTransformOfObjectFixedXyzResult>(
            Ops.ConstructionOperations.GetWorkingTransformOfObjectFixedXyzOperation.Descriptor,
            Ops.ConstructionOperations.GetWorkingTransformOfObjectFixedXyzOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).GetWorkingTransformOfObjectFixedXyzAsync(request, options),
            static result => result.Execution,
            (_, result) => observe(result.Transform?.Values ?? (IReadOnlyList<double>)[]),
            (_, outputs) => observe(outputs[0].RequireValue<WorkerTransformValue>().Values));
    }

    // Probe 51 (worker): a point's coordinates, read in either phase and kept in memory.
    public static ProbeOperation PointCoordinateRead(Func<double, double, double, IReadOnlyDictionary<string, string>> observe)
    {
        ArgumentNullException.ThrowIfNull(observe);
        return Op<Api.GetPointCoordinateRequest, Api.GetPointCoordinateResult>(
            Ops.AnalysisOperations.GetPointCoordinateOperation.Descriptor,
            Ops.AnalysisOperations.GetPointCoordinateOperation.CreateCommand,
            static (invoker, request, options) => Analysis(invoker).GetPointCoordinateAsync(request, options),
            static result => result.Execution,
            (_, result) => observe(result.XValue, result.YValue, result.ZValue),
            (_, outputs) => observe(
                outputs[1].RequireValue<WorkerDoubleValue>().Value,
                outputs[2].RequireValue<WorkerDoubleValue>().Value,
                outputs[3].RequireValue<WorkerDoubleValue>().Value));
    }

    // Probe 52: both Euler decompositions whose first and second Rz share one getter label. The
    // forward step decomposes a known rotation; the inverse step decomposes its inverse.
    public static ProbeOperation EulerZxzForward(IReadOnlyList<double> sentDegrees, EulerSecondRotation rotation)
    {
        ArgumentNullException.ThrowIfNull(sentDegrees);
        ArgumentNullException.ThrowIfNull(rotation);
        return Op<Api.DecomposeTransformIntoDoublesEulerZxzRequest, Api.DecomposeTransformIntoDoublesEulerZxzResult>(
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZxzOperation.Descriptor,
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZxzOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).DecomposeTransformIntoDoublesEulerZxzAsync(request, options),
            static result => result.Execution,
            (request, result) => rotation.Forward(sentDegrees, request.InputTransform?.Values ?? (IReadOnlyList<double>)[],
                [result.X, result.Y, result.Z], [result.FirstRz, result.Rx, result.SecondRz]));
    }

    public static ProbeOperation EulerZxzInverse(EulerSecondRotation rotation)
    {
        ArgumentNullException.ThrowIfNull(rotation);
        return Op<Api.DecomposeTransformIntoDoublesEulerZxzRequest, Api.DecomposeTransformIntoDoublesEulerZxzResult>(
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZxzOperation.Descriptor,
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZxzOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).DecomposeTransformIntoDoublesEulerZxzAsync(request, options),
            static result => result.Execution,
            (request, result) => rotation.Inverse(request.InputTransform?.Values ?? (IReadOnlyList<double>)[],
                [result.FirstRz, result.Rx, result.SecondRz]));
    }

    public static ProbeOperation EulerZyzForward(IReadOnlyList<double> sentDegrees, EulerSecondRotation rotation)
    {
        ArgumentNullException.ThrowIfNull(sentDegrees);
        ArgumentNullException.ThrowIfNull(rotation);
        return Op<Api.DecomposeTransformIntoDoublesEulerZyzRequest, Api.DecomposeTransformIntoDoublesEulerZyzResult>(
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZyzOperation.Descriptor,
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZyzOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).DecomposeTransformIntoDoublesEulerZyzAsync(request, options),
            static result => result.Execution,
            (request, result) => rotation.Forward(sentDegrees, request.InputTransform?.Values ?? (IReadOnlyList<double>)[],
                [result.X, result.Y, result.Z], [result.FirstRz, result.Ry, result.SecondRz]));
    }

    public static ProbeOperation EulerZyzInverse(EulerSecondRotation rotation)
    {
        ArgumentNullException.ThrowIfNull(rotation);
        return Op<Api.DecomposeTransformIntoDoublesEulerZyzRequest, Api.DecomposeTransformIntoDoublesEulerZyzResult>(
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZyzOperation.Descriptor,
            Ops.ConstructionOperations.DecomposeTransformIntoDoublesEulerZyzOperation.CreateCommand,
            static (invoker, request, options) => Construction(invoker).DecomposeTransformIntoDoublesEulerZyzAsync(request, options),
            static result => result.Execution,
            (request, result) => rotation.Inverse(request.InputTransform?.Values ?? (IReadOnlyList<double>)[],
                [result.FirstRz, result.Ry, result.SecondRz]));
    }

    // Probes 54 and 55: a frame set written to a text file, read from one, and counted. The
    // file's flags come from the session (see ProbeDataFile); these operations observe nothing
    // of their own but the count.
    public static ProbeOperation ExportAsciiFrameSet { get; } = Op<Api.ExportAsciiFrameSetRequest, Api.ExportAsciiFrameSetResult>(
        Ops.FileOperations.ExportAsciiFrameSetOperation.Descriptor,
        Ops.FileOperations.ExportAsciiFrameSetOperation.CreateCommand,
        static (invoker, request, options) => Files(invoker).ExportAsciiFrameSetAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation ImportAsciiPredefinedFrameSetFormats { get; } = Op<Api.ImportAsciiPredefinedFrameSetFormatsRequest, Api.ImportAsciiPredefinedFrameSetFormatsResult>(
        Ops.FileOperations.ImportAsciiPredefinedFrameSetFormatsOperation.Descriptor,
        Ops.FileOperations.ImportAsciiPredefinedFrameSetFormatsOperation.CreateCommand,
        static (invoker, request, options) => Files(invoker).ImportAsciiPredefinedFrameSetFormatsAsync(request, options),
        static result => result.Execution);

    public static ProbeOperation GetNumberOfFramesInFrameSet { get; } = Op<Api.GetNumberOfFramesInFrameSetRequest, Api.GetNumberOfFramesInFrameSetResult>(
        Ops.AnalysisOperations.GetNumberOfFramesInFrameSetOperation.Descriptor,
        Ops.AnalysisOperations.GetNumberOfFramesInFrameSetOperation.CreateCommand,
        static (invoker, request, options) => Analysis(invoker).GetNumberOfFramesInFrameSetAsync(request, options),
        static result => result.Execution,
        static (_, result) => Observations.Of(("frame_count", result.HasTotalCount ? Observations.Count(result.TotalCount) : "absent")),
        static (_, outputs) => Observations.Of(("frame_count", Observations.Count(outputs[0].RequireValue<WorkerIntegerValue>().Value))));

    private static Api.FileOperations.FileOperationsClient Files(CallInvoker invoker) => new(invoker);
}

/// <summary>
/// Probe 51: where a projected point lies, named against the places the harness computed for
/// its own surface and source point. Only the name of the place is recorded, never a coordinate.
/// </summary>
internal sealed class ProjectionClassifier(IReadOnlyList<(string Name, double X, double Y, double Z)> places)
{
    public IReadOnlyDictionary<string, string> Observe(double x, double y, double z) =>
        Observations.Of(("projection", SessionSixGeometry.PlaceOf(x, y, z, places)));
}

/// <summary>
/// Probe 52: one known rotation and its two decompositions. The forward step decomposes the
/// rotation Rz(first) R(middle) Rz(second); the inverse step decomposes its inverse. Every
/// returned angle stays in memory; the record holds flags only.
///
/// The shipped sequence reads both Z rotations through one getter label, and the exact-target
/// evidence gives no other label and no getter that takes a position. So the probe measures
/// what the shipped retrieval returns and checks two ways to get the second Z rotation
/// without a second getter:
/// the matrix candidate (the second Z rotation left over when the first two returned angles are
/// removed from the input transform) and the complement candidate (taken from the first Z
/// rotation of the inverse's decomposition). A candidate is verified only when the rotation
/// rebuilt from it equals the input rotation.
/// </summary>
internal sealed class EulerSecondRotation(char middleAxis)
{
    private double[][]? _sent;
    private double[][]? _target;
    private double _scale;
    private double _first;
    private double _middle;
    private double _matrixSecond;

    public IReadOnlyDictionary<string, string> Forward(
        IReadOnlyList<double> sentDegrees, IReadOnlyList<double> input, IReadOnlyList<double> translation, IReadOnlyList<double> angles)
    {
        ArgumentNullException.ThrowIfNull(sentDegrees);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(translation);
        ArgumentNullException.ThrowIfNull(angles);
        _sent = null;
        _target = null;
        if (sentDegrees.Count != 3 || angles.Count != 3 || !angles.All(double.IsFinite) || !translation.All(double.IsFinite) ||
            !SessionSixGeometry.IsTransform(input))
        {
            return Observations.Of(
                ("angles_readable", Observations.Flag(false)),
                ("second_rz_retrieval", Observations.Inconclusive),
                ("matrix_candidate", Observations.Inconclusive));
        }

        var sent = SessionSixGeometry.Rotation(input);
        var readings = SessionSixGeometry.Readings(middleAxis, sent, angles[0], angles[1]);
        var discriminates = SessionSixGeometry.Discriminates(sentDegrees);
        var observations = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["angles_readable"] = Observations.Flag(true),
            ["rotation_discriminates"] = Observations.Flag(discriminates),
            ["convention"] = readings.Count switch { 0 => "none", 1 => readings[0].Name, _ => "ambiguous" },
            ["first_rz_matches"] = Observations.Flag(SessionSixGeometry.SameAngle(angles[0], sentDegrees[0])),
            ["middle_matches"] = Observations.Flag(SessionSixGeometry.SameAngle(angles[1], sentDegrees[1])),
            ["second_rz_matches"] = Observations.Flag(SessionSixGeometry.SameAngle(angles[2], sentDegrees[2])),
            ["rz_outputs_equal"] = Observations.Flag(Math.Abs(angles[0] - angles[2]) <= SessionSixGeometry.AngleToleranceDegrees),
            ["shipped_outputs_rebuild_input"] = SessionSixGeometry.Rebuilds(middleAxis, sent, angles),
            ["translation_zero"] = Observations.Flag(translation.All(static value => Math.Abs(value) <= SessionSixGeometry.LengthTolerance))
        };

        // Without exactly one reading of the first two angles there is nothing to compare the
        // second output with: no reading means the candidate cannot be built, several that the
        // rotation cannot tell them apart.
        if (readings.Count != 1)
        {
            observations["second_rz_retrieval"] = Observations.Inconclusive;
            observations["matrix_candidate"] = readings.Count == 0 ? "not-verified" : Observations.Inconclusive;
            return observations;
        }

        var reading = readings[0];
        var first = angles[0] * reading.Scale;
        var middle = angles[1] * reading.Scale;
        var verified = SessionSixGeometry.Near(SessionSixGeometry.Euler(middleAxis, first, middle, reading.SecondDegrees), reading.Target);
        observations["matrix_candidate"] = verified ? "verified" : "not-verified";
        if (verified)
        {
            observations["matrix_second_matches_sent"] = Observations.Flag(SessionSixGeometry.SameAngle(reading.SecondDegrees, sentDegrees[2]));
            (_sent, _target, _scale, _first, _middle, _matrixSecond) = (sent, reading.Target, reading.Scale, first, middle, reading.SecondDegrees);
        }

        // A rotation whose two Z angles are equal, or whose middle angle leaves them undetermined,
        // gives the same result whether the second output is right or repeats the first.
        if (!discriminates)
        {
            observations["second_rz_retrieval"] = Observations.Inconclusive;
        }
        else if (SessionSixGeometry.Near(SessionSixGeometry.Euler(middleAxis, first, middle, angles[2] * reading.Scale), reading.Target))
        {
            observations["second_rz_retrieval"] = "distinct";
        }
        else
        {
            observations["second_rz_retrieval"] = Math.Abs(angles[0] - angles[2]) <= SessionSixGeometry.AngleToleranceDegrees
                ? "repeats-first"
                : "other-value";
        }

        return observations;
    }

    public IReadOnlyDictionary<string, string> Inverse(IReadOnlyList<double> input, IReadOnlyList<double> angles)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(angles);

        // The forward step did not succeed, or its first two angles fit no reading.
        if (_sent is null || _target is null)
        {
            return Observations.Of(("complement_candidate", "no-control"));
        }

        if (angles.Count != 3 || !angles.All(double.IsFinite) || !SessionSixGeometry.IsTransform(input))
        {
            return Observations.Of(("angles_readable", Observations.Flag(false)), ("complement_candidate", Observations.Inconclusive));
        }

        // The complement is defined only for the inverse of the rotation the forward step sent.
        if (!SessionSixGeometry.Near(SessionSixGeometry.Rotation(input), SessionSixGeometry.Transpose(_sent)))
        {
            return Observations.Of(("angles_readable", Observations.Flag(true)), ("complement_candidate", "invalid-comparison"));
        }

        // The inverse of Rz(a) R(b) Rz(c) is Rz(-c) R(-b) Rz(-a), which is also
        // Rz(180 - c) R(b) Rz(180 - a): so c is the negated first angle of the inverse's
        // decomposition, or 180 degrees minus it.
        var inverseFirst = angles[0] * _scale;
        (string Rule, double Degrees)[] candidates = [("negated-first", -inverseFirst), ("supplement-of-first", 180 - inverseFirst)];
        var rebuilding = candidates
            .Where(candidate => SessionSixGeometry.Near(SessionSixGeometry.Euler(middleAxis, _first, _middle, candidate.Degrees), _target))
            .ToList();
        var observations = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["angles_readable"] = Observations.Flag(true),
            ["rz_outputs_equal"] = Observations.Flag(Math.Abs(angles[0] - angles[2]) <= SessionSixGeometry.AngleToleranceDegrees),
            ["complement_candidate"] = rebuilding.Count switch { 1 => "verified", 0 => "not-verified", _ => Observations.Inconclusive },
            ["complement_rule"] = rebuilding.Count == 1 ? rebuilding[0].Rule : "none"
        };
        if (rebuilding.Count == 1)
        {
            observations["complement_agrees_with_matrix"] = Observations.Flag(SessionSixGeometry.SameAngle(rebuilding[0].Degrees, _matrixSecond));
        }

        return observations;
    }
}

/// <summary>Pure computations behind the session 6 flags. Inputs stay in memory.</summary>
internal static class SessionSixGeometry
{
    // Coordinates are equal within the length tolerance. A projected point is at a computed
    // place within the projection tolerance: the places are tens of units apart, and a point
    // found on a surface is not exact to the last digit.
    public const double LengthTolerance = 1e-6;
    public const double ProjectionTolerance = 1e-3;

    // A rotation rebuilt from returned angles equals the input within the matrix tolerance,
    // which an angle error of about half the angle tolerance still satisfies.
    public const double MatrixTolerance = 1e-5;
    public const double AngleToleranceDegrees = 5e-4;

    private static readonly (double Scale, string Suffix)[] AngleUnits = [(1.0, string.Empty), (180 / Math.PI, "-radians")];

    public static bool IsTransform(IReadOnlyList<double> values) => values.Count == 16 && values.All(double.IsFinite);

    public static bool SameAngle(double value, double expected) =>
        Math.Abs(Math.IEEERemainder(value - expected, 360)) <= AngleToleranceDegrees;

    /// <summary>
    /// Whether a rotation built from these three angles can tell a right second Z rotation from a
    /// repeated first one: the two Z angles differ, and the middle angle is not a multiple of
    /// 180 degrees, where only the sum or the difference of the Z angles is defined.
    /// </summary>
    public static bool Discriminates(IReadOnlyList<double> degrees) =>
        degrees.Count == 3 && degrees.All(double.IsFinite) &&
        !SameAngle(degrees[0], degrees[2]) && !SameAngle(degrees[1], 0) && !SameAngle(degrees[1], 180);

    /// <summary>
    /// A transform with zero translation and the rotation Rz(first) R(middle) Rz(second), where
    /// R turns about <paramref name="middleAxis"/> ('X' or 'Y'), as 16 values row by row.
    /// </summary>
    public static IReadOnlyList<double> EulerTransform(char middleAxis, IReadOnlyList<double> degrees) =>
        Transform(Euler(middleAxis, degrees[0], degrees[1], degrees[2]));

    /// <summary>The inverse of a transform with zero translation: its rotation transposed.</summary>
    public static IReadOnlyList<double> InverseRotationTransform(IReadOnlyList<double> transform) =>
        Transform(Transpose(Rotation(transform)));

    /// <summary>
    /// Every reading under which the first two returned angles fit the input rotation: the 16
    /// values as sent or transposed, the angles in degrees or radians. A reading fits when the
    /// input, with the first Z rotation and the middle rotation removed, is a rotation about Z
    /// alone; that rotation's angle is the matrix candidate for the second Z rotation.
    /// </summary>
    public static IReadOnlyList<(string Name, double[][] Target, double Scale, double SecondDegrees)> Readings(
        char middleAxis, double[][] sent, double first, double middle)
    {
        var readings = new List<(string, double[][], double, double)>();
        foreach (var (name, target) in new[] { ("as-sent", sent), ("transposed", Transpose(sent)) })
        {
            foreach (var (scale, suffix) in AngleUnits)
            {
                var rest = Multiply(Multiply(Middle(middleAxis, -middle * scale), AboutZ(-first * scale)), target);
                if (IsAboutZ(rest))
                {
                    readings.Add((name + suffix, target, scale, Math.Atan2(rest[1][0], rest[0][0]) * 180 / Math.PI));
                }
            }
        }

        return readings;
    }

    /// <summary>
    /// Whether the three returned angles rebuild the input rotation: as sent or transposed, in
    /// degrees or radians; "no" when no reading does.
    /// </summary>
    public static string Rebuilds(char middleAxis, double[][] sent, IReadOnlyList<double> angles)
    {
        foreach (var (scale, suffix) in AngleUnits)
        {
            var rebuilt = Euler(middleAxis, angles[0] * scale, angles[1] * scale, angles[2] * scale);
            if (Near(rebuilt, sent))
            {
                return "as-sent" + suffix;
            }

            if (Near(rebuilt, Transpose(sent)))
            {
                return "transposed" + suffix;
            }
        }

        return "no";
    }

    /// <summary>
    /// The places a point can land when it is projected onto the plane n . p = offset: the source
    /// itself, along each axis ("parallel-x"), and away from each axis ("radial-x": along the
    /// line from the axis through the point, at right angles to the axis). A direction that
    /// never meets the plane gives no place.
    /// </summary>
    public static IReadOnlyList<(string Name, double X, double Y, double Z)> ProjectionPlaces(
        (double X, double Y, double Z) source, (double X, double Y, double Z) normal, double offset)
    {
        double[] s = [source.X, source.Y, source.Z];
        double[] n = [normal.X, normal.Y, normal.Z];
        var places = new List<(string, double, double, double)> { ("source", s[0], s[1], s[2]) };
        var distance = offset - Dot(n, s);
        string[] axes = ["x", "y", "z"];
        for (var axis = 0; axis < 3; axis++)
        {
            double[] along = [0, 0, 0];
            along[axis] = 1;
            double[] away = [s[0], s[1], s[2]];
            away[axis] = 0;
            foreach (var (name, direction) in new[] { ("parallel-" + axes[axis], along), ("radial-" + axes[axis], away) })
            {
                var rate = Dot(n, direction);
                if (Math.Abs(rate) > LengthTolerance)
                {
                    var t = distance / rate;
                    places.Add((name, s[0] + (t * direction[0]), s[1] + (t * direction[1]), s[2] + (t * direction[2])));
                }
            }
        }

        return places;
    }

    /// <summary>The one place the point is at; "other" for none, "ambiguous" for several.</summary>
    public static string PlaceOf(double x, double y, double z, IReadOnlyList<(string Name, double X, double Y, double Z)> places)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
        {
            return "unreadable";
        }

        var at = places.Where(place => Math.Abs(place.X - x) <= ProjectionTolerance && Math.Abs(place.Y - y) <= ProjectionTolerance &&
            Math.Abs(place.Z - z) <= ProjectionTolerance).ToList();
        return at.Count switch
        {
            0 => "other",
            1 => at[0].Name,
            _ => "ambiguous"
        };
    }

    // 3 by 3 matrices are jagged arrays of three rows.
    public static double[][] Euler(char middleAxis, double first, double middle, double second) =>
        Multiply(Multiply(AboutZ(first), Middle(middleAxis, middle)), AboutZ(second));

    // The upper-left 3 by 3 block of 16 values read row by row.
    public static double[][] Rotation(IReadOnlyList<double> values)
    {
        var rotation = Zero();
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                rotation[row][column] = values[(row * 4) + column];
            }
        }

        return rotation;
    }

    public static double[][] Transpose(double[][] matrix)
    {
        var result = Zero();
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                result[row][column] = matrix[column][row];
            }
        }

        return result;
    }

    public static bool Near(double[][] left, double[][] right)
    {
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                if (!(Math.Abs(left[row][column] - right[row][column]) <= MatrixTolerance))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static IReadOnlyList<double> Transform(double[][] rotation) =>
    [
        rotation[0][0], rotation[0][1], rotation[0][2], 0,
        rotation[1][0], rotation[1][1], rotation[1][2], 0,
        rotation[2][0], rotation[2][1], rotation[2][2], 0,
        0, 0, 0, 1
    ];

    // A rotation about Z alone: Z stays Z, and the rest is a turn in the XY plane.
    private static bool IsAboutZ(double[][] matrix) =>
        Math.Abs(matrix[2][2] - 1) <= MatrixTolerance &&
        Math.Abs(matrix[0][2]) <= MatrixTolerance && Math.Abs(matrix[1][2]) <= MatrixTolerance &&
        Math.Abs(matrix[2][0]) <= MatrixTolerance && Math.Abs(matrix[2][1]) <= MatrixTolerance &&
        Math.Abs(matrix[0][0] - matrix[1][1]) <= MatrixTolerance && Math.Abs(matrix[0][1] + matrix[1][0]) <= MatrixTolerance &&
        Math.Abs((matrix[0][0] * matrix[0][0]) + (matrix[1][0] * matrix[1][0]) - 1) <= MatrixTolerance;

    private static double[][] Middle(char middleAxis, double degrees) => middleAxis == 'X' ? AboutX(degrees) : AboutY(degrees);

    private static double[][] AboutX(double degrees)
    {
        var (s, c) = Math.SinCos(degrees * Math.PI / 180);
        return [[1, 0, 0], [0, c, -s], [0, s, c]];
    }

    private static double[][] AboutY(double degrees)
    {
        var (s, c) = Math.SinCos(degrees * Math.PI / 180);
        return [[c, 0, s], [0, 1, 0], [-s, 0, c]];
    }

    private static double[][] AboutZ(double degrees)
    {
        var (s, c) = Math.SinCos(degrees * Math.PI / 180);
        return [[c, -s, 0], [s, c, 0], [0, 0, 1]];
    }

    private static double[][] Zero() => [new double[3], new double[3], new double[3]];

    private static double[][] Multiply(double[][] left, double[][] right)
    {
        var result = Zero();
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                for (var inner = 0; inner < 3; inner++)
                {
                    result[row][column] += left[row][inner] * right[inner][column];
                }
            }
        }

        return result;
    }

    private static double Dot(double[] left, double[] right) => (left[0] * right[0]) + (left[1] * right[1]) + (left[2] * right[2]);
}
