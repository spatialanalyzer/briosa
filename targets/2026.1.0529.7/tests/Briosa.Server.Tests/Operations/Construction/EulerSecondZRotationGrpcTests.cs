using System.Runtime.InteropServices;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Grpc.Core;
using Api = global::Briosa;

namespace Briosa.Server.Tests;

/// <summary>
/// Decompose Transform into Doubles (Euler ZXZ) and (Euler ZYZ) (#554), from the generated
/// client through the gRPC service, the real private control frame and the production worker
/// adapter, to a scripted managed SDK and back.
/// <list type="bullet">
/// <item>Both Z rotations have the label <c>Euler Rz</c>, and the scripted SDK answers a double
/// getter by its label, as the licensed probes saw SpatialAnalyzer do. So the second read
/// returns the first Z rotation again, and the SDK never states the second one.</item>
/// <item>The expected second Z rotation comes from the angles each test builds its transform
/// from, and every rebuilt rotation is a quaternion product. Neither uses the server's own
/// arithmetic.</item>
/// <item>The SDK sequence stays one step, one transform setter and six named reads. A result
/// is returned only when its three angles rebuild the rotation that was sent.</item>
/// </list>
/// </summary>
public sealed class EulerSecondZRotationGrpcTests
{
    private const string ZLabel = "Euler Rz";

    // How closely a quaternion product of the returned angles must match the transform sent.
    private const double RebuildTolerance = 1e-9;

    // The server accepts a result that rebuilds the input within this much.
    private const double ServerTolerance = 1e-5;

    private static readonly double[] Translation = [1250.5, -340.25, 78.125];

    // First Z, middle and second Z angles in degrees. The two Z angles differ and the middle
    // angle is away from 0 and 180, so a repeated first angle cannot rebuild the rotation.
    private static readonly double[][] Rotations =
    [
        [33, 47, 112],
        [-140, 110, 25],
        [20, 50, 75],
        [-75.5, 28.25, 160.75],
        [170, 135, -170],
        [5, 90, -95],
        [0.5, 0.75, -1.25],
        [-179.5, 179, 0.25],
        [61, -64, -118]
    ];

