using Briosa.Server.Operations.ConstructionOperations;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

/// <summary>
/// The checked second Z rotation of the ZXZ and ZYZ Euler decompositions (#554), without a
/// host. Every expected angle is the one a test built its transform from, and every rebuilt
/// rotation is a quaternion product (see <see cref="EulerTestTransforms"/>).
/// </summary>
public sealed class EulerSecondZRotationTests
{
    private static readonly double[] Origin = [0, 0, 0];

    private static readonly double[] FirstAngles = [-687, -180, -179.5, -140, -90, -33.3, 0, 12.5, 90, 112, 179.999, 180, 393];
    private static readonly double[] MiddleAngles = [-170, -110, -90, -47, -0.01, 0.01, 28.25, 47, 90, 135, 179.99, 190, 407];
    private static readonly double[] SecondAngles = [-180, -170, -95, -25, 0, 0.25, 75, 90, 112, 160.75, 180];

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public void ARepeatedFirstAngleIsReplacedByTheAngleTheTransformHolds(char axis)
    {
        var calculated = 0;
        foreach (var first in FirstAngles)
        {
            foreach (var middle in MiddleAngles)
            {
                foreach (var second in SecondAngles)
                {
                    var values = Values(axis, first, middle, second);

                    // What the SDK returns for the second read: the first Z rotation again.
                    var result = EulerSecondZRotation.Resolve(Axis(axis), values, first, middle, first);

                    AssertSameAngle(second, result, 1e-8);
                    AssertRebuilds(axis, values, first, middle, result, 1e-9);
                    if (!SameAngle(first, second, 1e-9))
                    {
                        Assert.InRange(result, -180, 180);
                        calculated++;
                    }
                }
            }
        }

        Assert.True(calculated > 1500, "The sweep must calculate most of its angles.");
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public void TheOtherMiddleAngleBranchGivesThatBranchsSecondAngle(char axis)
    {
        // Rz(a) R(b) Rz(c) is also Rz(a + 180) R(-b) Rz(c + 180).
        var values = Values(axis, 33, 47, 112);
        var result = EulerSecondZRotation.Resolve(Axis(axis), values, 33 + 180, -47, 33 + 180);

        AssertSameAngle(112 + 180, result, 1e-9);
        AssertRebuilds(axis, values, 33 + 180, -47, result, 1e-9);
    }

    [Theory]
    // A second Z rotation that is already right is returned as the SDK gave it: the same
    // number, with the SDK's own wrapping.
    [InlineData('X', 33, 47, 112, 112)]
    [InlineData('Y', 33, 47, 112, 112)]
    [InlineData('X', 33, 47, 112, 472)]
    [InlineData('Y', 33, 47, 112, -248)]
    [InlineData('X', -140, 110, -170, 190)]
    [InlineData('Y', 26, 41, 26, 26)]
    [InlineData('X', 0, 0, 0, 0)]
    [InlineData('Y', 0, 0, 0, 360)]
    public void AReturnedSecondAngleThatRebuildsTheInputIsKept(
        char axis, double first, double middle, double second, double returned)
    {
        var result = EulerSecondZRotation.Resolve(Axis(axis), Values(axis, first, middle, second), first, middle, returned);

        Assert.Equal(BitConverter.DoubleToInt64Bits(returned), BitConverter.DoubleToInt64Bits(result));
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public void ARepeatedFirstAngleCloseToTheSecondIsNotMistakenForIt(char axis)
    {
        // The two Z angles differ by less than the rebuild tolerance can see, so the repeated
        // first angle rebuilds the input within it. It is still not the second angle.
        const double first = 45;
        const double second = 45.0003;
        var values = Values(axis, first, 60, second);
        Assert.InRange(
            EulerTestTransforms.LargestDifference(values, EulerTestTransforms.Rotation(axis, first, 60, first)),
            1e-7, EulerSecondZRotation.RebuildTolerance);

        var result = EulerSecondZRotation.Resolve(Axis(axis), values, first, 60, first);

        AssertSameAngle(second, result, 1e-9);
        Assert.NotEqual(first, result);
    }

    [Theory]
    // At a middle angle of 0 only the sum of the Z angles is defined, at 180 only their
    // difference. Whatever first angle the SDK gives, the second one completes it.
    [InlineData('X', 0, 100, 0, 30)]
    [InlineData('Y', 0, 100, 0, -250)]
    [InlineData('X', 0, 30, 70, 0)]
    [InlineData('Y', 0, 30, 70, 100)]
    [InlineData('X', 180, 30, -70, 100)]
    [InlineData('Y', 180, 30, -70, 0)]
    [InlineData('X', -180, 120, 5, 77)]
    [InlineData('Y', 360, 10, 20, 30)]
    // Near a pole the first angle the SDK gives fits only loosely; the second completes it.
    [InlineData('X', 1e-7, 30, 70, 31)]
    [InlineData('Y', 0.0002, 30, 70, 100)]
    [InlineData('X', 179.9999, 30, 70, 29.5)]
    [InlineData('Y', -179.9998, 30, 70, -100)]
    public void AtAndNearAPoleAnyFirstAngleTheSdkGivesIsCompleted(
        char axis, double middle, double first, double second, double returnedFirst)
    {
        var values = Values(axis, first, middle, second);

        var result = EulerSecondZRotation.Resolve(Axis(axis), values, returnedFirst, middle, returnedFirst);

        AssertRebuilds(axis, values, returnedFirst, middle, result, EulerSecondZRotation.RebuildTolerance);
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public void TheTranslationAndTheLastRowPlayNoPart(char axis)
    {
        var values = Values(axis, -75.5, 28.25, 160.75);
        var expected = EulerSecondZRotation.Resolve(Axis(axis), values, -75.5, 28.25, -75.5);
        foreach (var index in new[] { 3, 7, 11, 12, 13, 14, 15 })
        {
            values[index] = 1e6 - (index * 12345.678);
        }

        Assert.Equal(expected, EulerSecondZRotation.Resolve(Axis(axis), values, -75.5, 28.25, -75.5));
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public void TheRebuildToleranceIsTheLimit(char axis)
    {
        // A change of the last rotation value alone cannot be made up for by any Z angle, so
        // the rebuilt rotation is off by exactly that change.
        var inside = Values(axis, 33, 47, 112);
        inside[10] += EulerSecondZRotation.RebuildTolerance * 0.9;
        AssertSameAngle(112, EulerSecondZRotation.Resolve(Axis(axis), inside, 33, 47, 33), 1e-9);

        var outside = Values(axis, 33, 47, 112);
        outside[10] += EulerSecondZRotation.RebuildTolerance * 1.1;
        Assert.Throws<InvalidOperationException>(() => EulerSecondZRotation.Resolve(Axis(axis), outside, 33, 47, 33));
    }

    [Fact]
    public void TheTolerancesAreTheReviewedOnes()
    {
        Assert.Equal(1e-5, EulerSecondZRotation.RebuildTolerance);
        Assert.Equal(1e-9, EulerSecondZRotation.ReturnedAnswerTolerance);
    }

    public static TheoryData<char, string> Unverifiable()
    {
        var data = new TheoryData<char, string>();
        foreach (var axis in "XY")
        {
            foreach (var name in new[]
            {
                "radians", "transposed", "column-order", "middle-off", "first-off", "negated-middle", "other-middle-axis",
                "scaled", "sheared", "mirrored", "zero", "counting", "identity-for-a-turned-answer"
            })
            {
                data.Add(axis, name);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Unverifiable))]
    public void WhatCannotRebuildTheInputIsRefused(char axis, string name)
    {
        const double first = 33;
        const double middle = 47;
        const double second = 112;
        var values = Values(axis, first, middle, second);
        var (returnedFirst, returnedMiddle) = (first, middle);
        switch (name)
        {
            case "radians":
                (returnedFirst, returnedMiddle) = (first * Math.PI / 180, middle * Math.PI / 180);
                break;
            case "transposed":
                (returnedFirst, returnedMiddle) = (-second, -middle);
                break;
            case "column-order":
                values = Transposed(values);
                break;
            case "middle-off":
                returnedMiddle += 0.01;
                break;
            case "first-off":
                returnedFirst += 0.01;
                break;
            case "negated-middle":
                returnedMiddle = -middle;
                break;
            case "other-middle-axis":
                values = Values(axis == 'X' ? 'Y' : 'X', first, middle, second);
                break;
            case "scaled":
                foreach (var index in new[] { 0, 1, 2, 4, 5, 6, 8, 9, 10 })
                {
                    values[index] *= 1.001;
                }

                break;
            case "sheared":
                values[1] += 0.001;
                break;
            case "mirrored":
                foreach (var index in new[] { 8, 9, 10 })
                {
                    values[index] = -values[index];
                }

                break;
            case "zero":
                values = new double[16];
                break;
            case "counting":
                values = [.. Enumerable.Range(0, 16).Select(static index => (double)index)];
                break;
            case "identity-for-a-turned-answer":
                values = Values(axis, 0, 0, 0);
                break;
            default:
                throw new InvalidOperationException("Unknown case.");
        }

        var exception = Assert.Throws<InvalidOperationException>(
            () => EulerSecondZRotation.Resolve(Axis(axis), values, returnedFirst, returnedMiddle, returnedFirst));

        // The message names no value of the transform or of an angle.
        Assert.Equal("The second Z rotation could not be verified against the input transform.", exception.Message);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void AValueThatIsNotFiniteIsRefusedWhereverItIs(double value)
    {
        foreach (var axis in "XY")
        {
            // Every one of the 16 values, the translation and the last row included.
            for (var index = 0; index < 16; index++)
            {
                var values = Values(axis, 33, 47, 112);
                values[index] = value;
                Assert.Throws<InvalidOperationException>(() => EulerSecondZRotation.Resolve(Axis(axis), values, 33, 47, 33));
            }

            // Each returned angle, the second included even though it would be replaced.
            var good = Values(axis, 33, 47, 112);
            Assert.Throws<InvalidOperationException>(() => EulerSecondZRotation.Resolve(Axis(axis), good, value, 47, 33));
            Assert.Throws<InvalidOperationException>(() => EulerSecondZRotation.Resolve(Axis(axis), good, 33, value, 33));
            Assert.Throws<InvalidOperationException>(() => EulerSecondZRotation.Resolve(Axis(axis), good, 33, 47, value));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(15)]
    [InlineData(17)]
    public void ATransformWithoutSixteenValuesIsRefused(int count)
    {
        var values = Values('X', 33, 47, 112).Concat(new double[1]).Take(count).ToArray();

        Assert.Throws<InvalidOperationException>(() => EulerSecondZRotation.Resolve(EulerMiddleAxis.X, values, 33, 47, 33));
        Assert.Throws<InvalidOperationException>(() => EulerSecondZRotation.Resolve(EulerMiddleAxis.X, null, 33, 47, 33));
    }

    [Fact]
    public void AnUnknownMiddleAxisIsRefused()
    {
        var values = Values('X', 33, 47, 112);

        Assert.Throws<InvalidOperationException>(() => EulerSecondZRotation.Resolve((EulerMiddleAxis)2, values, 33, 47, 33));
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public void WhateverIsReturnedRebuildsTheInput(char axis)
    {
        // Rotations with noise on the values and on the returned angles, from far below the
        // tolerance to far above it, and 16 arbitrary values. An angle either comes back and
        // rebuilds the input, or nothing comes back.
        var random = new Sequence(554);
        var (returned, refused) = (0, 0);
        for (var run = 0; run < 4000; run++)
        {
            var first = Angle(random);
            var middle = Angle(random);
            var values = run % 10 == 9
                ? [.. Enumerable.Range(0, 16).Select(_ => (random.Next() * 4) - 2)]
                : Values(axis, first, middle, Angle(random));
            var noise = Math.Pow(10, -12 + (run % 11));
            for (var index = 0; index < 11; index++)
            {
                values[index] += ((random.Next() * 2) - 1) * noise;
            }

            var returnedFirst = first + (((random.Next() * 2) - 1) * noise * 50);
            var returnedMiddle = middle + (((random.Next() * 2) - 1) * noise * 50);
            double result;
            try
            {
                result = EulerSecondZRotation.Resolve(Axis(axis), values, returnedFirst, returnedMiddle, returnedFirst);
            }
            catch (InvalidOperationException)
            {
                refused++;
                continue;
            }

            returned++;
            AssertRebuilds(axis, values, returnedFirst, returnedMiddle, result, EulerSecondZRotation.RebuildTolerance + 1e-12);
        }

        Assert.True(returned > 500 && refused > 500, $"Both outcomes must be exercised: {returned} returned, {refused} refused.");
    }

    [Fact]
    public void TheZxzResultKeepsEveryOtherOutputAndTheExecutionDetails()
    {
        double[] translation = [1250.5, -340.25, 78.125];
        var request = new Api.DecomposeTransformIntoDoublesEulerZxzRequest
        {
            InputTransform = EulerTestTransforms.Transform('X', -140, 110, 25, translation)
        };
        var completed = Success("Euler Rx", [.. translation, -140, 110, -140]);

        var result = DecomposeTransformIntoDoublesEulerZxzOperation.CreateResult(request, completed);

        Assert.Equal((1250.5, -340.25, 78.125, -140d, 110d), (result.X, result.Y, result.Z, result.FirstRz, result.Rx));
        AssertSameAngle(25, result.SecondRz, 1e-9);
        Assert.Same(completed.Details, result.Execution);
    }

    [Fact]
    public void TheZyzResultKeepsEveryOtherOutputAndTheExecutionDetails()
    {
        double[] translation = [1250.5, -340.25, 78.125];
        var request = new Api.DecomposeTransformIntoDoublesEulerZyzRequest
        {
            InputTransform = EulerTestTransforms.Transform('Y', -140, 110, 25, translation)
        };
        var completed = Success("Euler Ry", [.. translation, -140, 110, -140]);

        var result = DecomposeTransformIntoDoublesEulerZyzOperation.CreateResult(request, completed);

        Assert.Equal((1250.5, -340.25, 78.125, -140d, 110d), (result.X, result.Y, result.Z, result.FirstRz, result.Ry));
        AssertSameAngle(25, result.SecondRz, 1e-9);
        Assert.Same(completed.Details, result.Execution);
    }

    [Fact]
    public void EachSequenceChecksItsOwnMiddleAxis()
    {
        // The same angles about the other middle axis are another rotation.
        double[] outputs = [0, 0, 0, 33, 47, 33];
        var zxz = new Api.DecomposeTransformIntoDoublesEulerZxzRequest { InputTransform = EulerTestTransforms.Transform('Y', 33, 47, 112, Origin) };
        var zyz = new Api.DecomposeTransformIntoDoublesEulerZyzRequest { InputTransform = EulerTestTransforms.Transform('X', 33, 47, 112, Origin) };

        Assert.Throws<InvalidOperationException>(
            () => DecomposeTransformIntoDoublesEulerZxzOperation.CreateResult(zxz, Success("Euler Rx", outputs)));
        Assert.Throws<InvalidOperationException>(
            () => DecomposeTransformIntoDoublesEulerZyzOperation.CreateResult(zyz, Success("Euler Ry", outputs)));
    }

    [Fact]
    public void ARequestWithoutATransformGivesNoResult()
    {
        double[] outputs = [0, 0, 0, 33, 47, 33];

        Assert.Throws<InvalidOperationException>(
            () => DecomposeTransformIntoDoublesEulerZxzOperation.CreateResult(new(), Success("Euler Rx", outputs)));
        Assert.Throws<InvalidOperationException>(
            () => DecomposeTransformIntoDoublesEulerZyzOperation.CreateResult(new(), Success("Euler Ry", outputs)));
    }

    private static double Angle(Sequence random) => (random.Next() * 720) - 360;

    private static EulerMiddleAxis Axis(char axis) => axis == 'X' ? EulerMiddleAxis.X : EulerMiddleAxis.Y;

    private static double[] Values(char axis, double first, double middle, double second) =>
        EulerTestTransforms.Values(axis, first, middle, second, [1250.5, -340.25, 78.125]);

    private static double[] Transposed(double[] values)
    {
        var transposed = (double[])values.Clone();
        foreach (var (row, column) in new[] { (0, 1), (0, 2), (1, 2) })
        {
            (transposed[(row * 4) + column], transposed[(column * 4) + row]) = (values[(column * 4) + row], values[(row * 4) + column]);
        }

        return transposed;
    }

    private static bool SameAngle(double left, double right, double tolerance) =>
        Math.Abs(Math.IEEERemainder(left - right, 360)) <= tolerance;

    private static void AssertSameAngle(double expected, double actual, double tolerance) =>
        Assert.InRange(Math.Abs(Math.IEEERemainder(actual - expected, 360)), 0, tolerance);

    private static void AssertRebuilds(char axis, double[] values, double first, double middle, double second, double tolerance) =>
        Assert.InRange(
            EulerTestTransforms.LargestDifference(values, EulerTestTransforms.Rotation(axis, first, middle, second)),
            0, tolerance);

    // A fixed sequence of values from 0 up to 1, the same on every run.
    private sealed class Sequence(ulong seed)
    {
        private ulong _state = seed;

        public double Next()
        {
            _state = unchecked((_state * 6364136223846793005UL) + 1442695040888963407UL);
            return (_state >> 11) * (1.0 / (1UL << 53));
        }
    }

    private static SuccessfulOperationExecution Success(string middleLabel, double[] outputs)
    {
        string[] labels = ["X", "Y", "Z", "Euler Rz", middleLabel, "Euler Rz"];
        WorkerMpOutputValue[] values =
        [
            .. labels.Select((label, index) => new WorkerRetrievedOutput(label, WorkerMpValueKind.FloatingPoint, new WorkerDoubleValue(outputs[index])))
        ];
        return new(WorkerMpExecutionResult.FromEvidence(true, true, true, 2, 1, values, "completed"), new Api.MpExecutionDetails());
    }
}
