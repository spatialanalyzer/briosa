using System.Globalization;
using System.Text;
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
    // Probe 61 (worker): the shipped radial projection, which sends the unsigned axis names.
    public static ProbeOperation ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis { get; } = Op<Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest, Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisResult>(
        Ops.ConstructionOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisOperation.Descriptor,
        Ops.ConstructionOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisOperation.CreateCommand,
        static (invoker, request, options) => Construction(invoker).ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisAsync(request, options),
        static result => result.Execution);

    // Probes 51 and 59 (dry run only): the radial projection as it was shipped when those plans
    // were written, with the signed name of the same axis. It keeps their recorded steps as they
    // were. It has no public form, because the server no longer sends this sequence.
    public static ProbeOperation HistoricalSignedRadialProjection { get; } = Op<Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest, Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisResult>(
        Ops.ConstructionOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisOperation.Descriptor,
        static request => CommandVariant.SignedAxis(ProbeCatalog.RadialProjectionAxisLabel)
            .Apply(Ops.ConstructionOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisOperation.CreateCommand(request)),
        static (_, _, _) => throw new InvalidOperationException("The historical signed radial projection has no public call."),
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

    // Probe 52: an output the result does not hold is never read as zero. It is passed on as
    // not-a-number, which makes the whole reading unreadable and every comparison inconclusive.
    private static double Held(bool held, double value) => held ? value : double.NaN;

    private static double[] Translation(Api.DecomposeTransformIntoDoublesEulerZxzResult result) =>
        [Held(result.HasX, result.X), Held(result.HasY, result.Y), Held(result.HasZ, result.Z)];

    private static double[] Angles(Api.DecomposeTransformIntoDoublesEulerZxzResult result) =>
        [Held(result.HasFirstRz, result.FirstRz), Held(result.HasRx, result.Rx), Held(result.HasSecondRz, result.SecondRz)];

    private static double[] Translation(Api.DecomposeTransformIntoDoublesEulerZyzResult result) =>
        [Held(result.HasX, result.X), Held(result.HasY, result.Y), Held(result.HasZ, result.Z)];

    private static double[] Angles(Api.DecomposeTransformIntoDoublesEulerZyzResult result) =>
        [Held(result.HasFirstRz, result.FirstRz), Held(result.HasRy, result.Ry), Held(result.HasSecondRz, result.SecondRz)];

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
                Translation(result), Angles(result)));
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
                Angles(result), Translation(result)));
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
                Translation(result), Angles(result)));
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
                Angles(result), Translation(result)));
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

    // Probes 54 and 55: the transform of one frame of a frame set, by its index, kept in memory.
    // The plan sends it only for a frame set whose count an earlier step recorded as three, and
    // only for indices one and two, which name a frame whether the first index is zero or one.
    public static ProbeOperation FrameSetTransformRead(Func<IReadOnlyList<double>, IReadOnlyDictionary<string, string>> observe)
    {
        ArgumentNullException.ThrowIfNull(observe);
        return Op<Api.GetTransformForIthFrameInFrameSetRequest, Api.GetTransformForIthFrameInFrameSetResult>(
            Ops.AnalysisOperations.GetTransformForIthFrameInFrameSetOperation.Descriptor,
            Ops.AnalysisOperations.GetTransformForIthFrameInFrameSetOperation.CreateCommand,
            static (invoker, request, options) => Analysis(invoker).GetTransformForIthFrameInFrameSetAsync(request, options),
            static result => result.Execution,
            (_, result) => observe(result.TransformInWorking?.Values ?? (IReadOnlyList<double>)[]),
            (_, outputs) => observe(outputs[0].RequireValue<WorkerTransformValue>().Values));
    }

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
/// the public results in both directions and checks two ways to derive the second Z rotation:
/// the matrix candidate (the second Z rotation left over when the first two returned angles are
/// removed from the input transform) and the complement candidate (taken from the first Z
/// rotation of the inverse's decomposition). A candidate is verified only when the rotation
/// rebuilt from it equals the input rotation.
///
/// Every comparison is made under the one reading the first two returned angles fit: the 16
/// values as sent or transposed, the angles in degrees or radians. Angles are brought to
/// degrees before they are compared, and the angles a reading expects are those of the rotation
/// that reading decomposes: the sent ones as sent, the inverse's when transposed.
/// </summary>
internal sealed class EulerSecondRotation(char middleAxis)
{
    private double[][]? _sent;
    private double[][]? _target;
    private string? _reading;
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
        _reading = null;
        if (sentDegrees.Count != 3 || angles.Count != 3 || translation.Count != 3 || !angles.All(double.IsFinite) ||
            !translation.All(double.IsFinite) || !SessionSixGeometry.IsTransform(input))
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
            ["shipped_outputs_rebuild_input"] = SessionSixGeometry.Rebuilds(middleAxis, sent, angles),
            ["translation_zero"] = Observations.Flag(translation.All(static value => Math.Abs(value) <= SessionSixGeometry.LengthTolerance))
        };

        // Without exactly one reading of the first two angles there is nothing to compare the
        // outputs with, not even a unit for them: no reading means the candidate cannot be built,
        // several that the rotation cannot tell them apart. No angle flag is recorded then.
        if (readings.Count != 1)
        {
            observations["second_rz_retrieval"] = Observations.Inconclusive;
            observations["matrix_candidate"] = readings.Count == 0 ? "not-verified" : Observations.Inconclusive;
            return observations;
        }

        var reading = readings[0];
        var first = angles[0] * reading.Scale;
        var middle = angles[1] * reading.Scale;
        var second = angles[2] * reading.Scale;
        var expected = SessionSixGeometry.ExpectedAngles(reading.Name, sentDegrees);
        var outputsEqual = Math.Abs(first - second) <= SessionSixGeometry.AngleToleranceDegrees;
        observations["first_rz_matches"] = Observations.Flag(SessionSixGeometry.MatchesExpected(expected, middle, 0, first));
        observations["middle_matches"] = Observations.Flag(SessionSixGeometry.MatchesExpected(expected, middle, 1, middle));
        observations["second_rz_matches"] = Observations.Flag(SessionSixGeometry.MatchesExpected(expected, middle, 2, second));
        observations["rz_outputs_equal"] = Observations.Flag(outputsEqual);

        var verified = SessionSixGeometry.Near(SessionSixGeometry.Euler(middleAxis, first, middle, reading.SecondDegrees), reading.Target);
        observations["matrix_candidate"] = verified ? "verified" : "not-verified";
        if (verified)
        {
            observations["matrix_second_matches_sent"] =
                Observations.Flag(SessionSixGeometry.MatchesExpected(expected, middle, 2, reading.SecondDegrees));
            (_sent, _target, _reading, _scale, _first, _middle, _matrixSecond) =
                (sent, reading.Target, reading.Name, reading.Scale, first, middle, reading.SecondDegrees);
        }

        // A rotation whose two Z angles are equal, or whose middle angle leaves them undetermined,
        // gives the same result whether the second output is right or repeats the first.
        if (!discriminates)
        {
            observations["second_rz_retrieval"] = Observations.Inconclusive;
        }
        else if (SessionSixGeometry.Near(SessionSixGeometry.Euler(middleAxis, first, middle, second), reading.Target))
        {
            observations["second_rz_retrieval"] = "distinct";
        }
        else
        {
            observations["second_rz_retrieval"] = outputsEqual ? "repeats-first" : "other-value";
        }

        return observations;
    }

    public IReadOnlyDictionary<string, string> Inverse(
        IReadOnlyList<double> input, IReadOnlyList<double> angles, IReadOnlyList<double>? translation = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(angles);

        // The forward step did not succeed, or its first two angles fit no reading.
        if (_sent is null || _target is null || _reading is null)
        {
            return Observations.Of(("complement_candidate", "no-control"));
        }

        if (angles.Count != 3 || !angles.All(double.IsFinite) || !SessionSixGeometry.IsTransform(input) ||
            (translation is not null && (translation.Count != 3 || !translation.All(double.IsFinite))))
        {
            return Observations.Of(("angles_readable", Observations.Flag(false)), ("complement_candidate", Observations.Inconclusive));
        }

        // The complement is defined only for the inverse of the rotation the forward step sent.
        var inverse = SessionSixGeometry.Rotation(input);
        if (!SessionSixGeometry.Near(inverse, SessionSixGeometry.Transpose(_sent)))
        {
            return Observations.Of(("angles_readable", Observations.Flag(true)), ("complement_candidate", "invalid-comparison"));
        }

        // The inverse's own first two angles must be a decomposition of the inverse, under the
        // reading the forward step fitted. A first angle next to a middle angle that does not
        // rebuild the inverse says nothing about the forward rotation.
        var inverseFirst = angles[0] * _scale;
        var inverseMiddle = angles[1] * _scale;
        var fits = SessionSixGeometry.Readings(middleAxis, inverse, angles[0], angles[1])
            .Any(reading => string.Equals(reading.Name, _reading, StringComparison.Ordinal));
        var observations = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["angles_readable"] = Observations.Flag(true),
            ["rz_outputs_equal"] = Observations.Flag(Math.Abs(inverseFirst - (angles[2] * _scale)) <= SessionSixGeometry.AngleToleranceDegrees),
            // The inverse control uses just the first two angles. Check the complete public
            // triple separately, since its final angle can still repeat the first.
            ["inverse_angles_rebuild_inverse"] = Observations.Flag(fits),
            ["shipped_outputs_rebuild_input"] = SessionSixGeometry.Rebuilds(middleAxis, inverse, angles)
        };
        if (translation is not null)
        {
            observations["translation_zero"] = Observations.Flag(translation.All(static value => Math.Abs(value) <= SessionSixGeometry.LengthTolerance));
        }

        // The inverse of Rz(a) R(b) Rz(c) is Rz(-c) R(-b) Rz(-a), which is also
        // Rz(180 - c) R(b) Rz(180 - a): so c is the negated first angle of the inverse's
        // decomposition when its middle angle is -b, or 180 degrees minus it when its middle
        // angle is b. A rule counts only with the middle angle that belongs to it, and only when
        // the rotation rebuilt from its angle equals the forward rotation.
        (string Rule, double Degrees, double Middle)[] candidates =
        [
            ("negated-first", -inverseFirst, -_middle), ("supplement-of-first", 180 - inverseFirst, _middle)
        ];
        var rebuilding = !fits ? [] : candidates
            .Where(candidate => SessionSixGeometry.SameAngle(inverseMiddle, candidate.Middle) &&
                SessionSixGeometry.Near(SessionSixGeometry.Euler(middleAxis, _first, _middle, candidate.Degrees), _target))
            .ToList();
        observations["complement_candidate"] = rebuilding.Count switch { 1 => "verified", 0 => "not-verified", _ => Observations.Inconclusive };
        observations["complement_rule"] = rebuilding.Count == 1 ? rebuilding[0].Rule : "none";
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
    /// The three angles a decomposition of a reading's rotation returns, in degrees: the sent ones
    /// when the values are read as sent, and those of the inverse, Rz(-second) R(-middle)
    /// Rz(-first), when they are read transposed.
    /// </summary>
    public static double[] ExpectedAngles(string reading, IReadOnlyList<double> sentDegrees) =>
        reading.StartsWith("transposed", StringComparison.Ordinal)
            ? [-sentDegrees[2], -sentDegrees[1], -sentDegrees[0]]
            : [sentDegrees[0], sentDegrees[1], sentDegrees[2]];

    /// <summary>
    /// Whether one returned angle, in degrees, is the expected one. Rz(a) R(b) Rz(c) is also
    /// Rz(a + 180) R(-b) Rz(c + 180); the returned middle angle says which of the two triples was
    /// returned, and a Z angle is compared with that triple's.
    /// </summary>
    public static bool MatchesExpected(IReadOnlyList<double> expected, double returnedMiddle, int index, double value)
    {
        var same = SameAngle(returnedMiddle, expected[1]);
        var negated = SameAngle(returnedMiddle, -expected[1]);
        return index == 1
            ? same || negated
            : (same && SameAngle(value, expected[index])) || (negated && SameAngle(value, expected[index] + 180));
    }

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

    // The rotation of three fixed angles: about the fixed X axis, then Y, then Z.
    public static double[][] FixedXyz(double rx, double ry, double rz) => Multiply(Multiply(AboutZ(rz), AboutY(ry)), AboutX(rx));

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

