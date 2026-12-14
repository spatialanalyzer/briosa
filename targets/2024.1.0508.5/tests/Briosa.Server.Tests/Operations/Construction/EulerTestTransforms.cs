using Api = global::Briosa;

namespace Briosa.Server.Tests;

/// <summary>
/// Known rotations for the Euler decomposition tests (#554). Every rotation is the matrix of a
/// quaternion product, so an expected value never comes from the server's own matrix
/// arithmetic.
/// </summary>
internal static class EulerTestTransforms
{
    /// <summary>The transform of <see cref="Values"/> as a request carries it.</summary>
    public static Api.Transform Transform(char axis, double first, double middle, double second, double[] translation) =>
        new() { Values = { Values(axis, first, middle, second, translation) } };

    /// <summary>
    /// The 16 values of Rz(first) R(middle) Rz(second) at a translation, row by row. R turns
    /// about <paramref name="axis"/> ('X' or 'Y'); angles are in degrees.
    /// </summary>
    public static double[] Values(char axis, double first, double middle, double second, double[] translation)
    {
        var rotation = Rotation(axis, first, middle, second);
        return
        [
            rotation[0], rotation[1], rotation[2], translation[0],
            rotation[3], rotation[4], rotation[5], translation[1],
            rotation[6], rotation[7], rotation[8], translation[2],
            0, 0, 0, 1
        ];
    }

    /// <summary>The rotation of the unit quaternion q(Z, first) q(axis, middle) q(Z, second), row by row.</summary>
    public static double[] Rotation(char axis, double first, double middle, double second)
    {
        var (w, x, y, z) = Multiply(Multiply(About('Z', first), About(axis, middle)), About('Z', second));
        return
        [
            1 - (2 * ((y * y) + (z * z))), 2 * ((x * y) - (w * z)), 2 * ((x * z) + (w * y)),
            2 * ((x * y) + (w * z)), 1 - (2 * ((x * x) + (z * z))), 2 * ((y * z) - (w * x)),
            2 * ((x * z) - (w * y)), 2 * ((y * z) + (w * x)), 1 - (2 * ((x * x) + (y * y)))
        ];
    }

    /// <summary>The largest difference between the rotation of 16 values and a rotation of nine.</summary>
    public static double LargestDifference(IReadOnlyList<double> values, double[] rotation)
    {
        var largest = 0d;
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                largest = Math.Max(largest, Math.Abs(rotation[(row * 3) + column] - values[(row * 4) + column]));
            }
        }

        return largest;
    }

    private static (double W, double X, double Y, double Z) About(char axis, double degrees)
    {
        var (sine, cosine) = Math.SinCos(degrees * Math.PI / 360);
        return (cosine, axis == 'X' ? sine : 0, axis == 'Y' ? sine : 0, axis == 'Z' ? sine : 0);
    }

    private static (double W, double X, double Y, double Z) Multiply(
        (double W, double X, double Y, double Z) left, (double W, double X, double Y, double Z) right) =>
        ((left.W * right.W) - (left.X * right.X) - (left.Y * right.Y) - (left.Z * right.Z),
            (left.W * right.X) + (left.X * right.W) + (left.Y * right.Z) - (left.Z * right.Y),
            (left.W * right.Y) - (left.X * right.Z) + (left.Y * right.W) + (left.Z * right.X),
            (left.W * right.Z) + (left.X * right.Y) - (left.Y * right.X) + (left.Z * right.W));
}
