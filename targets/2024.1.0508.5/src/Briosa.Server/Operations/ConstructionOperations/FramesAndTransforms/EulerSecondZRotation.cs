namespace Briosa.Server.Operations.ConstructionOperations;

/// <summary>The axis of the middle rotation of a Z, middle, Z Euler sequence.</summary>
internal enum EulerMiddleAxis
{
    X,
    Y
}

/// <summary>
/// ZXZ and ZYZ use the same label for both Z rotations. The SDK returned the first angle
/// twice in the licensed checks. Remove the first two rotations from the input to isolate
/// the last Z rotation, then check all nine entries before returning an angle in degrees.
/// </summary>
internal static class EulerSecondZRotation
{
    // The session 6 rotation comparisons used this per-entry tolerance.
    public const double RebuildTolerance = 1e-5;

    // Preserve a getter result that already fits. A looser check here would keep a repeated
    // first angle when the two angles are close but distinguishable.
    public const double ReturnedAnswerTolerance = 1e-9;

    private const int TransformValueCount = 16;

    public static double Resolve(
        EulerMiddleAxis middleAxis,
        IReadOnlyList<double>? inputTransform,
        double firstRz,
        double middle,
        double returnedSecondRz)
    {
        if (middleAxis is not (EulerMiddleAxis.X or EulerMiddleAxis.Y) ||
            inputTransform is not { Count: TransformValueCount } || !inputTransform.All(double.IsFinite) ||
            !double.IsFinite(firstRz) || !double.IsFinite(middle) || !double.IsFinite(returnedSecondRz))
        {
            throw Unverified();
        }

        var input = Rotation.Of(inputTransform);
        var leading = Rotation.Multiply(Rotation.AboutZ(firstRz), Rotation.About(middleAxis, middle));
        if (Rebuilds(leading, returnedSecondRz, input, ReturnedAnswerTolerance))
        {
            return returnedSecondRz;
        }

        // Transpose(leading) * input is Rz(second). Its first column starts with
        // cos(second), sin(second), even when the middle angle is zero or 180 degrees.
        var cosine = (leading.M00 * input.M00) + (leading.M10 * input.M10) + (leading.M20 * input.M20);
        var sine = (leading.M01 * input.M00) + (leading.M11 * input.M10) + (leading.M21 * input.M20);
        var calculated = Math.Atan2(sine, cosine) * (180 / Math.PI);
        if (double.IsFinite(calculated) && Rebuilds(leading, calculated, input, RebuildTolerance))
        {
            return calculated;
        }

        // Rounding can make the first column alone fit the second poorly. The second
        // starts with -sin, cos. Combining both gives the least-squares Z rotation.
        var minusSine = (leading.M00 * input.M01) + (leading.M10 * input.M11) + (leading.M20 * input.M21);
        var secondCosine = (leading.M01 * input.M01) + (leading.M11 * input.M11) + (leading.M21 * input.M21);
        var combined = Math.Atan2(sine - minusSine, cosine + secondCosine) * (180 / Math.PI);
        return double.IsFinite(combined) && Rebuilds(leading, combined, input, RebuildTolerance)
            ? combined
            : throw Unverified();
    }

    private static bool Rebuilds(Rotation leading, double secondRz, Rotation input, double tolerance) =>
        Rotation.Multiply(leading, Rotation.AboutZ(secondRz)).IsWithin(input, tolerance);

    private static InvalidOperationException Unverified() =>
        new("The second Z rotation could not be verified against the input transform.");

    /// <summary>A 3 by 3 matrix, row by row.</summary>
    private readonly record struct Rotation(
        double M00, double M01, double M02,
        double M10, double M11, double M12,
        double M20, double M21, double M22)
    {
        // The upper-left 3 by 3 block of 16 values read row by row.
        public static Rotation Of(IReadOnlyList<double> values) => new(
            values[0], values[1], values[2],
            values[4], values[5], values[6],
            values[8], values[9], values[10]);

        public static Rotation About(EulerMiddleAxis axis, double degrees)
        {
            var (sine, cosine) = SinCos(degrees);
            return axis == EulerMiddleAxis.X
                ? new(1, 0, 0, 0, cosine, -sine, 0, sine, cosine)
                : new(cosine, 0, sine, 0, 1, 0, -sine, 0, cosine);
        }

        public static Rotation AboutZ(double degrees)
        {
            var (sine, cosine) = SinCos(degrees);
            return new(cosine, -sine, 0, sine, cosine, 0, 0, 0, 1);
        }

        public static Rotation Multiply(Rotation left, Rotation right) => new(
            (left.M00 * right.M00) + (left.M01 * right.M10) + (left.M02 * right.M20),
            (left.M00 * right.M01) + (left.M01 * right.M11) + (left.M02 * right.M21),
            (left.M00 * right.M02) + (left.M01 * right.M12) + (left.M02 * right.M22),
            (left.M10 * right.M00) + (left.M11 * right.M10) + (left.M12 * right.M20),
            (left.M10 * right.M01) + (left.M11 * right.M11) + (left.M12 * right.M21),
            (left.M10 * right.M02) + (left.M11 * right.M12) + (left.M12 * right.M22),
            (left.M20 * right.M00) + (left.M21 * right.M10) + (left.M22 * right.M20),
            (left.M20 * right.M01) + (left.M21 * right.M11) + (left.M22 * right.M21),
            (left.M20 * right.M02) + (left.M21 * right.M12) + (left.M22 * right.M22));

        // Written so that a value that is not a number is never within the tolerance.
        public bool IsWithin(Rotation other, double tolerance) =>
            Math.Abs(M00 - other.M00) <= tolerance && Math.Abs(M01 - other.M01) <= tolerance &&
            Math.Abs(M02 - other.M02) <= tolerance && Math.Abs(M10 - other.M10) <= tolerance &&
            Math.Abs(M11 - other.M11) <= tolerance && Math.Abs(M12 - other.M12) <= tolerance &&
            Math.Abs(M20 - other.M20) <= tolerance && Math.Abs(M21 - other.M21) <= tolerance &&
            Math.Abs(M22 - other.M22) <= tolerance;

        private static (double Sine, double Cosine) SinCos(double degrees) => Math.SinCos(degrees * (Math.PI / 180));
    }
}