/// <summary>
/// Probe 53: what a clearing step did, worked out from what the operator reported after the
/// step before it and after the step itself. A clear is named only when the step succeeded with
/// MP code 2, the operator reported both states, and a highlight was visible before the step.
/// Otherwise the effect is not evaluated and none of the step's hypotheses is: a step that
/// failed or was rejected cleared nothing the record can claim, and zero highlights after a
/// step that began with zero show nothing.
/// </summary>
internal static class HighlightEffect
{
    public const string BeforeKey = "highlights_before";
    public const string EffectKey = "clear_effect";
    public const string ReasonKey = "clear_not_evaluated_because";

    public const string NotEvaluated = "not-evaluated";
    public const string ClearedAllShown = "cleared-all-shown";
    public const string ClearedFirstKeptSecond = "cleared-first-kept-second";
    public const string ClearedSecondKeptFirst = "cleared-second-kept-first";
    public const string NoChange = "no-change";
    public const string Other = "other";

    /// <summary>The flags a highlight step adds, given the step whose reported state it starts from.</summary>
    public static Func<IReadOnlyDictionary<string, ProbeOutcome>, ProbeOutcome, IReadOnlyDictionary<string, string>> After(string previousStep, bool clears)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(previousStep);
        return (history, outcome) =>
        {
            var before = history.TryGetValue(previousStep, out var earlier) ? earlier.Fact(OperatorObservationText.HighlightCountKey) : null;
            var after = outcome.Fact(OperatorObservationText.HighlightCountKey);
            var observations = new SortedDictionary<string, string>(StringComparer.Ordinal) { [BeforeKey] = before ?? "unknown" };
            if (!clears)
            {
                return observations;
            }

            var reason = outcome is not { Kind: ProbeOutcomeKind.Succeeded, MpResultCode: 2 } ? "step-did-not-succeed"
                : before is null ? "before-state-unknown"
                : after is null ? "no-operator-count"
                : before == "0" ? "no-visible-before-state"
                : null;
            if (reason is null)
            {
                observations[EffectKey] = Of(before!, after!);
                return observations;
            }

            observations[EffectKey] = NotEvaluated;
            observations[ReasonKey] = reason;
            observations[Observations.FixtureComparison] = Observations.Inconclusive;
            return observations;
        };
    }

    /// <summary>The effect between two reported states ("0", "1-first", "1-second" or "2"); the first is not "0".</summary>
    public static string Of(string before, string after) => (before, after) switch
    {
        (_, "0") => ClearedAllShown,
        _ when string.Equals(before, after, StringComparison.Ordinal) => NoChange,
        ("2", "1-second") => ClearedFirstKeptSecond,
        ("2", "1-first") => ClearedSecondKeptFirst,
        _ => Other
    };
}