    public static TheoryData<char, double, double, double> DistinctRotations()
    {
        var data = new TheoryData<char, double, double, double>();
        foreach (var axis in "XY")
        {
            foreach (var rotation in Rotations)
            {
                data.Add(axis, rotation[0], rotation[1], rotation[2]);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(DistinctRotations))]
    public async Task TheReturnedAnglesRebuildTheTransformSent(char axis, double first, double middle, double second)
    {
        var values = Transform(axis, first, middle, second);
        var (worker, result) = await DecomposeAsync(axis, values, Sdk(axis, first, middle)).ConfigureAwait(true);

        // The translation, the first Z rotation and the middle angle are the SDK's own answers.
        Assert.Equal(Translation, result.Translation);
        Assert.Equal((first, middle), (result.FirstRz, result.Middle));
        AssertSameAngle(second, result.SecondRz);
        AssertRebuilds(axis, values, result, RebuildTolerance);
        Assert.Equal((Api.MpExecutionState.Succeeded, 2), (result.Execution.State, result.Execution.MpResultCode));
        AssertSixOutputsRetrieved(axis, result.Execution);
        AssertOneStepWithSixNamedReads(worker, axis, values);
    }

    [Theory]
    [MemberData(nameof(DistinctRotations))]
    public async Task TheOtherMiddleAngleBranchRebuildsToo(char axis, double first, double middle, double second)
    {
        // Rz(a) R(b) Rz(c) is also Rz(a + 180) R(-b) Rz(c + 180).
        var values = Transform(axis, first, middle, second);
        var (worker, result) = await DecomposeAsync(axis, values, Sdk(axis, first + 180, -middle)).ConfigureAwait(true);

        Assert.Equal((first + 180, -middle), (result.FirstRz, result.Middle));
        AssertSameAngle(second + 180, result.SecondRz);
        AssertRebuilds(axis, values, result, RebuildTolerance);
        AssertOneStepWithSixNamedReads(worker, axis, values);
    }

    [Theory]
    [InlineData('X', 360)]
    [InlineData('Y', 360)]
    [InlineData('X', -720)]
    [InlineData('Y', -720)]
    public async Task AWrappedFirstAngleRebuilds(char axis, double turn)
    {
        var values = Transform(axis, 33, 47, 112);
        var (_, result) = await DecomposeAsync(axis, values, Sdk(axis, 33 + turn, 47)).ConfigureAwait(true);

        Assert.Equal(33 + turn, result.FirstRz);
        AssertSameAngle(112, result.SecondRz);
        AssertRebuilds(axis, values, result, RebuildTolerance);
    }

    [Theory]
    [InlineData('X', 26, 41, 26)]
    [InlineData('Y', 26, 41, 26)]
    // The SDK's own wrapping of an angle that is already right is kept as it is.
    [InlineData('X', 386, 41, 386)]
    [InlineData('Y', -334, 41, -334)]
    [InlineData('X', 0, 0, 0)]
    [InlineData('Y', -90, 90, -90)]
    public async Task EqualZRotationsKeepTheSdkAnswer(char axis, double first, double middle, double second)
    {
        var values = Transform(axis, first, middle, second);
        var (worker, result) = await DecomposeAsync(axis, values, Sdk(axis, first, middle)).ConfigureAwait(true);

        Assert.Equal((first, middle, second), (result.FirstRz, result.Middle, result.SecondRz));
        AssertRebuilds(axis, values, result, RebuildTolerance);
        AssertOneStepWithSixNamedReads(worker, axis, values);
    }

    [Theory]
    // At a middle angle of 0 only the sum of the Z angles is defined, at 180 only their
    // difference. Whatever first angle the SDK gives, the second one completes it.
    [InlineData('X', 0, 30, 70)]
    [InlineData('Y', 0, 30, 70)]
    [InlineData('X', 0, 100, 0)]
    [InlineData('Y', 0, -250, 350)]
    [InlineData('X', 180, 30, -70)]
    [InlineData('Y', 180, 30, -70)]
    [InlineData('X', -180, 120, 5)]
    [InlineData('Y', 180, 0, 100)]
    // Near a pole.
    [InlineData('X', 1e-7, 30, 70)]
    [InlineData('Y', 0.0005, 30, 70)]
    [InlineData('X', 179.99999, 30, 70)]
    [InlineData('Y', -179.9995, 30, 70)]
    public async Task AtAndNearAPoleTheSecondAngleCompletesTheFirst(char axis, double middle, double first, double second)
    {
        var values = Transform(axis, first, middle, second);
        var (_, result) = await DecomposeAsync(axis, values, Sdk(axis, first, middle)).ConfigureAwait(true);

        Assert.Equal((first, middle), (result.FirstRz, result.Middle));
        AssertRebuilds(axis, values, result, RebuildTolerance);
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public async Task PartialSuccessReturnsTheSameCheckedAngles(char axis)
    {
        var values = Transform(axis, -140, 110, 25);
        var (worker, result) = await DecomposeAsync(axis, values, Sdk(axis, -140, 110, mpResultCode: 4)).ConfigureAwait(true);

        Assert.Equal((Api.MpExecutionState.PartialSuccess, 4), (result.Execution.State, result.Execution.MpResultCode));
        AssertSameAngle(25, result.SecondRz);
        AssertRebuilds(axis, values, result, RebuildTolerance);
        AssertSixOutputsRetrieved(axis, result.Execution);
        AssertOneStepWithSixNamedReads(worker, axis, values);
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public async Task ARoundedTransformStillRebuildsWithinTheTolerance(char axis)
    {
        // The caller's values carry seven decimals; the SDK's two angles are those of the
        // exact rotation.
        double[] values = [.. Transform(axis, 33, 47, 112).Select(static value => Math.Round(value, 7))];
        var (_, result) = await DecomposeAsync(axis, values, Sdk(axis, 33, 47)).ConfigureAwait(true);

        Assert.InRange(Math.Abs(Math.IEEERemainder(result.SecondRz - 112, 360)), 0, 1e-4);
        AssertRebuilds(axis, values, result, ServerTolerance);
    }

    [Theory]
    [InlineData('X', 1, 103, 1)]
    [InlineData('Y', 19, 86, 19)]
    [InlineData('X', -20, 125, 8)]
    [InlineData('Y', 111, 160, 53)]
    public async Task FiveDecimalRotationsCanNeedBothColumns(char axis, double first, double middle, double second)
    {
        // At five decimal places the first column alone gives a Z angle that misses
        // the tolerance on the second column. The SDK still reads the first Z twice.
        double[] values = [.. Transform(axis, first, middle, second).Select(static value => Math.Round(value, 5))];
        var (worker, result) = await DecomposeAsync(axis, values, Sdk(axis, first, middle)).ConfigureAwait(true);

        Assert.Equal((first, middle), (result.FirstRz, result.Middle));
        Assert.InRange(Math.Abs(Math.IEEERemainder(result.SecondRz - second, 360)), 0, 1e-4);
        AssertRebuilds(axis, values, result, ServerTolerance);
        AssertSixOutputsRetrieved(axis, result.Execution);
        AssertOneStepWithSixNamedReads(worker, axis, values);
    }

    public static TheoryData<char, string> UnverifiableAnswers()
    {
        var data = new TheoryData<char, string>();
        foreach (var axis in "XY")
        {
            foreach (var name in new[]
            {
                "radians", "transposed", "middle-off", "first-off", "scaled-input", "sheared-input",
                "mirrored-input", "zero-input", "counting-input", "other-middle-axis"
            })
            {
                data.Add(axis, name);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(UnverifiableAnswers))]
    public async Task AnAnswerThatCannotRebuildTheTransformFailsAfterTheCompletedStep(char axis, string name)
    {
        const double first = 33;
        const double middle = 47;
        const double second = 112;
        var values = Transform(axis, first, middle, second);
        var script = Sdk(axis, first, middle);
        switch (name)
        {
            case "radians":
                script = Sdk(axis, first * Math.PI / 180, middle * Math.PI / 180);
                break;
            case "transposed":
                // The angles of the inverse rotation: what a reading of the 16 values column
                // by column would decompose.
                script = Sdk(axis, -second, -middle);
                break;
            case "middle-off":
                script = Sdk(axis, first, middle + 0.01);
                break;
            case "first-off":
                // With a middle angle away from the poles, no second Z rotation makes up for a
                // first one that is off.
                script = Sdk(axis, first + 0.01, middle);
                break;
            case "scaled-input":
                for (var index = 0; index < 11; index++)
                {
                    values[index] = index % 4 == 3 ? values[index] : values[index] * 1.001;
                }

                break;
            case "sheared-input":
                values[1] += 0.001;
                break;
            case "mirrored-input":
                values[8] = -values[8];
                values[9] = -values[9];
                values[10] = -values[10];
                break;
            case "zero-input":
                values = new double[16];
                break;
            case "counting-input":
                values = [.. Enumerable.Range(0, 16).Select(static index => (double)index)];
                break;
            case "other-middle-axis":
                values = Transform(axis == 'X' ? 'Y' : 'X', first, middle, second);
                break;
            default:
                throw new InvalidOperationException("Unknown case.");
        }

        var (worker, exception) = await FailsAsync(axis, values, script).ConfigureAwait(true);

        // The step completed and every getter answered, so those facts are reported as they
        // are; no angle is returned, and the step is not run again.
        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(OperationId(axis), error.OperationId);
        Assert.Equal(
            (Api.OperationFailureKind.Internal, "result-mapping-failed", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal((Api.ReplayGuidance.DoNotReplay, Api.ReplaySafety.Unsafe), (error.ReplayGuidance, error.ReplaySafety));
        Assert.Equal((Api.MpExecutionState.Succeeded, 2), (error.MpExecution.State, error.MpExecution.MpResultCode));
        AssertSixOutputsRetrieved(axis, error.MpExecution);
        AssertOneStepWithSixNamedReads(worker, axis, values);
        Assert.DoesNotContain("33", exception.Status.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData('X', 3)]
    [InlineData('Y', 3)]
    [InlineData('X', 0)]
    [InlineData('Y', 5)]
    public async Task AStepThatDidNotSucceedReadsNoAngle(char axis, int mpResultCode)
    {
        var values = Transform(axis, 33, 47, 112);
        var (worker, exception) = await FailsAsync(axis, values, Sdk(axis, 33, 47, mpResultCode)).ConfigureAwait(true);

        Assert.Equal(StatusCode.FailedPrecondition, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.MpFailure, "mp-command-failed", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal((Api.MpExecutionState.Failed, mpResultCode), (error.MpExecution.State, error.MpExecution.MpResultCode));
        Assert.All(error.MpExecution.OutputRetrievals, static output => Assert.Equal(Api.OutputRetrievalState.NotAttempted, output.State));
        Assert.Equal(["ExecuteStep()", "GetMPStepResult()"], Assert.Single(worker.SdkCalls).Skip(2));
    }

    [Theory]
    [InlineData('X', 2, Api.MpExecutionState.Succeeded)]
    [InlineData('Y', 2, Api.MpExecutionState.Succeeded)]
    [InlineData('X', 4, Api.MpExecutionState.PartialSuccess)]
    [InlineData('Y', 4, Api.MpExecutionState.PartialSuccess)]
    public async Task ARefusedZGetterFailsBothZRotationsAndNothingIsCalculated(
        char axis, int mpResultCode, Api.MpExecutionState state)
    {
        // The two reads share the label, so a getter that refuses it refuses both.
        var values = Transform(axis, 33, 47, 112);
        var script = Sdk(axis, 33, 47, mpResultCode);
        script.Getters[ZLabel] = SdkGetter.Refuses;

        var (worker, exception) = await FailsAsync(axis, values, script).ConfigureAwait(true);

        AssertOutputRetrievalFailure(exception, axis, state, mpResultCode, "first_rz", "second_rz");
        AssertOneStepWithSixNamedReads(worker, axis, values);
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public async Task ARefusedMiddleGetterFailsOnlyThatOutput(char axis)
    {
        var values = Transform(axis, 33, 47, 112);
        var script = Sdk(axis, 33, 47);
        script.Getters[MiddleLabel(axis)] = SdkGetter.Refuses;

        var (worker, exception) = await FailsAsync(axis, values, script).ConfigureAwait(true);

        AssertOutputRetrievalFailure(exception, axis, Api.MpExecutionState.Succeeded, 2, MiddleField(axis));
        AssertOneStepWithSixNamedReads(worker, axis, values);
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public async Task ARefusedTranslationGetterFailsOnlyThatOutput(char axis)
    {
        var values = Transform(axis, 33, 47, 112);
        var script = Sdk(axis, 33, 47);
        script.Getters["Y"] = SdkGetter.Refuses;

        var (worker, exception) = await FailsAsync(axis, values, script).ConfigureAwait(true);

        AssertOutputRetrievalFailure(exception, axis, Api.MpExecutionState.Succeeded, 2, "y");
        AssertOneStepWithSixNamedReads(worker, axis, values);
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public async Task AFaultedZGetterStaysAnSdkCallFault(char axis)
    {
        var values = Transform(axis, 33, 47, 112);
        var script = Sdk(axis, 33, 47);
        script.Getters[ZLabel] = SdkGetter.Throws(ComFault());

        var (worker, exception) = await FailsAsync(axis, values, script).ConfigureAwait(true);

        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.SdkCallFaulted, "sdk-output-getter-faulted", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal(Api.ReplayGuidance.DoNotReplay, error.ReplayGuidance);
        Assert.Equal(
            Fields(axis).Select(field => (field, field is "first_rz" or "second_rz"
                ? Api.OutputRetrievalState.Failed
                : Api.OutputRetrievalState.Retrieved)),
            error.MpExecution.OutputRetrievals.Select(static output => (output.FieldName, output.State)));
        AssertOneStepWithSixNamedReads(worker, axis, values);
        Assert.DoesNotContain("fault text", exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheOtherDecompositionsReturnTheSdkAnswersUnchecked()
    {
        // Their six labels are distinct, so nothing is calculated or compared for them, even
        // for 16 values that are no rotation.
        var script = new SdkScript();
        string[] labels = ["X", "Y", "Z", "Euler Rx", "Euler Ry", "Euler Rz", "Rx (Roll)", "Ry (Pitch)", "Rz (Yaw)"];
        for (var index = 0; index < labels.Length; index++)
        {
            script.Getters[labels[index]] = SdkGetter.Delivers(index + 1d);
        }

        var worker = new AdapterWorker(script);
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        var client = Client(host);
        var transform = new Api.Transform { Values = { Enumerable.Range(0, 16).Select(static index => (double)index) } };

        var xyz = await client.DecomposeTransformIntoDoublesEulerXyzAsync(new() { InputTransform = transform }, deadline: Deadline);
        var zyx = await client.DecomposeTransformIntoDoublesEulerZyxAsync(new() { InputTransform = transform }, deadline: Deadline);
        var fixedXyz = await client.DecomposeTransformIntoDoublesFixedXyzAsync(new() { InputTransform = transform }, deadline: Deadline);

        Assert.Equal((1d, 2d, 3d, 4d, 5d, 6d), (xyz.X, xyz.Y, xyz.Z, xyz.Rx, xyz.Ry, xyz.Rz));
        Assert.Equal((1d, 2d, 3d, 6d, 5d, 4d), (zyx.X, zyx.Y, zyx.Z, zyx.Rz, zyx.Ry, zyx.Rx));
        Assert.Equal((1d, 2d, 3d, 7d, 8d, 9d), (fixedXyz.X, fixedXyz.Y, fixedXyz.Z, fixedXyz.Rx, fixedXyz.Ry, fixedXyz.Rz));
        Assert.Equal(3, worker.Commands.Count);
    }

    private static async Task<(AdapterWorker Worker, Decomposition Result)> DecomposeAsync(
        char axis, double[] values, SdkScript script)
    {
        var worker = new AdapterWorker(script);
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        return (worker, await CallAsync(host, axis, values).ConfigureAwait(true));
    }

    private static async Task<(AdapterWorker Worker, RpcException Exception)> FailsAsync(
        char axis, double[] values, SdkScript script)
    {
        var worker = new AdapterWorker(script);
        var host = await StartAsync(worker).ConfigureAwait(true);
        await using var running = host.ConfigureAwait(true);
        var exception = await Assert.ThrowsAsync<RpcException>(() => CallAsync(host, axis, values)).ConfigureAwait(true);
        return (worker, exception);
    }

    // Every output must be held by the result: one that is absent is never read as zero.
    private static async Task<Decomposition> CallAsync(GrpcTestHost host, char axis, double[] values)
    {
        var transform = new Api.Transform { Values = { values } };
        if (axis == 'X')
        {
            var zxz = await Client(host).DecomposeTransformIntoDoublesEulerZxzAsync(new() { InputTransform = transform }, deadline: Deadline);
            Assert.True(zxz.HasX && zxz.HasY && zxz.HasZ && zxz.HasFirstRz && zxz.HasRx && zxz.HasSecondRz);
            return new([zxz.X, zxz.Y, zxz.Z], zxz.FirstRz, zxz.Rx, zxz.SecondRz, zxz.Execution);
        }

        var zyz = await Client(host).DecomposeTransformIntoDoublesEulerZyzAsync(new() { InputTransform = transform }, deadline: Deadline);
        Assert.True(zyz.HasX && zyz.HasY && zyz.HasZ && zyz.HasFirstRz && zyz.HasRy && zyz.HasSecondRz);
        return new([zyz.X, zyz.Y, zyz.Z], zyz.FirstRz, zyz.Ry, zyz.SecondRz, zyz.Execution);
    }

    // What the SDK holds after the step: one value per label. The label of the two Z rotations
    // holds the first one, so both reads of it return that angle.
    private static SdkScript Sdk(char axis, double firstRz, double middle, int mpResultCode = 2)
    {
        var script = new SdkScript { MpResultCode = mpResultCode };
        script.Getters["X"] = SdkGetter.Delivers(Translation[0]);
        script.Getters["Y"] = SdkGetter.Delivers(Translation[1]);
        script.Getters["Z"] = SdkGetter.Delivers(Translation[2]);
        script.Getters[ZLabel] = SdkGetter.Delivers(firstRz);
        script.Getters[MiddleLabel(axis)] = SdkGetter.Delivers(middle);
        return script;
    }

    private static void AssertSameAngle(double expected, double actual) =>
        Assert.InRange(Math.Abs(Math.IEEERemainder(actual - expected, 360)), 0, 1e-9);

    private static void AssertRebuilds(char axis, double[] values, Decomposition result, double tolerance)
    {
        var rebuilt = Rotation(axis, result.FirstRz, result.Middle, result.SecondRz);
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                Assert.InRange(Math.Abs(rebuilt[(row * 3) + column] - values[(row * 4) + column]), 0, tolerance);
            }
        }
    }

    private static void AssertSixOutputsRetrieved(char axis, Api.MpExecutionDetails execution) =>
        Assert.Equal(
            Fields(axis).Select(static field => (field, Api.OutputRetrievalState.Retrieved, string.Empty)),
            execution.OutputRetrievals.Select(static output => (output.FieldName, output.State, output.DiagnosticCode)));

    private static void AssertOutputRetrievalFailure(
        RpcException exception, char axis, Api.MpExecutionState state, int mpResultCode, params string[] failedFields)
    {
        Assert.Equal(StatusCode.DataLoss, exception.StatusCode);
        var error = ErrorOf(exception);
        Assert.Equal(
            (Api.OperationFailureKind.OutputRetrievalFailure, "sdk-output-retrieval-failed", Api.ExecutionDisposition.Completed),
            (error.Kind, error.DiagnosticCode, error.ExecutionDisposition));
        Assert.Equal(Api.ReplayGuidance.DoNotReplay, error.ReplayGuidance);
        Assert.Equal((state, mpResultCode), (error.MpExecution.State, error.MpExecution.MpResultCode));
        Assert.Equal(
            Fields(axis).Select(field => (field, failedFields.Contains(field, StringComparer.Ordinal)
                ? Api.OutputRetrievalState.Failed
                : Api.OutputRetrievalState.Retrieved)),
            error.MpExecution.OutputRetrievals.Select(static output => (output.FieldName, output.State)));
    }

    // One dispatched command that carries the 16 values sent, one executed step, and six reads
    // by label. Neither a second step nor another getter is ever used.
    private static void AssertOneStepWithSixNamedReads(AdapterWorker worker, char axis, double[] values)
    {
        var command = Assert.Single(worker.Commands);
        Assert.Equal(OperationId(axis), command.OperationId);
        Assert.Equal(values, Assert.Single(command.InputArguments).RequireValue<WorkerTransformValue>().Values.ToArray());
        var calls = Assert.Single(worker.SdkCalls);
        Assert.Equal($"SetStep(\"Decompose Transform into Doubles (Euler Z{axis}Z)\")", calls[0]);
        Assert.StartsWith("SetTransformArg(\"Input Transform\", ", calls[1], StringComparison.Ordinal);
        Assert.Equal(
            [
                "ExecuteStep()", "GetMPStepResult()", "GetDoubleArg(\"X\")", "GetDoubleArg(\"Y\")", "GetDoubleArg(\"Z\")",
                $"GetDoubleArg(\"{ZLabel}\")", $"GetDoubleArg(\"{MiddleLabel(axis)}\")", $"GetDoubleArg(\"{ZLabel}\")"
            ],
            calls.Skip(2));
    }

    private static string OperationId(char axis) =>
        axis == 'X'
            ? "construction_operations.decompose_transform_into_doubles_euler_zxz"
            : "construction_operations.decompose_transform_into_doubles_euler_zyz";

    private static string MiddleLabel(char axis) => axis == 'X' ? "Euler Rx" : "Euler Ry";

    private static string MiddleField(char axis) => axis == 'X' ? "rx" : "ry";

    private static string[] Fields(char axis) => ["x", "y", "z", "first_rz", MiddleField(axis), "second_rz"];

    // The 16 values of Rz(first) R(middle) Rz(second) with the test translation, row by row.
    private static double[] Transform(char axis, double first, double middle, double second) =>
        EulerTestTransforms.Values(axis, first, middle, second, Translation);

    private static double[] Rotation(char axis, double first, double middle, double second) =>
        EulerTestTransforms.Rotation(axis, first, middle, second);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types", Justification = "The script raises the exact runtime type that COM interop raises for a failed HRESULT.")]
    private static COMException ComFault() => new("fault text", unchecked((int)0x80010108));

    private static Api.OperationError ErrorOf(RpcException exception) =>
        Api.OperationError.Parser.ParseFrom(Assert.Single(exception.Trailers,
            entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName).ValueBytes);

    private static Api.ConstructionOperations.ConstructionOperationsClient Client(GrpcTestHost host) => new(host.Channel);

    private static DateTime Deadline => DateTime.UtcNow.AddSeconds(20);

    private static async Task<GrpcTestHost> StartAsync(AdapterWorker worker) =>
        await GrpcTestHost.StartAsync<Briosa.Server.Operations.ConstructionOperations.ConstructionOperationsService>(worker).ConfigureAwait(true);

    private sealed record Decomposition(
        double[] Translation, double FirstRz, double Middle, double SecondRz, Api.MpExecutionDetails Execution);

    /// <summary>
    /// Takes each command across the real private control frame, runs it through the production
    /// worker adapter against the scripted SDK, and returns the adapter's result across the same
    /// frame, as the supervisor receives it.
    /// </summary>
    private sealed class AdapterWorker(SdkScript script) : IWorkerCommandExecutor
    {
        public List<WorkerMpCommand> Commands { get; } = [];

        public List<IReadOnlyList<string>> SdkCalls { get; } = [];

        public Task<WorkerExecutionOutcome> ExecuteAsync(WorkerMpCommand command, CancellationToken cancellationToken = default)
        {
            var correlationId = Guid.NewGuid();
            var received = RoundTrip(WorkerControlMessage.Execute(correlationId, command)).Command
                ?? throw new InvalidOperationException("The frame carried no command.");
            Commands.Add(received);

            var (result, calls) = ProductionWorkerAdapterRecorder.Execute(received, script);
            SdkCalls.Add(calls);

            var response = RoundTrip(WorkerControlMessage.ExecutionResult(correlationId, new(
                WorkerExecutionResponseStatus.Completed, result,
                new(WorkerConnectionState.Disconnected, WorkerExecutionReadinessState.Unverified,
                    null, 0, 1, "test", DateTimeOffset.UnixEpoch),
                result.DiagnosticCode))).ExecutionResponse
                ?? throw new InvalidOperationException("The frame carried no execution response.");
            return Task.FromResult(WorkerExecutionOutcome.FromWorkerResponse(response, 1, correlationId));
        }

        private static WorkerControlMessage RoundTrip(WorkerControlMessage message)
        {
            using var stream = new MemoryStream();
            using var channel = new WorkerControlChannel(stream);
            channel.Send(message);
            stream.Position = 0;
            return channel.Receive();
        }
    }
}