/// <summary>
/// Probes 54 and 55: the harness's three known frames, and the comparison of an exported
/// file's fields and of an imported frame's transform with them. Everything is compared in
/// memory; only flags leave this class, never a name, a coordinate, an angle or a scale.
///
/// A position counts as known when it is a known frame's position as sent, or that position
/// times one positive factor (a length unit that differs between the file and the job; the
/// import leaves units to the shipped defaults and the export has no units argument). The three
/// positions point in three different directions, so a scaled position still names one frame.
/// </summary>
internal static class FrameSetData
{
    // Relative to the size of the compared position; a file holds six decimals.
    public const double RelativePositionTolerance = 1e-4;

    // Name suffix, position, and three fixed angles in degrees. The second frame is turned a
    // quarter turn about Z, so a reader that drops or inverts rotations is seen.
    public static IReadOnlyList<(string Suffix, double[] Position, double[] Angles)> Frames { get; } =
    [
        ("A", [10, 20, 30], [0, 0, 0]),
        ("B", [40, 50, 60], [0, 0, 90]),
        ("C", [70, 80, 90], [0, 0, 0])
    ];

    private static readonly string[] Ordinals = ["first", "second", "third"];

    private static readonly double[][] Identity = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];

    /// <summary>The harness's own file in the first frame layout: frame name, position, three fixed angles.</summary>
    public static IReadOnlyList<string> FrameLines(string prefix) =>
        [.. Frames.Select(frame => $"{prefix}{frame.Suffix} {Numbers(frame.Position)} {Numbers(frame.Angles)}")];

    /// <summary>The harness's own file of positions only.</summary>
    public static IReadOnlyList<string> PositionLines { get; } = [.. Frames.Select(static frame => Numbers(frame.Position))];

    private static string Numbers(double[] values) =>
        string.Join(' ', values.Select(static value => value.ToString("0.0", CultureInfo.InvariantCulture)));

    /// <summary>
    /// Indices 1 and 2 must return consecutive known frames including the turned frame.
    /// Either index base is possible. Preserve both individual readings, even on a mismatch.
    /// </summary>
    public static Func<IReadOnlyDictionary<string, ProbeOutcome>, ProbeOutcome, IReadOnlyDictionary<string, string>> ControlPair(string firstId)
    {
        return (history, second) =>
        {
            var valid = history.TryGetValue(firstId, out var first) &&
                Known(first) && Known(second) &&
                (first.Fact("frame_is"), second.Fact("frame_is")) is ("first", "second") or ("second", "third");
            return Observations.Of(("control_pair_verified", Observations.Flag(valid)));
        };

        static bool Known(ProbeOutcome outcome) => outcome is { Kind: ProbeOutcomeKind.Succeeded, MpResultCode: 2 } &&
            outcome.Fact("frame_data") == "as-expected";
    }

    /// <summary>
    /// The observer of one frame's transform. <paramref name="withRotation"/> is false when the
    /// file the frame set was read from holds positions only, so every frame is expected unturned.
    /// </summary>
    public static Func<IReadOnlyList<double>, IReadOnlyDictionary<string, string>> Reader(bool withRotation) =>
        values => Classify(values, withRotation);

    /// <summary>
    /// Which known frame the transform is, by its position, and whether its rotation is that
    /// frame's. The position is in the fourth column when the 16 values are read row by row, and
    /// in the fourth row when they are transposed; the reading is the one that holds a position.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Classify(IReadOnlyList<double> values, bool withRotation)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!SessionSixGeometry.IsTransform(values))
        {
            return Observations.Of(
                ("frame_readable", Observations.Flag(false)),
                ("frame_data", "unreadable"),
                (Observations.FixtureComparison, Observations.Inconclusive));
        }

        double[] column = [values[3], values[7], values[11]];
        double[] row = [values[12], values[13], values[14]];
        var reading = (IsZero(column), IsZero(row)) switch
        {
            (false, true) => "as-sent",
            (true, false) => "transposed",
            (true, true) => "ambiguous",
            _ => "none"
        };
        var position = reading == "transposed" ? row : column;
        var rotation = SessionSixGeometry.Rotation(values);
        if (reading == "transposed")
        {
            rotation = SessionSixGeometry.Transpose(rotation);
        }

        var (index, scaled) = reading is "as-sent" or "transposed" ? Identify(position) : (-1, false);
        var observations = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["frame_readable"] = Observations.Flag(true),
            ["frame_reading"] = reading,
            ["frame_is"] = index < 0 ? "none" : Ordinals[index],
            ["frame_position_known"] = Observations.Flag(index >= 0),
            ["frame_position"] = index < 0 ? "not-as-expected" : scaled ? "scaled" : "as-sent"
        };
        if (index < 0)
        {
            observations["frame_rotation"] = "not-compared";
            observations["frame_data"] = "not-as-expected";
            return observations;
        }

        var angles = Frames[index].Angles;
        var expected = withRotation ? SessionSixGeometry.FixedXyz(angles[0], angles[1], angles[2]) : Identity;
        var turned = !SessionSixGeometry.Near(expected, Identity);
        var verdict = SessionSixGeometry.Near(rotation, expected) ? "as-expected"
            : turned && SessionSixGeometry.Near(rotation, Identity) ? "identity-instead"
            : turned && SessionSixGeometry.Near(rotation, SessionSixGeometry.Transpose(expected)) ? "inverse"
            : "not-as-expected";
        observations["frame_rotation"] = verdict;
        observations["frame_data"] = verdict == "as-expected" ? "as-expected" : "not-as-expected";
        return observations;
    }

    /// <summary>
    /// The verdict on an export's content in a layout whose form the harness knows on its own:
    /// the first frame layout (frame name, position, three fixed angles, optional timestamp) when
    /// <paramref name="framePrefix"/> is given, else the layout of positions only. The content is
    /// as expected when it has one line for each known frame and no other line with content, and
    /// every line holds its frame's position (all as sent, or all times the same factor) and, in
    /// the frame layout, its angles.
    /// </summary>
    public static IReadOnlyDictionary<string, string> FileFields(ReadOnlySpan<byte> content, string? framePrefix)
    {
        var lines = Encoding.UTF8.GetString(content).Split('\n')
            .Select(static line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(static tokens => tokens.Length > 0)
            .ToList();
        var seen = new HashSet<int>();
        double? factor = null;
        var names = true;
        var expected = lines.Count == Frames.Count;
        foreach (var tokens in lines)
        {
            var offset = framePrefix is null ? 0 : 1;
            var count = framePrefix is null ? 3 : 6;
            double[] numbers = [];
            expected = expected && (framePrefix is null ? tokens.Length == 3 : tokens.Length >= 7) &&
                TryNumbers(tokens.Skip(offset).Take(count), out numbers);
            if (!expected)
            {
                break;
            }

            double[] position = [numbers[0], numbers[1], numbers[2]];
            var (index, _) = Identify(position);
            if (index < 0 || !seen.Add(index))
            {
                expected = false;
                break;
            }

            // One factor for the whole file: a line in other units than the line before is not expected.
            var known = Frames[index].Position;
            var lineFactor = Dot(position, known) / Dot(known, known);
            factor ??= lineFactor;
            expected = Math.Abs(lineFactor - factor.Value) <= RelativePositionTolerance * factor.Value &&
                (framePrefix is null || Enumerable.Range(0, 3).All(angle => SessionSixGeometry.SameAngle(numbers[3 + angle], Frames[index].Angles[angle])));
            names = names && (framePrefix is null || string.Equals(tokens[0], framePrefix + Frames[index].Suffix, StringComparison.Ordinal));
            if (!expected)
            {
                break;
            }
        }

        if (!expected || factor is null)
        {
            return Observations.Of(("data_file_fields", "not-as-expected"));
        }

        var observations = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["data_file_fields"] = "as-expected",
            ["data_file_positions"] = Math.Abs(factor.Value - 1) <= RelativePositionTolerance ? "as-sent" : "scaled"
        };
        if (framePrefix is not null)
        {
            observations["data_file_frame_names"] = names ? "as-sent" : "other";
        }

        return observations;
    }

    // The known frame at this position, as sent or times one positive factor; -1 when there is none.
    private static (int Index, bool Scaled) Identify(double[] position)
    {
        for (var index = 0; index < Frames.Count; index++)
        {
            var known = Frames[index].Position;
            var factor = Dot(position, known) / Dot(known, known);
            if (!(factor > 0) || !double.IsFinite(factor))
            {
                continue;
            }

            var tolerance = RelativePositionTolerance * factor * Math.Sqrt(Dot(known, known));
            if (Enumerable.Range(0, 3).All(axis => Math.Abs(position[axis] - (factor * known[axis])) <= tolerance))
            {
                return (index, Math.Abs(factor - 1) > RelativePositionTolerance);
            }
        }

        return (-1, false);
    }

    private static bool IsZero(double[] values) => values.All(static value => Math.Abs(value) <= SessionSixGeometry.LengthTolerance);

    private static double Dot(double[] left, double[] right) => (left[0] * right[0]) + (left[1] * right[1]) + (left[2] * right[2]);

    private static bool TryNumbers(IEnumerable<string> tokens, out double[] numbers)
    {
        var parsed = new List<double>();
        foreach (var token in tokens)
        {
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            {
                numbers = [];
                return false;
            }

            parsed.Add(number);
        }

        numbers = [.. parsed];
        return true;
    }
}
