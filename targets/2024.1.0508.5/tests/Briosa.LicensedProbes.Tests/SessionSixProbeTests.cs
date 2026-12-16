using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

// Licensed session 6 (#573): probes 51 to 57 are opt-in, need no manual fixture, and make every
// object and file they use. The tests answer the plan's real sequences with a pretend
// SpatialAnalyzer, so each record here is made as a licensed run would make it; nothing in this
// file is an observation of SpatialAnalyzer. This file is identical on both targets.
public sealed class SessionSixProbeTests
{
    private static readonly FixedClock Clock = new();

    private static readonly int[] SessionSixProbes = [51, 52, 53, 54, 55, 56, 57];

    private static readonly string[] Axes = ["x", "y", "z"];

    private static readonly string[] Sequences = ["zxz", "zyz"];

    private static readonly string[] Rotations = ["first", "second"];

    private static readonly string[] HighlightKinds = ["objects", "relationships"];

    private static readonly string[] HighlightSteps =
        ["highlight-first", "highlight-second", "omit-clear", "rehighlight", "named-clear-one", "empty-clear", "named-clear-all"];

    private static readonly int[] FrameLayoutNumbers = [36, 37, 38, 39, 40, 41, 42, 43];

    // The order probe 55 exports in: the eight frame layouts, then every other layout.
    private static readonly int[] SweepOrder = [.. FrameLayoutNumbers, .. Enumerable.Range(1, 35), 44];

    private static readonly string[] HarnessFrameLines =
    [
        "A 10.0 20.0 30.0 0.0 0.0 0.0", "B 40.0 50.0 60.0 0.0 0.0 90.0", "C 70.0 80.0 90.0 0.0 0.0 0.0"
    ];

    private static readonly string[] HarnessPositionLines = ["10.0 20.0 30.0", "40.0 50.0 60.0", "70.0 80.0 90.0"];

    private static ProbePlan Select(ProbePhase phase, params int[] probes) =>
        ProbePlan.Create(phase, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, probes);

    private static ProbeStep Step(ProbePlan plan, string id) => plan.CatalogSteps.Single(step => step.Id == id);

    private static WorkerMpInputArgument Input(ProbeStep step, string label) =>
        step.Command.InputArguments.Single(argument => argument.Name == label);

    // Each argument as text, value included, so arguments built by two calls compare by content.
    private static List<string> Described(IEnumerable<WorkerMpInputArgument> arguments) =>
        [.. arguments.Select(static argument =>
            $"{argument.Name}|{argument.Kind}|{argument.SdkBinding}|{JsonSerializer.Serialize(argument.Value, argument.Value.GetType())}")];

    private static List<string> ListNames(WorkerMpInputArgument argument) => argument.Value switch
    {
        WorkerCollectionObjectNameListValue objects => [.. objects.Values.Select(static value => value.ObjectName)],
        WorkerCollectionItemNameListValue items => [.. items.Values.Select(static value => value.ItemName)],
        _ => throw new InvalidOperationException("Unexpected list kind.")
    };

    private static bool IsSessionSix(ProbeStep step) =>
        int.TryParse(step.Probe, NumberStyles.None, CultureInfo.InvariantCulture, out var probe) && probe is >= 51 and <= 57;

    private static IEnumerable<string> FileAreas(ProbePlan plan) =>
        plan.CatalogSteps.Select(static step => step.DataFile?.Area.DirectoryPath).OfType<string>().Distinct(StringComparer.Ordinal);

    // The frame-set directory is created only when a step is about to be sent; remove any a test made.
    private static void RemoveFileAreas(ProbePlan plan)
    {
        foreach (var directory in FileAreas(plan))
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static async Task<(ProbeSessionRecord Record, FakeTransport Transport, FakeOperator Operator)> Run(
        ProbePlan plan, World world, Func<ProbeStep, OperatorCheckpoint, string?>? answer = null)
    {
        var transport = new FakeTransport(plan.Phase, world.Respond);
        var console = new FakeOperator(answer ?? world.Answer);
        try
        {
            var record = await ProbeSession.RunAsync(plan, transport, Clock, new SessionIdentity(), console, CancellationToken.None);
            return (record, transport, console);
        }
        finally
        {
            RemoveFileAreas(plan);
        }
    }

    private static ProbeStepRecord Of(ProbeSessionRecord record, string id) => record.Steps.Single(step => step.Step.Id == id);

    private static string? Observed(ProbeSessionRecord record, string id, string key) =>
        Of(record, id).Outcome is { } outcome && outcome.Observations.TryGetValue(key, out var value) ? value : null;

    private static List<bool> Matched(ProbeSessionRecord record, string id) => [.. Of(record, id).Hypotheses.Select(static hypothesis => hypothesis.Matched)];

    private static void AssertNeverSent(ProbeSessionRecord record, FakeTransport transport, params string[] ids)
    {
        foreach (var id in ids)
        {
            Assert.Equal(StepClassification.PrerequisiteNotMet, Of(record, id).Classification);
            Assert.Null(Of(record, id).Outcome);
            Assert.Empty(Of(record, id).Hypotheses);
            Assert.DoesNotContain(id, transport.Executed);
        }
    }

    // What the pretend SpatialAnalyzer does with the sequences a plan really sends. It reads each
    // step's own command for the choice the probe varies (the axis name, the list setter, the
    // layout), keeps its own objects, and answers reads through the step's real observer.
    private sealed class World
    {
        private readonly Dictionary<string, double[]> _frames = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (double X, double Y, double Z)> _points = new(StringComparer.Ordinal);
        private readonly HashSet<string> _highlighted = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _lastList = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<(string Name, double[] Position, double[] Angles)>> _frameSets = new(StringComparer.Ordinal);

        // Replies that replace the world's own answer for one step.
        public Dictionary<string, ProbeOutcome> Replies { get; } = new(StringComparer.Ordinal);

        // Probe 51, by whether the axis name is signed: "named-axis", "x-always", "mp-failed" or "rejected".
        public Func<bool, string> Copy { get; init; } = static _ => "named-axis";

        // Probe 51, by whether the axis name is signed: "radial", "parallel", "source", "mp-failed" or "rejected".
        public Func<bool, string> Radial { get; init; } = static _ => "radial";

        public bool ParallelLandsElsewhere { get; init; }

        // Probe 52: what the decomposition returns for its three angles.
        public string Euler { get; init; } = "distinct";
        public double InverseTranslation { get; init; }

        // Probe 53: "clears-all", "last-list", "no-change" or "mp-failed" for a clear with the list
        // setter skipped. "last-list" acts on the items the last call with a list named.
        public string OmittedList { get; init; } = "clears-all";

        public ProbeOutcomeKind EmptyList { get; init; } = ProbeOutcomeKind.ArgumentRejected;

        // Probes 54 and 55, by layout number: "writes" (a frame layout writes each frame's name,
        // position and three fixed angles, every other layout its position only), "writes-same"
        // (every layout writes what the first frame layout writes), "garbage" (one line a frame
        // that is not a frame), "no-file" or "mp-failed".
        public Func<int, string> Export { get; init; } = static _ => "writes";

        public Func<int, bool> ImportWorks { get; init; } = static _ => true;

        // How many of a file's frames an import keeps.
        public Func<int, int> FramesOfLines { get; init; } = static lines => lines;

        public List<(string FrameSet, int Layout, string[] Lines)> Imports { get; } = [];

        // Reads of an object this world never made: a plan that gates its reads sends none.
        public List<string> ReadsOfMissingObjects { get; } = [];

        public static World FrameLayoutsOnly() => new()
        {
            Export = static layout => layout is >= 36 and <= 43 ? "writes" : "mp-failed",
            ImportWorks = static layout => layout is >= 36 and <= 43
        };

        // Session 5 saw the signed frame copy fail; this world lets the unsigned names work.
        public static World OnlyUnsignedAxesWork() => new()
        {
            Copy = static signed => signed ? "mp-failed" : "named-axis",
            Radial = static signed => signed ? "mp-failed" : "radial"
        };

        public ProbeOutcome Respond(ProbeStep step)
        {
            if (Replies.TryGetValue(step.Id, out var reply))
            {
                return reply;
            }

            if (!IsSessionSix(step))
            {
                return TestSupport.Succeeding(step);
            }

            return step.Request switch
            {
                Api.ConstructFrameFromTransformInWorldRequest frame => MakeFrame(frame),
                Api.ConstructFrameCopyAndMakeLeftHandedRequest copy => CopyFrame(step, copy),
                Api.GetWorkingTransformOfObjectFixedXyzRequest read => ReadFrame(step, read),
                Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest parallel => ProjectParallel(parallel),
                Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest radial => ProjectRadial(step, radial),
                Api.GetPointCoordinateRequest point => ReadPoint(step, point),
                Api.DecomposeTransformIntoDoublesEulerZxzRequest zxz => DecomposeZxz(step, zxz),
                Api.DecomposeTransformIntoDoublesEulerZyzRequest zyz => DecomposeZyz(step, zyz),
                Api.HighlightObjectsRequest or Api.HighlightRelationshipsRequest => Highlight(step),
                Api.ImportAsciiPredefinedFrameSetFormatsRequest import => Import(import),
                Api.ExportAsciiFrameSetRequest export => ExportFrameSet(export),
                Api.GetNumberOfFramesInFrameSetRequest count => CountFrames(step, count),
                Api.GetTransformForIthFrameInFrameSetRequest read => ReadFrameOfSet(step, read),
                _ => TestSupport.Succeeding(step)
            };
        }

        // The operator of this world: after a list highlight step, which of that step's kind of
        // harness item show a highlight; otherwise nothing to report.
        public string? Answer(ProbeStep step, OperatorCheckpoint timing) =>
            timing == OperatorCheckpoint.After && step.Request is Api.HighlightObjectsRequest or Api.HighlightRelationshipsRequest
                ? "none " + Shown(step)
                : "none";

        public string Shown(ProbeStep step)
        {
            var objects = step.Request is Api.HighlightObjectsRequest;
            var first = _highlighted.Contains(Kind(step) + (objects ? FixtureNames.PlaneA : FixtureNames.Relationship));
            var second = _highlighted.Contains(Kind(step) + (objects ? FixtureNames.PlaneB : SessionSixNames.HighlightRelationship));
            return (first, second) switch
            {
                (true, true) => OperatorObservationText.HighlightsBoth,
                (true, false) => OperatorObservationText.HighlightsFirstOnly,
                (false, true) => OperatorObservationText.HighlightsSecondOnly,
                _ => OperatorObservationText.HighlightsNone
            };
        }

        private static string Kind(ProbeStep step) => step.Request is Api.HighlightObjectsRequest ? "object:" : "relationship:";

        private static ProbeOutcome Ok => TestSupport.Outcome(ProbeOutcomeKind.Succeeded);

        private static ProbeOutcome Refusal(string behaviour) =>
            TestSupport.Outcome(behaviour == "rejected" ? ProbeOutcomeKind.ArgumentRejected : ProbeOutcomeKind.MpFailed);

        // The axis a command really names, and whether the name carries a sign.
        private static (int Axis, bool Signed) AxisOf(ProbeStep step, string label)
        {
            var argument = step.Command.InputArguments.Single(input => input.Name == label);
            return argument.Value switch
            {
                WorkerChoiceValue<WorkerAxisIdentifierValue> signed when argument.Kind == WorkerMpValueKind.AxisIdentifier => signed.Value switch
                {
                    WorkerAxisIdentifierValue.PositiveX => (0, true),
                    WorkerAxisIdentifierValue.PositiveY => (1, true),
                    WorkerAxisIdentifierValue.PositiveZ => (2, true),
                    _ => throw new InvalidOperationException("The plan sends positive axes only.")
                },
                WorkerChoiceValue<WorkerWcfAxisIdentifierValue> unsigned when argument.Kind == WorkerMpValueKind.WcfAxisIdentifier =>
                    ((int)unsigned.Value, false),
                _ => throw new InvalidOperationException("The argument is not an axis name.")
            };
        }

        private ProbeOutcome MakeFrame(Api.ConstructFrameFromTransformInWorldRequest frame)
        {
            _frames[frame.NewFrameName.ObjectName] = [.. frame.TransformInWorldCoordinates.Values];
            return Ok;
        }

        private ProbeOutcome CopyFrame(ProbeStep step, Api.ConstructFrameCopyAndMakeLeftHandedRequest copy)
        {
            var (axis, signed) = AxisOf(step, ProbeCatalog.FrameCopyAxisLabel);
            var behaviour = Copy(signed);
            if (behaviour is "mp-failed" or "rejected" || !_frames.TryGetValue(copy.ReferenceFrame.ObjectName, out var source))
            {
                return Refusal(behaviour);
            }

            var reversed = (double[])source.Clone();
            var column = behaviour == "x-always" ? 0 : axis;
            for (var row = 0; row < 3; row++)
            {
                reversed[(row * 4) + column] = -reversed[(row * 4) + column];
            }

            _frames[copy.FrameName.ObjectName] = reversed;
            return Ok;
        }

        private ProbeOutcome ReadFrame(ProbeStep step, Api.GetWorkingTransformOfObjectFixedXyzRequest read)
        {
            if (!_frames.TryGetValue(read.ObjectName.ObjectName, out var values))
            {
                ReadsOfMissingObjects.Add(step.Id);
                return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }

            var output = step.Command.OutputArguments[0];
            return Ok with
            {
                Observations = step.Operation.ObserveWorker(step.Request,
                    [new WorkerRetrievedOutput(output.Name, output.Kind, new WorkerTransformValue(values))])
            };
        }

        // The harness surface is the plane x + y + z = 300, and the projected point starts at
        // (50, 50, 20): a point moved along a direction meets the plane where the sum is 300.
        private static (double X, double Y, double Z) Meet(double x, double y, double z)
        {
            var t = (300 - 120) / (x + y + z);
            return (50 + (t * x), 50 + (t * y), 20 + (t * z));
        }

        private static (double X, double Y, double Z) AlongAxis(int axis) => Meet(axis == 0 ? 1 : 0, axis == 1 ? 1 : 0, axis == 2 ? 1 : 0);

        private static (double X, double Y, double Z) AwayFromAxis(int axis) => Meet(axis == 0 ? 0 : 50, axis == 1 ? 0 : 50, axis == 2 ? 0 : 20);

        private ProbeOutcome ProjectParallel(Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest parallel)
        {
            var axis = parallel.Axis switch { Api.WcfAxis.X => 0, Api.WcfAxis.Y => 1, _ => 2 };
            _points[parallel.GroupNameToContainNewPoints] = ParallelLandsElsewhere ? (1, 2, 3) : AlongAxis(axis);
            return Ok;
        }

        private ProbeOutcome ProjectRadial(ProbeStep step, Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest radial)
        {
            var (axis, signed) = AxisOf(step, ProbeCatalog.RadialProjectionAxisLabel);
            var behaviour = Radial(signed);
            if (behaviour is "mp-failed" or "rejected")
            {
                return Refusal(behaviour);
            }

            _points[radial.GroupNameToContainNewPoints] = behaviour switch
            {
                "parallel" => AlongAxis(axis),
                "source" => (50, 50, 20),
                _ => AwayFromAxis(axis)
            };
            return Ok;
        }

        private ProbeOutcome ReadPoint(ProbeStep step, Api.GetPointCoordinateRequest point)
        {
            if (!_points.TryGetValue(point.PointName.GroupName, out var place))
            {
                ReadsOfMissingObjects.Add(step.Id);
                return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }

            var outputs = step.Command.OutputArguments;
            return Ok with
            {
                Observations = step.Operation.ObserveWorker(step.Request,
                [
                    new WorkerRetrievedOutput(outputs[0].Name, outputs[0].Kind, new WorkerVectorValue(place.X, place.Y, place.Z)),
                    new WorkerRetrievedOutput(outputs[1].Name, outputs[1].Kind, new WorkerDoubleValue(place.X)),
                    new WorkerRetrievedOutput(outputs[2].Name, outputs[2].Kind, new WorkerDoubleValue(place.Y)),
                    new WorkerRetrievedOutput(outputs[3].Name, outputs[3].Kind, new WorkerDoubleValue(place.Z))
                ])
            };
        }

        // The three angles this world returns for a transform, shaped by its Euler behaviour.
        private double[] Returned(char middle, double[] input)
        {
            var transposed = Euler.StartsWith("transposed", StringComparison.Ordinal);
            var angles = EulerAngles(middle, transposed ? TransposedValues(input) : input);
            return Euler switch
            {
                "distinct" => angles,
                "repeats-first" or "transposed-repeats-first" => [angles[0], angles[1], angles[0]],
                "repeats-first-radians" => [angles[0] * Math.PI / 180, angles[1] * Math.PI / 180, angles[0] * Math.PI / 180],
                "wrong-first" => [angles[0] + 10, angles[1], angles[2]],
                "other-second" => [angles[0], angles[1], angles[2] + 20],
                "not-a-number" => [angles[0], double.NaN, angles[2]],
                _ => throw new InvalidOperationException("Unknown Euler behaviour.")
            };
        }

        private ProbeOutcome DecomposeZxz(ProbeStep step, Api.DecomposeTransformIntoDoublesEulerZxzRequest request)
        {
            var angles = Returned('X', [.. request.InputTransform.Values]);
            var operation = (ProbeOperation<Api.DecomposeTransformIntoDoublesEulerZxzRequest, Api.DecomposeTransformIntoDoublesEulerZxzResult>)step.Operation;
            return Ok with
            {
                Observations = operation.ObservePublic(request, new Api.DecomposeTransformIntoDoublesEulerZxzResult
                {
                    X = step.Id.EndsWith("-inverse", StringComparison.Ordinal) ? InverseTranslation : 0,
                    Y = 0, Z = 0, FirstRz = angles[0], Rx = angles[1], SecondRz = angles[2]
                })
            };
        }

        private ProbeOutcome DecomposeZyz(ProbeStep step, Api.DecomposeTransformIntoDoublesEulerZyzRequest request)
        {
            var angles = Returned('Y', [.. request.InputTransform.Values]);
            var operation = (ProbeOperation<Api.DecomposeTransformIntoDoublesEulerZyzRequest, Api.DecomposeTransformIntoDoublesEulerZyzResult>)step.Operation;
            return Ok with
            {
                Observations = operation.ObservePublic(request, new Api.DecomposeTransformIntoDoublesEulerZyzResult
                {
                    X = step.Id.EndsWith("-inverse", StringComparison.Ordinal) ? InverseTranslation : 0,
                    Y = 0, Z = 0, FirstRz = angles[0], Ry = angles[1], SecondRz = angles[2]
                })
            };
        }

        // The command decides: the flag, and the list setter present with names, present and
        // empty, or not called at all.
        private ProbeOutcome Highlight(ProbeStep step)
        {
            var command = step.Command;
            var kind = Kind(step);
            var flag = command.InputArguments.Single(static argument => argument.Kind == WorkerMpValueKind.Logical)
                .RequireValue<WorkerBooleanValue>().Value;
            var list = command.InputArguments.SingleOrDefault(static argument => argument.Kind != WorkerMpValueKind.Logical);
            if (list is null)
            {
                if (OmittedList == "mp-failed")
                {
                    return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
                }

                if (OmittedList == "clears-all" && !flag)
                {
                    _highlighted.RemoveWhere(name => name.StartsWith(kind, StringComparison.Ordinal));
                }
                else if (OmittedList == "last-list" && !flag && _lastList.TryGetValue(kind, out var last))
                {
                    _highlighted.ExceptWith(last);
                }

                return Ok;
            }

            var names = ListNames(list).Select(name => kind + name).ToList();
            _lastList[kind] = names;
            if (names.Count == 0)
            {
                if (EmptyList != ProbeOutcomeKind.Succeeded)
                {
                    return TestSupport.Outcome(EmptyList);
                }

                if (!flag)
                {
                    _highlighted.RemoveWhere(name => name.StartsWith(kind, StringComparison.Ordinal));
                }

                return Ok;
            }

            if (flag)
            {
                _highlighted.UnionWith(names);
            }
            else
            {
                _highlighted.ExceptWith(names);
            }

            return Ok;
        }

        private static bool IsFrameLayout(int layout) => layout is >= 36 and <= 43;

        // What tells one layout's file from another's: the first frame layout and the first other
        // layout write the plain forms the harness knows; every other layout marks its lines.
        private static string Mark(int layout) => layout is 36 or 1 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"L{layout}");

        private static string Number(double value) => value.ToString("F6", CultureInfo.InvariantCulture);

        private static bool TryNumbers(IEnumerable<string> tokens, out double[] numbers)
        {
            var parsed = new List<double>();
            foreach (var token in tokens)
            {
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    numbers = [];
                    return false;
                }

                parsed.Add(number);
            }

            numbers = [.. parsed];
            return true;
        }

        // An import reads a file line by line: its layout's mark when it has one, then a frame
        // (name, position, three fixed angles) or a position alone. Any other line fails the import.
        private ProbeOutcome Import(Api.ImportAsciiPredefinedFrameSetFormatsRequest import)
        {
            var layout = (int)import.FileFormat;
            var path = import.AsciiFilePath.Path;
            if (!File.Exists(path) || !ImportWorks(layout))
            {
                return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }

            var lines = File.ReadAllLines(path).Where(static line => line.Trim().Length > 0).ToArray();
            var mark = Mark(layout);
            var frames = new List<(string, double[], double[])>();
            foreach (var line in lines)
            {
                var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                if (mark.Length > 0 && tokens[0] != mark)
                {
                    return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
                }

                var fields = mark.Length > 0 ? tokens.Skip(1).ToList() : tokens;
                if (fields.Count >= 7 && TryNumbers(fields.Skip(1).Take(6), out var frame))
                {
                    frames.Add((fields[0], [frame[0], frame[1], frame[2]], [frame[3], frame[4], frame[5]]));
                }
                else if (fields.Count == 3 && TryNumbers(fields, out var position))
                {
                    frames.Add(("Frame", position, [0, 0, 0]));
                }
                else
                {
                    return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
                }
            }

            Imports.Add((import.FrameSetContainerName.ObjectName, layout, lines));
            _frameSets[import.FrameSetContainerName.ObjectName] = [.. frames.Take(FramesOfLines(frames.Count))];
            return Ok;
        }

        private ProbeOutcome ExportFrameSet(Api.ExportAsciiFrameSetRequest export)
        {
            var layout = (int)export.FileFormat;
            if (!_frameSets.TryGetValue(export.FrameSetContainer.ObjectName, out var frames))
            {
                return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }

            static string Frame((string Name, double[] Position, double[] Angles) frame) =>
                $"{frame.Name} {string.Join(' ', frame.Position.Concat(frame.Angles).Select(Number))}";
            var mark = Mark(layout).Length == 0 ? string.Empty : Mark(layout) + " ";
            switch (Export(layout))
            {
                case "writes":
                    File.WriteAllLines(export.AsciiFilePath.Path, frames.Select(frame =>
                        mark + (IsFrameLayout(layout) ? Frame(frame) : string.Join(' ', frame.Position.Select(Number)))));
                    return Ok;
                case "writes-same":
                    File.WriteAllLines(export.AsciiFilePath.Path, frames.Select(Frame));
                    return Ok;
                case "garbage":
                    File.WriteAllLines(export.AsciiFilePath.Path, Enumerable.Range(1, frames.Count).Select(frame =>
                        string.Create(CultureInfo.InvariantCulture, $"layout {layout} frame {frame}")));
                    return Ok;
                case "no-file":
                    return Ok;
                default:
                    return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }
        }

        private ProbeOutcome CountFrames(ProbeStep step, Api.GetNumberOfFramesInFrameSetRequest count)
        {
            if (!_frameSets.TryGetValue(count.FrameSetContainer.ObjectName, out var frames))
            {
                ReadsOfMissingObjects.Add(step.Id);
                return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }

            var operation = (ProbeOperation<Api.GetNumberOfFramesInFrameSetRequest, Api.GetNumberOfFramesInFrameSetResult>)step.Operation;
            return Ok with
            {
                Observations = operation.ObservePublic(count, new Api.GetNumberOfFramesInFrameSetResult { TotalCount = frames.Count })
            };
        }

        // The frame at an index counted from zero, as its transform row by row: the rotation
        // Rz Ry Rx of its fixed angles, and its position in the fourth column.
        private ProbeOutcome ReadFrameOfSet(ProbeStep step, Api.GetTransformForIthFrameInFrameSetRequest read)
        {
            if (!_frameSets.TryGetValue(read.FrameSet.ObjectName, out var frames) || read.FrameSetIndex < 0 || read.FrameSetIndex >= frames.Count)
            {
                ReadsOfMissingObjects.Add(step.Id);
                return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }

            var (_, position, angles) = frames[read.FrameSetIndex];
            var (sx, cx) = Math.SinCos(angles[0] * Math.PI / 180);
            var (sy, cy) = Math.SinCos(angles[1] * Math.PI / 180);
            var (sz, cz) = Math.SinCos(angles[2] * Math.PI / 180);
            var transform = new Api.Transform();
            transform.Values.AddRange(
            [
                cz * cy, (cz * sy * sx) - (sz * cx), (cz * sy * cx) + (sz * sx), position[0],
                sz * cy, (sz * sy * sx) + (cz * cx), (sz * sy * cx) - (cz * sx), position[1],
                -sy, cy * sx, cy * cx, position[2],
                0, 0, 0, 1
            ]);
            var operation = (ProbeOperation<Api.GetTransformForIthFrameInFrameSetRequest, Api.GetTransformForIthFrameInFrameSetResult>)step.Operation;
            return Ok with
            {
                Observations = operation.ObservePublic(read, new Api.GetTransformForIthFrameInFrameSetResult { TransformInWorking = transform })
            };
        }
    }

    // The rotation Rz(first) R(middle) Rz(second) written out entry by entry, as 16 values row
    // by row with zero translation. R turns about X for 'X' and about Y otherwise.
    private static double[] EulerValues(char middle, double[] degrees)
    {
        var (sa, ca) = Math.SinCos(degrees[0] * Math.PI / 180);
        var (sb, cb) = Math.SinCos(degrees[1] * Math.PI / 180);
        var (sc, cc) = Math.SinCos(degrees[2] * Math.PI / 180);
        return middle == 'X'
            ?
            [
                (ca * cc) - (sa * cb * sc), -(ca * sc) - (sa * cb * cc), sa * sb, 0,
                (sa * cc) + (ca * cb * sc), -(sa * sc) + (ca * cb * cc), -(ca * sb), 0,
                sb * sc, sb * cc, cb, 0,
                0, 0, 0, 1
            ]
            :
            [
                (ca * cb * cc) - (sa * sc), -(ca * cb * sc) - (sa * cc), ca * sb, 0,
                (sa * cb * cc) + (ca * sc), -(sa * cb * sc) + (ca * cc), sa * sb, 0,
                -(sb * cc), sb * sc, cb, 0,
                0, 0, 0, 1
            ];
    }

    private static double[] TransposedValues(double[] values) =>
        [.. Enumerable.Range(0, 16).Select(index => values[(index % 4 * 4) + (index / 4)])];

    // The three angles of a rotation given as 16 values row by row, with the middle angle
    // between 0 and 180 degrees: read straight from the entries of the matrix above.
    private static double[] EulerAngles(char middle, double[] values)
    {
        double Entry(int row, int column) => values[(row * 4) + column];
        var b = Math.Acos(Math.Clamp(Entry(2, 2), -1, 1));
        var (a, c) = middle == 'X'
            ? (Math.Atan2(Entry(0, 2), -Entry(1, 2)), Math.Atan2(Entry(2, 0), Entry(2, 1)))
            : (Math.Atan2(Entry(1, 2), Entry(0, 2)), Math.Atan2(Entry(2, 1), -Entry(2, 0)));
        return [a * 180 / Math.PI, b * 180 / Math.PI, c * 180 / Math.PI];
    }

    // Catalog and selection

    [Fact]
    public void SessionSixProbesAreOptInAndOutsideEveryDefaultPlan()
    {
        var numbers = SessionSixProbes.Select(static probe => probe.ToString(CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(numbers, ProbeCatalog.OptInProbeNumbers.Intersect(numbers));
        Assert.Equal(numbers, ProbeCatalog.ProbeNumbers.Intersect(numbers));
        Assert.DoesNotContain("62", ProbeCatalog.ProbeNumbers);
        foreach (var phase in new[] { ProbePhase.PublicApi, ProbePhase.Worker })
        {
            var plan = ProbePlan.Create(phase, TestSupport.SentinelManifest());
            Assert.Empty(plan.ProbesCovered().Intersect(numbers));
            Assert.DoesNotContain(plan.CatalogSteps, static step => step.DataFile is not null || step.RequiredOperatorDetail is not null ||
                step.OnlyAfterSuccessOf.Count > 0 || step.Variant.SentAxisNameFamily is not null);
            Assert.DoesNotContain(plan.CatalogSteps, static step => step.Id.EndsWith("51", StringComparison.Ordinal));
        }

        foreach (var number in numbers)
        {
            var exception = Assert.Throws<ProbeUsageException>(() =>
                ProbeOptions.Parse(["--phase", "public-api", "--dry-run", "--exclude-probe", number]));
            Assert.Contains("names an opt-in probe", exception.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(51)]
    [InlineData(53)]
    public void AWorkerProbeHasNoPublicSteps(int probe)
    {
        Assert.Equal([$"{probe}"], Select(ProbePhase.Worker, probe).ProbesCovered());
        var exception = Assert.Throws<ProbeUsageException>(() => Select(ProbePhase.PublicApi, probe));
        Assert.Contains("no steps in the public-api phase", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(52)]
    [InlineData(54)]
    [InlineData(55)]
    public void APublicProbeHasNoWorkerSteps(int probe)
    {
        var plan = Select(ProbePhase.PublicApi, probe);
        Assert.Equal([$"{probe}"], plan.ProbesCovered());
        Assert.Contains("--Briosa:Security:Operations:Profile=device", plan.ServerAdmissionArguments);
        var exception = Assert.Throws<ProbeUsageException>(() => Select(ProbePhase.Worker, probe));
        Assert.Contains("no steps in the worker phase", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SessionSixNeedsNoManualFixtureAndVariesOnlyItsReviewedSetters()
    {
        var worker = Select(ProbePhase.Worker, 51, 53);
        var publicPlan = Select(ProbePhase.PublicApi, 52, 54, 55);
        try
        {
            foreach (var plan in new[] { worker, publicPlan })
            {
                Assert.Empty(plan.MissingFixtures);
                Assert.Equal(plan.CatalogSteps.Count, plan.Steps.Count);
                Assert.All(plan.Steps.Where(IsSessionSix), static step =>
                {
                    Assert.Null(step.RequiredFixture);
                    Assert.Null(step.DestructiveTarget);
                    Assert.Null(step.ExpectedStall);
                    Assert.Null(step.ServerInteractionMode);
                    Assert.Null(step.JsonFile);
                    Assert.False(step.RequiresOperator);
                    Assert.False(step.Operation.IsDestructive);
                    Assert.False(step.Checkpoints.HasFlag(OperatorCheckpoint.Before));
                });
            }

            // Every public step is the shipped sequence; the worker steps vary one setter in eight
            // steps: for each axis the copy and the projection that send the family of axis name
            // the target does not ship, and the two clears that call the list setter with no items.
            Assert.All(publicPlan.Steps, static step => Assert.Equal(VariantKind.Shipped, step.Variant.Kind));
            var copyVaried = Word(Other(ShippedFamily(worker, "copy")));
            var radialVaried = Word(Other(ShippedFamily(worker, "radial")));
            var varied = worker.Steps.Where(static step => step.Variant.Kind != VariantKind.Shipped).ToList();
            Assert.Equal(
            [
                .. Axes.Select(axis => $"p51-copy-{copyVaried}-{axis}"), .. Axes.Select(axis => $"p51-radial-{radialVaried}-{axis}"),
                "p53-objects-empty-clear", "p53-relationships-empty-clear"
            ], varied.Select(static step => step.Id));
            Assert.All(varied, static step =>
            {
                Assert.Equal(ProbeOutcomes.AnyDeterminateSdkOutcome, step.Acceptable);
                Assert.Empty(step.Variant.AlsoOmitted);
                Assert.Null(step.Requirement);
            });

            // The setup steps of probe 51's surface are planned only with probe 51.
            Assert.Contains(worker.Steps, static step => step.Id == "s-surface-S51");
            Assert.DoesNotContain(Select(ProbePhase.Worker, 53).Steps, static step => step.Id is "s-plane-PS51" or "s-surface-S51");
        }
        finally
        {
            RemoveFileAreas(publicPlan);
        }
    }

    // Probe 51: the axis name. A target ships one family of axis name for each of the two
    // operations, and the plan is built from what the shipped builders send. The tests below
    // that name an orientation build the plan with synthetic worker commands for every pairing
    // of shipped families, so they hold whichever pairing the target itself has.

    private static readonly string[] FiftyOneFixtureSteps = ["p51-frame", "c51-frame", "p51-active-collection", "p51-parallel-y", "c51-parallel-y"];

    private static readonly WorkerAxisIdentifierValue[] PositiveAxes =
        [WorkerAxisIdentifierValue.PositiveX, WorkerAxisIdentifierValue.PositiveY, WorkerAxisIdentifierValue.PositiveZ];

    private static readonly WorkerWcfAxisIdentifierValue[] UnsignedAxes =
        [WorkerWcfAxisIdentifierValue.X, WorkerWcfAxisIdentifierValue.Y, WorkerWcfAxisIdentifierValue.Z];

    private static readonly string[] AxisOperations = ["copy", "radial"];

    // Every pairing of the family a target can ship for the frame copy and for the radial
    // projection; true is the signed family.
    public static TheoryData<bool, bool> Orientations => new()
    {
        { true, true }, { true, false }, { false, true }, { false, false }
    };

    private static AxisNameFamily Family(bool signed) => signed ? AxisNameFamily.Signed : AxisNameFamily.Unsigned;

    private static AxisNameFamily Other(AxisNameFamily family) =>
        family == AxisNameFamily.Signed ? AxisNameFamily.Unsigned : AxisNameFamily.Signed;

    private static string Word(AxisNameFamily family) => family == AxisNameFamily.Signed ? "signed" : "unsigned";

    private static string AxisLabel(string operation) =>
        operation == "copy" ? ProbeCatalog.FrameCopyAxisLabel : ProbeCatalog.RadialProjectionAxisLabel;

    private static string AxisOperationId(string operation) =>
        operation == "copy" ? ProbePlan.FrameCopyOperation : ProbePlan.RadialProjectionOperation;

    // The family and the axis of the name a command's argument carries, read from its value alone.
    private static (AxisNameFamily Family, int Axis) AxisNameIn(WorkerMpCommand command, string label)
    {
        var argument = command.InputArguments.Single(input => input.Name == label);
        return (argument.Kind, argument.Value) switch
        {
            (WorkerMpValueKind.AxisIdentifier, WorkerChoiceValue<WorkerAxisIdentifierValue> signed) =>
                (AxisNameFamily.Signed, Array.IndexOf(PositiveAxes, signed.Value)),
            (WorkerMpValueKind.WcfAxisIdentifier, WorkerChoiceValue<WorkerWcfAxisIdentifierValue> unsigned) =>
                (AxisNameFamily.Unsigned, Array.IndexOf(UnsignedAxes, unsigned.Value)),
            _ => throw new InvalidOperationException("The argument is not an axis name.")
        };
    }

    private static WorkerMpInputArgument AxisName(string label, AxisNameFamily family, int axis) => family == AxisNameFamily.Signed
        ? new(label, WorkerMpValueKind.AxisIdentifier, new WorkerChoiceValue<WorkerAxisIdentifierValue>(PositiveAxes[axis]), CommandVariant.AxisNameBinding)
        : new(label, WorkerMpValueKind.WcfAxisIdentifier, new WorkerChoiceValue<WorkerWcfAxisIdentifierValue>(UnsignedAxes[axis]), CommandVariant.AxisNameBinding);

    // The family of axis name the shipped sequence of a plan's operation ("copy" or "radial")
    // sends: read from the command the step's operation builds, whatever the plan calls the step.
    private static AxisNameFamily ShippedFamily(ProbePlan plan, string operation) =>
        AxisNameIn(Step(plan, $"p51-{operation}-signed-x").ShippedCommand, AxisLabel(operation)).Family;

    // A worker operation that builds another operation's command and then changes it. The
    // public call is never made: the worker phase sends the built command.
    private static ProbeOperation<TRequest, TResult> Rebuilding<TRequest, TResult>(ProbeOperation operation, Func<WorkerMpCommand, WorkerMpCommand> rebuild)
        where TRequest : class, Google.Protobuf.IMessage<TRequest>
        where TResult : class, Google.Protobuf.IMessage<TResult>, new() =>
        new ProbeOperation<TRequest, TResult>(operation.FullyQualifiedMethod, operation.IsDestructive,
            request => rebuild(operation.Build(request)),
            static (_, _, _) => throw new InvalidOperationException("Never called."),
            static _ => null);

    private static WorkerMpCommand WithArgument(WorkerMpCommand command, string label, Func<WorkerMpInputArgument, WorkerMpInputArgument> replace) =>
        new(command.OperationId, command.StepName,
            [.. command.InputArguments.Select(argument => argument.Name == label ? replace(argument) : argument)], command.OutputArguments);

    // The synthetic shipped sequence of a target that ships the given family: the target's own
    // sequence with the one axis argument named in that family, for the same axis.
    private static WorkerMpCommand Shipping(WorkerMpCommand command, string label, AxisNameFamily family) =>
        WithArgument(command, label, _ => AxisName(label, family, AxisNameIn(command, label).Axis));

    private static ProbeOperation<Api.ConstructFrameCopyAndMakeLeftHandedRequest, Api.ConstructFrameCopyAndMakeLeftHandedResult> FrameCopy(
        Func<WorkerMpCommand, WorkerMpCommand> rebuild) =>
        Rebuilding<Api.ConstructFrameCopyAndMakeLeftHandedRequest, Api.ConstructFrameCopyAndMakeLeftHandedResult>(
            ProbeOperations.ConstructFrameCopyAndMakeLeftHanded, rebuild);

    private static ProbeOperation<Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest, Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisResult> RadialProjection(
        Func<WorkerMpCommand, WorkerMpCommand> rebuild) =>
        Rebuilding<Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest, Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisResult>(
            ProbeOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis, rebuild);

    // Probe 51's plan for a target that ships the given family for the frame copy and for the
    // radial projection: the real plan's other steps around probe 51 built from the two
    // synthetic operations.
    private static ProbePlan FiftyOnePlan(AxisNameFamily copy, AxisNameFamily radial)
    {
        static bool Owned(ProbeStep step) => step.Probe == "51" || step.PreparesProbes.Contains("51");
        var real = Select(ProbePhase.Worker, 51).Steps.ToList();
        var built = ProbeCatalog.AxisNameProbeSteps(
            FrameCopy(command => Shipping(command, ProbeCatalog.FrameCopyAxisLabel, copy)),
            RadialProjection(command => Shipping(command, ProbeCatalog.RadialProjectionAxisLabel, radial)));
        var first = real.FindIndex(Owned);
        var last = real.FindLastIndex(Owned);
        Assert.All(real.Skip(first).Take(last - first + 1), static step => Assert.True(Owned(step)));
        return ProbePlan.FromSteps(ProbePhase.Worker, [.. real.Take(first), .. built, .. real.Skip(last + 1)]);
    }

    // For every operation and axis, the step that sends the shipped family is the shipped
    // sequence and runs first, and the other step is that sequence with the same axis named in
    // the other family. A step's identifier names the family the step really sends.
    [Theory]
    [MemberData(nameof(Orientations))]
    public void EachAxisNamePairIsTheShippedSequenceAndThatSequenceWithTheOtherFamilyOfName(bool copyShipsSigned, bool radialShipsSigned)
    {
        var plan = FiftyOnePlan(Family(copyShipsSigned), Family(radialShipsSigned));
        var order = plan.Steps.Select(static step => step.Id).ToList();

        // The same steps in every orientation; only which of a pair is first, and which is varied, differs.
        Assert.Equal(Select(ProbePhase.Worker, 51).Steps.Select(static step => step.Id).Order(StringComparer.Ordinal), order.Order(StringComparer.Ordinal));
        Assert.Equal(6, plan.Steps.Count(static step => step.Variant.Kind != VariantKind.Shipped));

        foreach (var operation in AxisOperations)
        {
            var label = AxisLabel(operation);
            var shippedFamily = Family(operation == "copy" ? copyShipsSigned : radialShipsSigned);
            var variedFamily = Other(shippedFamily);
            Assert.Equal(shippedFamily, ShippedFamily(plan, operation));
            for (var index = 0; index < Axes.Length; index++)
            {
                var upper = Axes[index].ToUpperInvariant();
                var shipped = Step(plan, $"p51-{operation}-{Word(shippedFamily)}-{Axes[index]}");
                var varied = Step(plan, $"p51-{operation}-{Word(variedFamily)}-{Axes[index]}");

                // The control is the shipped sequence, unchanged: the shipped family's name of
                // the step's axis through the axis name setter.
                Assert.Equal(VariantKind.Shipped, shipped.Variant.Kind);
                Assert.Equal(AxisOperationId(operation), shipped.Command.OperationId);
                Assert.Equal(Described(shipped.ShippedCommand.InputArguments), Described(shipped.Command.InputArguments));
                Assert.Equal(Described([AxisName(label, shippedFamily, index)]), Described([Input(shipped, label)]));
                Assert.EndsWith($", with the {Word(shippedFamily)} axis name (the shipped sequence)", shipped.Purpose, StringComparison.Ordinal);

                // The varied step sends the other family's name of the same axis, same label, same setter.
                Assert.Equal((variedFamily == AxisNameFamily.Unsigned ? VariantKind.UnsignedAxisName : VariantKind.SignedAxisName, label),
                    (varied.Variant.Kind, varied.Variant.ArgumentLabel));
                Assert.Equal(variedFamily, varied.Variant.SentAxisNameFamily);
                Assert.Equal(Described([AxisName(label, variedFamily, index)]), Described([Input(varied, label)]));
                Assert.Equal(Described([Input(shipped, label)]), Described(varied.ShippedCommand.InputArguments.Where(argument => argument.Name == label)));
                Assert.EndsWith($", with the {Word(variedFamily)} axis name (varied: the shipped sequence sends the {Word(shippedFamily)} name)",
                    varied.Purpose, StringComparison.Ordinal);

                // Nothing else differs from the shipped sequence, and the two steps send the same
                // setters in the same order to the same MP step.
                Assert.Equal(Described(varied.ShippedCommand.InputArguments.Where(argument => argument.Name != label)),
                    Described(varied.Command.InputArguments.Where(argument => argument.Name != label)));
                Assert.Equal(shipped.Command.InputArguments.Select(static argument => (argument.Name, argument.SdkBinding)),
                    varied.Command.InputArguments.Select(static argument => (argument.Name, argument.SdkBinding)));
                Assert.Equal((shipped.Command.OperationId, shipped.Command.StepName), (varied.Command.OperationId, varied.Command.StepName));
                Assert.Equal(shipped.Command.OutputArguments, varied.Command.OutputArguments);

                // The shipped step is the varied step's control and runs first, each followed by
                // its own read; both record any determinate outcome.
                Assert.Contains(shipped.Id, varied.Prerequisites);
                Assert.DoesNotContain(varied.Id, shipped.Prerequisites);
                Assert.Equal((ProbeOutcomes.AnyDeterminateSdkOutcome, ProbeOutcomes.AnyDeterminateSdkOutcome), (shipped.Acceptable, varied.Acceptable));
                Assert.Equal([shipped.Id, "c" + shipped.Id[1..], varied.Id, "c" + varied.Id[1..]], order.Skip(order.IndexOf(shipped.Id)).Take(4));

                // The identifier and the name of what a step makes follow the family the step
                // sends, not which of the two is the shipped one.
                foreach (var step in new[] { shipped, varied })
                {
                    var sent = AxisNameIn(step.Command, label);
                    Assert.Equal($"p51-{operation}-{Word(sent.Family)}-{Axes[sent.Axis]}", step.Id);
                    var signed = sent.Family == AxisNameFamily.Signed;
                    Assert.Equal(
                        operation == "copy"
                            ? signed ? SessionSixNames.SignedCopy(upper) : SessionSixNames.UnsignedCopy(upper)
                            : signed ? SessionSixNames.SignedRadialGroup(upper) : SessionSixNames.UnsignedRadialGroup(upper),
                        step.Request switch
                        {
                            Api.ConstructFrameCopyAndMakeLeftHandedRequest copy => copy.FrameName.ObjectName,
                            Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest radial => radial.GroupNameToContainNewPoints,
                            _ => null
                        });
                }
            }
        }
    }

    // The catalog's own plan is the plan for the families its two operations send, read from
    // their commands: the shipped frame copy, and the radial projection as it was shipped when
    // the plan was written. Nothing here assumes which families those are.
    [Fact]
    public void TheCatalogPlansProbeFiftyOneForTheFamiliesTheTargetShips()
    {
        static string Summary(ProbeStep step) => string.Join('|',
            step.Id, step.Kind, step.Purpose, ProbeRecorder.VariantName(step.Variant.Kind), step.Variant.ArgumentLabel, step.Acceptable,
            step.Command.OperationId, step.Command.StepName, string.Join(';', Described(step.Command.InputArguments)),
            string.Join(',', step.Prerequisites), string.Join(',', step.OnlyAfterSuccessOf));

        var plan = Select(ProbePhase.Worker, 51);
        var expected = FiftyOnePlan(ShippedFamily(plan, "copy"), ShippedFamily(plan, "radial"));
        Assert.Equal(expected.Steps.Select(Summary), plan.Steps.Select(Summary));

        // The fixture's positive control is the shipped parallel projection, never varied.
        Assert.Equal(VariantKind.Shipped, Step(plan, "p51-parallel-y").Variant.Kind);
    }

    // The plan is built only from a shipped sequence whose axis argument has one of the two
    // families and names the step's own axis. Anything else builds no plan at all, so no step
    // can carry a label the sequence does not bear out.
    [Theory]
    [InlineData("negative-axis")]
    [InlineData("another-setter")]
    [InlineData("another-axis")]
    [InlineData("no-such-label")]
    [InlineData("not-an-axis")]
    public void ProbeFiftyOneIsNotPlannedFromAShippedSequenceWithoutAPositiveNameOfTheStepsAxis(string shape)
    {
        foreach (var operation in AxisOperations)
        {
            var label = AxisLabel(operation);
            WorkerMpCommand Broken(WorkerMpCommand command) => WithArgument(command, label, argument => shape switch
            {
                "negative-axis" => new(label, WorkerMpValueKind.AxisIdentifier,
                    new WorkerChoiceValue<WorkerAxisIdentifierValue>(WorkerAxisIdentifierValue.NegativeY), argument.SdkBinding),
                "another-setter" => new(label, argument.Kind, argument.Value, "SetStringArg"),
                "another-axis" => AxisName(label, AxisNameFamily.Unsigned, (AxisNameIn(command, label).Axis + 1) % 3),
                "no-such-label" => new(label + " name", argument.Kind, argument.Value, argument.SdkBinding),
                _ => new(label, WorkerMpValueKind.Text, new WorkerTextValue("value"), argument.SdkBinding)
            });

            var exception = Assert.Throws<InvalidOperationException>(() => operation == "copy"
                ? ProbeCatalog.AxisNameProbeSteps(FrameCopy(Broken), ProbeOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxis)
                : ProbeCatalog.AxisNameProbeSteps(ProbeOperations.ConstructFrameCopyAndMakeLeftHanded, RadialProjection(Broken)));
            Assert.Contains($"needs a shipped sequence that sends '{label}' as a positive signed or an unsigned name of the step's axis",
                exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EveryCopyAndProjectionHasItsOwnNameAndItsReadIsHeldBackUntilItSucceeded()
    {
        var plan = Select(ProbePhase.Worker, 51);
        var copies = plan.Steps.Select(static step => step.Request).OfType<Api.ConstructFrameCopyAndMakeLeftHandedRequest>().ToList();
        var radials = plan.Steps.Select(static step => step.Request).OfType<Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest>().ToList();
        var parallel = Assert.IsType<Api.ConstructPointsAtProjectionOnSurfacesParallelToWcfAxisRequest>(Step(plan, "p51-parallel-y").Request);

        Assert.Equal(6, copies.Select(static copy => copy.FrameName.ObjectName).Distinct(StringComparer.Ordinal).Count());
        Assert.All(copies, static copy => Assert.Equal((FixtureNames.Collection, "F51"), (copy.ReferenceFrame.CollectionName, copy.ReferenceFrame.ObjectName)));
        Assert.Equal(7, radials.Select(static radial => radial.GroupNameToContainNewPoints).Append(parallel.GroupNameToContainNewPoints)
            .Distinct(StringComparer.Ordinal).Count());
        Assert.All(radials, radial =>
        {
            Assert.Equal(parallel.SurfaceList, radial.SurfaceList);
            Assert.Equal(parallel.PointNames, radial.PointNames);
        });
        Assert.Equal(("G1", "P5"), (Assert.Single(parallel.PointNames).GroupName, parallel.PointNames[0].TargetName));
        Assert.Equal(Api.WcfAxis.Y, parallel.Axis);

        foreach (var axis in Axes)
        {
            foreach (var sign in new[] { "signed", "unsigned" })
            {
                var copy = Step(plan, $"p51-copy-{sign}-{axis}");
                var copyRead = Step(plan, $"c51-copy-{sign}-{axis}");
                Assert.Equal(((Api.ConstructFrameCopyAndMakeLeftHandedRequest)copy.Request).FrameName,
                    ((Api.GetWorkingTransformOfObjectFixedXyzRequest)copyRead.Request).ObjectName);
                Assert.Equal([copy.Id], copyRead.OnlyAfterSuccessOf);
                Assert.Contains("c51-frame", copyRead.Prerequisites);
                Assert.Equal(["reversed_axis", "origin_unchanged"], copyRead.Hypotheses.Select(static hypothesis => hypothesis.ObservationKey));
                Assert.Equal(axis, copyRead.Hypotheses[0].ExpectedValue);

                var radial = Step(plan, $"p51-radial-{sign}-{axis}");
                var radialRead = Step(plan, $"c51-radial-{sign}-{axis}");
                var read = (Api.GetPointCoordinateRequest)radialRead.Request;
                Assert.Equal((FixtureNames.Collection, ((Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest)radial.Request).GroupNameToContainNewPoints, "P5"),
                    (read.PointName.CollectionName, read.PointName.GroupName, read.PointName.TargetName));
                Assert.Equal([radial.Id], radialRead.OnlyAfterSuccessOf);
                Assert.Contains("c51-parallel-y", radial.Prerequisites);
                Assert.Equal(("projection", "radial-" + axis),
                    (Assert.Single(radialRead.Hypotheses).ObservationKey, radialRead.Hypotheses[0].ExpectedValue));
            }
        }

        // The steps every comparison rests on accept success only and stop the run otherwise.
        Assert.All(FiftyOneFixtureSteps, id => Assert.Equal(ProbeOutcomes.Succeeded, Step(plan, id).Acceptable));
        Assert.All(FiftyOneFixtureSteps.Where(static id => id != "p51-parallel-y"), id => Assert.NotNull(Step(plan, id).Requirement));
        Assert.Equal(["51"], Step(plan, "s-plane-PS51").PreparesProbes);
        Assert.Equal(["51"], Step(plan, "s-surface-S51").PreparesProbes);
    }

    private static WorkerMpCommand AxisCommand(WorkerMpInputArgument axis) => new(
        ProbePlan.FrameCopyOperation,
        "Construct Frame, Copy and Make Left Handed",
        [
            new WorkerMpInputArgument("Reference Frame", WorkerMpValueKind.CollectionObjectName,
                new WorkerCollectionObjectNameValue("B277", "F51", WorkerObjectTypeValue.Any), "SetCollectionObjectNameArg"),
            axis
        ],
        []);

    private static WorkerMpInputArgument SignedAxis(WorkerAxisIdentifierValue value, string? binding = CommandVariant.AxisNameBinding) =>
        new(ProbeCatalog.FrameCopyAxisLabel, WorkerMpValueKind.AxisIdentifier, new WorkerChoiceValue<WorkerAxisIdentifierValue>(value), binding);

    [Fact]
    public void TheUnsignedAxisVariantChangesOnlyAShippedPositiveAxis()
    {
        var variant = CommandVariant.UnsignedAxis(ProbeCatalog.FrameCopyAxisLabel);
        var shipped = AxisCommand(SignedAxis(WorkerAxisIdentifierValue.PositiveZ));
        var varied = variant.Apply(shipped);

        Assert.Equal((shipped.OperationId, shipped.StepName), (varied.OperationId, varied.StepName));
        Assert.Same(shipped.InputArguments[0], varied.InputArguments[0]);
        Assert.Equal((ProbeCatalog.FrameCopyAxisLabel, WorkerMpValueKind.WcfAxisIdentifier, CommandVariant.AxisNameBinding),
            (varied.InputArguments[1].Name, varied.InputArguments[1].Kind, varied.InputArguments[1].SdkBinding));
        Assert.Equal(new WorkerChoiceValue<WorkerWcfAxisIdentifierValue>(WorkerWcfAxisIdentifierValue.Z), varied.InputArguments[1].Value);
        Assert.Equal("unsigned", variant.TreatmentOf(ProbeCatalog.FrameCopyAxisLabel));
        Assert.Equal("value", variant.TreatmentOf("Reference Frame"));
        Assert.Empty(variant.OmittedLabels);

        // A negative axis has no unsigned name for the same axis; an argument that is already
        // unsigned, one sent through another setter, one that is not an axis, or a label the
        // command does not have: each is refused before anything could be sent.
        foreach (var negative in new[] { WorkerAxisIdentifierValue.NegativeX, WorkerAxisIdentifierValue.NegativeY, WorkerAxisIdentifierValue.NegativeZ })
        {
            Assert.Throws<InvalidOperationException>(() => variant.Apply(AxisCommand(SignedAxis(negative))));
        }

        Assert.Throws<InvalidOperationException>(() => variant.Apply(varied));
        Assert.Throws<InvalidOperationException>(() => variant.Apply(AxisCommand(SignedAxis(WorkerAxisIdentifierValue.PositiveX, "SetStringArg"))));
        Assert.Throws<InvalidOperationException>(() => variant.Apply(AxisCommand(SignedAxis(WorkerAxisIdentifierValue.PositiveX, null))));
        Assert.Throws<InvalidOperationException>(() => CommandVariant.UnsignedAxis("Reference Frame").Apply(shipped));
        Assert.Throws<InvalidOperationException>(() => CommandVariant.UnsignedAxis("axis to reverse").Apply(shipped));
        Assert.Throws<InvalidOperationException>(() => CommandVariant.UnsignedAxis("Missing").Apply(shipped));
        Assert.Throws<ArgumentException>(() => CommandVariant.UnsignedAxis(" "));
    }

    private static WorkerMpInputArgument UnsignedAxis(WorkerWcfAxisIdentifierValue value, string? binding = CommandVariant.AxisNameBinding) =>
        new(ProbeCatalog.FrameCopyAxisLabel, WorkerMpValueKind.WcfAxisIdentifier, new WorkerChoiceValue<WorkerWcfAxisIdentifierValue>(value), binding);

    [Fact]
    public void TheSignedAxisVariantChangesOnlyAShippedUnsignedAxis()
    {
        var variant = CommandVariant.SignedAxis(ProbeCatalog.FrameCopyAxisLabel);
        var shipped = AxisCommand(UnsignedAxis(WorkerWcfAxisIdentifierValue.Y));
        var varied = variant.Apply(shipped);

        Assert.Equal((VariantKind.SignedAxisName, AxisNameFamily.Signed), (variant.Kind, variant.SentAxisNameFamily));
        Assert.Equal((shipped.OperationId, shipped.StepName), (varied.OperationId, varied.StepName));
        Assert.Same(shipped.InputArguments[0], varied.InputArguments[0]);
        Assert.Equal((ProbeCatalog.FrameCopyAxisLabel, WorkerMpValueKind.AxisIdentifier, CommandVariant.AxisNameBinding),
            (varied.InputArguments[1].Name, varied.InputArguments[1].Kind, varied.InputArguments[1].SdkBinding));
        Assert.Equal(new WorkerChoiceValue<WorkerAxisIdentifierValue>(WorkerAxisIdentifierValue.PositiveY), varied.InputArguments[1].Value);
        Assert.Equal("signed", variant.TreatmentOf(ProbeCatalog.FrameCopyAxisLabel));
        Assert.Equal("value", variant.TreatmentOf("Reference Frame"));
        Assert.Empty(variant.OmittedLabels);

        // The two variations undo each other, for every axis.
        var unsignedVariant = CommandVariant.UnsignedAxis(ProbeCatalog.FrameCopyAxisLabel);
        Assert.Equal(AxisNameFamily.Unsigned, unsignedVariant.SentAxisNameFamily);
        for (var index = 0; index < Axes.Length; index++)
        {
            var unsigned = AxisCommand(UnsignedAxis(UnsignedAxes[index]));
            var signed = AxisCommand(SignedAxis(PositiveAxes[index]));
            Assert.Equal(Described(signed.InputArguments), Described(variant.Apply(unsigned).InputArguments));
            Assert.Equal(Described(unsigned.InputArguments), Described(unsignedVariant.Apply(variant.Apply(unsigned)).InputArguments));
        }

        // An argument that is already signed, with either sign, one sent through another setter,
        // one that is not an axis, or a label the command does not have: each is refused before
        // anything could be sent.
        Assert.Throws<InvalidOperationException>(() => variant.Apply(varied));
        Assert.Throws<InvalidOperationException>(() => variant.Apply(AxisCommand(SignedAxis(WorkerAxisIdentifierValue.NegativeY))));
        Assert.Throws<InvalidOperationException>(() => variant.Apply(AxisCommand(UnsignedAxis(WorkerWcfAxisIdentifierValue.X, "SetStringArg"))));
        Assert.Throws<InvalidOperationException>(() => variant.Apply(AxisCommand(UnsignedAxis(WorkerWcfAxisIdentifierValue.X, null))));
        Assert.Throws<InvalidOperationException>(() => CommandVariant.SignedAxis("Reference Frame").Apply(shipped));
        Assert.Throws<InvalidOperationException>(() => CommandVariant.SignedAxis("axis to reverse").Apply(shipped));
        Assert.Throws<InvalidOperationException>(() => CommandVariant.SignedAxis("Missing").Apply(shipped));
        Assert.Throws<ArgumentException>(() => CommandVariant.SignedAxis(" "));
    }

    [Fact]
    public void TheFamilyOfAnAxisNameIsReadFromTheCommandThatSendsIt()
    {
        const string label = ProbeCatalog.FrameCopyAxisLabel;
        for (var index = 0; index < Axes.Length; index++)
        {
            Assert.Equal((AxisNameFamily.Signed, index), CommandVariant.AxisNameOf(AxisCommand(SignedAxis(PositiveAxes[index])), label));
            Assert.Equal((AxisNameFamily.Unsigned, index), CommandVariant.AxisNameOf(AxisCommand(UnsignedAxis(UnsignedAxes[index])), label));
        }

        // A negative axis has no unsigned name for the same direction; another setter, a value
        // that is not an axis choice, and a label the command has not exactly once have no family.
        var shipped = AxisCommand(SignedAxis(WorkerAxisIdentifierValue.PositiveX));
        Assert.Null(CommandVariant.AxisNameOf(AxisCommand(SignedAxis(WorkerAxisIdentifierValue.NegativeZ)), label));
        Assert.Null(CommandVariant.AxisNameOf(AxisCommand(SignedAxis(WorkerAxisIdentifierValue.PositiveX, "SetStringArg")), label));
        Assert.Null(CommandVariant.AxisNameOf(AxisCommand(UnsignedAxis(WorkerWcfAxisIdentifierValue.X, null)), label));
        Assert.Null(CommandVariant.AxisNameOf(shipped, "Reference Frame"));
        Assert.Null(CommandVariant.AxisNameOf(shipped, "axis to reverse"));
        Assert.Null(CommandVariant.AxisNameOf(shipped, "Missing"));
        Assert.Null(CommandVariant.AxisNameOf(
            new WorkerMpCommand(shipped.OperationId, shipped.StepName,
                [SignedAxis(WorkerAxisIdentifierValue.PositiveX), UnsignedAxis(WorkerWcfAxisIdentifierValue.X)], []), label));
        Assert.Throws<ArgumentException>(() => CommandVariant.AxisNameOf(shipped, " "));

        // The variation for a family, and the family each variation sends.
        Assert.Equal(VariantKind.SignedAxisName, CommandVariant.AxisName(label, AxisNameFamily.Signed).Kind);
        Assert.Equal(VariantKind.UnsignedAxisName, CommandVariant.AxisName(label, AxisNameFamily.Unsigned).Kind);
        Assert.Equal(label, CommandVariant.AxisName(label, AxisNameFamily.Signed).ArgumentLabel);
        Assert.Throws<ArgumentOutOfRangeException>(() => CommandVariant.AxisName(label, (AxisNameFamily)7));
        Assert.Null(CommandVariant.Shipped.SentAxisNameFamily);
        Assert.Null(CommandVariant.Omit(label).SentAxisNameFamily);
        Assert.Equal(("signed", "unsigned"), (ProbeCatalog.AxisNameFamilyWord(AxisNameFamily.Signed), ProbeCatalog.AxisNameFamilyWord(AxisNameFamily.Unsigned)));
        Assert.Equal(("signed-axis-name", "unsigned-axis-name"),
            (ProbeRecorder.VariantName(VariantKind.SignedAxisName), ProbeRecorder.VariantName(VariantKind.UnsignedAxisName)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThePlanAcceptsAnotherAxisNameOnlyOnTheReviewedOperationsAfterTheirShippedControl(bool shipsSigned)
    {
        var family = Family(shipsSigned);
        var plan = FiftyOnePlan(family, family);
        var shipped = Step(plan, $"p51-copy-{Word(family)}-x") with { Prerequisites = [] };
        var varied = Step(plan, $"p51-copy-{Word(Other(family))}-x") with { Prerequisites = [shipped.Id] };
        var radialShipped = Step(plan, $"p51-radial-{Word(family)}-x") with { Prerequisites = [] };
        var otherAxis = Step(plan, $"p51-copy-{Word(family)}-y") with { Prerequisites = [] };
        ProbePlan.Validate(ProbePhase.Worker, [shipped, varied]);

        static void Refused(string message, params ProbeStep[] steps) => Assert.Contains(message,
            Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, steps)).Message, StringComparison.Ordinal);

        // No control, a control of the other operation, the shipped sequence of another axis,
        // or a control that is itself varied.
        const string NoControl = "sends another axis name without the shipped sequence of the same operation and axis as an earlier control";
        Refused(NoControl, varied with { Prerequisites = [] });
        Refused(NoControl, radialShipped, varied with { Prerequisites = [radialShipped.Id] });
        Refused(NoControl, otherAxis, varied with { Prerequisites = [otherAxis.Id] });
        Refused(NoControl, shipped, varied, Step(plan, $"p51-copy-{Word(Other(family))}-y") with { Prerequisites = [varied.Id] });

        // The family the shipped sequence already sends is not a variation of it.
        Refused("axis choice sent through the axis name setter can be sent",
            shipped, varied with { Variant = CommandVariant.AxisName(ProbeCatalog.FrameCopyAxisLabel, family) });

        // The parallel projection is outside the two reviewed operations, whichever name it ships.
        var parallel = Step(plan, "p51-parallel-y") with { Prerequisites = [], Acceptable = ProbeOutcomes.AnyDeterminateSdkOutcome };
        var parallelShips = AxisNameIn(parallel.ShippedCommand, ProbeCatalog.RadialProjectionAxisLabel).Family;
        const string Outside = "sends another axis name outside the reviewed operations and labels";
        Refused(Outside, parallel with { Variant = CommandVariant.AxisName(ProbeCatalog.RadialProjectionAxisLabel, Other(parallelShips)) });

        // The same sequence under another operation's identifier is outside the reviewed two.
        var elsewhere = Rebuilding<Api.ConstructFrameCopyAndMakeLeftHandedRequest, Api.ConstructFrameCopyAndMakeLeftHandedResult>(shipped.Operation,
            static command => new WorkerMpCommand("construction_operations.another_operation", command.StepName, command.InputArguments, command.OutputArguments));
        Refused(Outside, shipped with { Operation = elsewhere }, varied with { Operation = elsewhere });

        // Never in the public phase, and never as a step that accepts success only.
        var publicPhase = Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.PublicApi,
            [shipped with { Phase = ProbePhase.PublicApi }, varied with { Phase = ProbePhase.PublicApi }]));
        Assert.Contains("only the worker phase may do that", publicPhase.Message, StringComparison.Ordinal);
        Refused("must record every determinate outcome", shipped, varied with { Acceptable = ProbeOutcomes.Succeeded });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheDryRunAndTheRecordNameTheFamilyAVariedStepSends(bool shipsSigned)
    {
        var shipped = Family(shipsSigned);
        var sent = Other(shipped);
        var plan = FiftyOnePlan(shipped, shipped);
        var step = Step(plan, $"p51-copy-{Word(sent)}-y");
        var control = Step(plan, $"p51-copy-{Word(shipped)}-y");
        var lines = ProbePlan.DescribeSequence(step);
        var dryRun = plan.RenderDryRun();
        var described = shipsSigned
            ? "unsigned axis name (shipped: the same axis with a plus sign)"
            : "signed axis name with a plus sign (shipped: the unsigned name of the same axis)";

        Assert.Single(lines, static line => line.Contains("axis name", StringComparison.Ordinal));
        Assert.Contains($"SetAxisNameArg \"Axis to reverse\" = value, {described}", lines);
        Assert.Contains("SetAxisNameArg \"Axis to reverse\" = value", ProbePlan.DescribeSequence(control));
        Assert.Contains(string.Join('\n', lines.Select(static line => "      " + line)), dryRun, StringComparison.Ordinal);
        Assert.Contains($"sent only after success of: {step.Id}; otherwise never sent and recorded as prerequisite-not-met", dryRun, StringComparison.Ordinal);
        Assert.Contains(step.Purpose, dryRun, StringComparison.Ordinal);
        Assert.Contains(control.Purpose, dryRun, StringComparison.Ordinal);
        Assert.Equal($"`Axis to reverse` {Word(sent)} axis name", ProbeRecorder.VariantText(step));
        Assert.Equal($"`Axis` {Word(sent)} axis name", ProbeRecorder.VariantText(Step(plan, $"p51-radial-{Word(sent)}-z")));
        Assert.Equal("shipped", ProbeRecorder.VariantText(control));

        using var document = JsonDocument.Parse(ProbeRecorder.ToJson(ProbeSession.DryRun(plan, Clock)));
        var steps = document.RootElement.GetProperty("steps").EnumerateArray().ToDictionary(static entry => entry.GetProperty("id").GetString()!);
        var json = steps[step.Id];
        Assert.Equal(($"{Word(sent)}-axis-name", "Axis to reverse"),
            (json.GetProperty("variant").GetProperty("kind").GetString(), json.GetProperty("variant").GetProperty("argument").GetString()));
        Assert.Equal(lines, json.GetProperty("sequence").EnumerateArray().Select(static line => line.GetString()!));
        Assert.Equal($"Copy the harness frame left-handed about the step's axis, with the {Word(sent)} axis name (varied: the shipped sequence sends the {Word(shipped)} name)",
            json.GetProperty("purpose").GetString());
        Assert.Equal(("shipped", $"Copy the harness frame left-handed about the step's axis, with the {Word(shipped)} axis name (the shipped sequence)"),
            (steps[control.Id].GetProperty("variant").GetProperty("kind").GetString(), steps[control.Id].GetProperty("purpose").GetString()));
    }

    [Fact]
    public void TheProjectionPlacesAreComputedForTheHarnessSurface()
    {
        // The surface: a plane through (100, 100, 100) with the unit normal (1, 1, 1) / sqrt(3),
        // 1000 on a side, converted to a surface. So it is x + y + z = 300.
        var plan = Select(ProbePhase.Worker, 51);
        var plane = Assert.IsType<Api.ConstructPlaneRequest>(Step(plan, "s-plane-PS51").Request);
        var surface = Assert.IsType<Api.ConstructSurfaceFromPlaneRequest>(Step(plan, "s-surface-S51").Request);
        Assert.Equal((100.0, 100.0, 100.0, 1000.0), (plane.PlaneCenter.X, plane.PlaneCenter.Y, plane.PlaneCenter.Z, plane.PlaneEdgeDimension));
        Assert.All(new[] { plane.PlaneNormal.X, plane.PlaneNormal.Y, plane.PlaneNormal.Z }, static component => Assert.Equal(1 / Math.Sqrt(3), component, 12));
        Assert.Equal(plane.PlaneName, surface.PlaneName);
        Assert.Equal((FixtureNames.Collection, Api.ObjectType.Surface), (surface.ResultingSurfaceName.CollectionName, surface.ResultingSurfaceName.ObjectType));
        Assert.Equal(surface.ResultingSurfaceName,
            Assert.Single(((Api.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisRequest)Step(plan, "p51-radial-signed-x").Request).SurfaceList));
        Assert.Contains(("P5", 50.0, 50.0, 20.0), ProbeCatalog.GroupOnePoints);

        // Where (50, 50, 20) lands, worked out by hand: along an axis the other two coordinates
        // stay; away from an axis the point keeps its coordinate along that axis.
        (string Name, double X, double Y, double Z)[] expected =
        [
            ("source", 50, 50, 20),
            ("parallel-x", 230, 50, 20), ("radial-x", 50, 50 + (900.0 / 7), 20 + (360.0 / 7)),
            ("parallel-y", 50, 230, 20), ("radial-y", 50 + (900.0 / 7), 50, 20 + (360.0 / 7)),
            ("parallel-z", 50, 50, 200), ("radial-z", 140, 140, 20)
        ];
        var places = ProbeCatalog.ObliqueProjectionPlaces;
        Assert.Equal(expected.Select(static place => place.Name), places.Select(static place => place.Name));
        foreach (var (name, x, y, z) in expected)
        {
            var place = places.Single(candidate => candidate.Name == name);
            Assert.Equal((x, y, z), (Math.Round(place.X, 9), Math.Round(place.Y, 9), Math.Round(place.Z, 9)), EqualWithinNanometres);
            Assert.Equal(name, SessionSixGeometry.PlaceOf(x, y, z, places));
            Assert.Equal(name, SessionSixGeometry.PlaceOf(x + 5e-4, y - 5e-4, z, places));
            Assert.Equal("other", SessionSixGeometry.PlaceOf(x + 5e-3, y, z, places));
            if (name != "source")
            {
                Assert.Equal(300, place.X + place.Y + place.Z, 9);
            }
        }

        // No two places are near each other, so a point is at one place or at none.
        Assert.All(places, first => Assert.All(places.Where(second => second.Name != first.Name), second =>
            Assert.True(Math.Abs(first.X - second.X) + Math.Abs(first.Y - second.Y) + Math.Abs(first.Z - second.Z) > 10)));
        Assert.Equal("unreadable", SessionSixGeometry.PlaceOf(double.NaN, 50, 20, places));
        Assert.Equal("ambiguous", SessionSixGeometry.PlaceOf(1, 2, 3, [("first", 1, 2, 3), ("second", 1, 2, 3)]));
        Assert.Equal("radial-z", Assert.Single(new ProjectionClassifier(places).Observe(140, 140, 20)).Value);

        // A direction that never meets the plane gives no place.
        Assert.DoesNotContain(SessionSixGeometry.ProjectionPlaces((50, 50, 20), (0, 0, 1), 300), static place => place.Name is "parallel-x" or "radial-z");
    }

    private static bool EqualWithinNanometres((double X, double Y, double Z) expected, (double X, double Y, double Z) actual) =>
        Math.Abs(expected.X - actual.X) <= 1e-9 && Math.Abs(expected.Y - actual.Y) <= 1e-9 && Math.Abs(expected.Z - actual.Z) <= 1e-9;

    [Theory]
    [MemberData(nameof(Orientations))]
    public async Task ProbeFiftyOneRecordsTheUnsignedNamesThatWorkWhereTheSignedOnesFail(bool copyShipsSigned, bool radialShipsSigned)
    {
        var plan = FiftyOnePlan(Family(copyShipsSigned), Family(radialShipsSigned));
        var world = World.OnlyUnsignedAxesWork();
        var (record, transport, console) = await Run(plan, world);

        Assert.True(record.Completed);

        // Whichever step of a pair is the shipped one is sent first, and its outcome never
        // holds the other back.
        foreach (var axis in Axes)
        {
            Assert.True(transport.Executed.IndexOf($"p51-copy-{Word(Family(copyShipsSigned))}-{axis}") <
                transport.Executed.IndexOf($"p51-copy-{Word(Family(!copyShipsSigned))}-{axis}"));
            Assert.True(transport.Executed.IndexOf($"p51-radial-{Word(Family(radialShipsSigned))}-{axis}") <
                transport.Executed.IndexOf($"p51-radial-{Word(Family(!radialShipsSigned))}-{axis}"));
            Assert.Contains($"p51-copy-signed-{axis}", transport.Executed);
            Assert.Contains($"p51-radial-signed-{axis}", transport.Executed);
        }

        Assert.Empty(world.ReadsOfMissingObjects);
        Assert.Empty(console.Checkpoints);
        Assert.Equal("true", Observed(record, "c51-frame", "transform_captured"));
        Assert.Equal("parallel-y", Observed(record, "c51-parallel-y", "projection"));
        foreach (var axis in Axes)
        {
            // The signed step failed: that is recorded, and its read is never sent.
            Assert.Equal((ProbeOutcomeKind.MpFailed, StepClassification.Observed),
                (Of(record, $"p51-copy-signed-{axis}").Outcome!.Kind, Of(record, $"p51-copy-signed-{axis}").Classification));
            Assert.Equal([false], Matched(record, $"p51-copy-signed-{axis}"));
            Assert.Equal([false], Matched(record, $"p51-radial-signed-{axis}"));
            AssertNeverSent(record, transport, $"c51-copy-signed-{axis}", $"c51-radial-signed-{axis}");

            // The unsigned step succeeded and its read names what it did.
            Assert.Equal([true], Matched(record, $"p51-copy-unsigned-{axis}"));
            Assert.Equal((axis, "true"), (Observed(record, $"c51-copy-unsigned-{axis}", "reversed_axis"), Observed(record, $"c51-copy-unsigned-{axis}", "origin_unchanged")));
            Assert.Equal([true, true], Matched(record, $"c51-copy-unsigned-{axis}"));
            Assert.Equal([true], Matched(record, $"p51-radial-unsigned-{axis}"));
            Assert.Equal("radial-" + axis, Observed(record, $"c51-radial-unsigned-{axis}", "projection"));
            Assert.Equal([true], Matched(record, $"c51-radial-unsigned-{axis}"));
        }
    }

    [Theory]
    [InlineData("rejected", "ArgumentRejected")]
    [InlineData("mp-failed", "MpFailed")]
    public async Task ProbeFiftyOneRecordsAnUnsignedNameThatIsRefusedWhereTheSignedOneWorks(string refusal, string expectedKind)
    {
        var kind = Enum.Parse<ProbeOutcomeKind>(expectedKind);
        foreach (var (copyShipsSigned, radialShipsSigned) in new[] { (true, true), (true, false), (false, true), (false, false) })
        {
            var plan = FiftyOnePlan(Family(copyShipsSigned), Family(radialShipsSigned));
            var world = new World { Copy = signed => signed ? "named-axis" : refusal, Radial = signed => signed ? "radial" : refusal };
            var (record, transport, _) = await Run(plan, world);

            Assert.True(record.Completed);
            Assert.Empty(world.ReadsOfMissingObjects);
            foreach (var axis in Axes)
            {
                Assert.Equal([true], Matched(record, $"p51-copy-signed-{axis}"));
                Assert.Equal([true, true], Matched(record, $"c51-copy-signed-{axis}"));
                Assert.Equal([true], Matched(record, $"c51-radial-signed-{axis}"));
                Assert.Equal(kind, Of(record, $"p51-copy-unsigned-{axis}").Outcome!.Kind);
                Assert.Equal(kind, Of(record, $"p51-radial-unsigned-{axis}").Outcome!.Kind);
                Assert.Equal([false], Matched(record, $"p51-copy-unsigned-{axis}"));
                AssertNeverSent(record, transport, $"c51-copy-unsigned-{axis}", $"c51-radial-unsigned-{axis}");
            }
        }
    }

    // MP code 2 alone is not the answer: the read after it says what the step did.
    [Theory]
    [MemberData(nameof(Orientations))]
    public async Task ProbeFiftyOneRecordsAnAcceptedNameThatDoesSomethingElse(bool copyShipsSigned, bool radialShipsSigned)
    {
        var plan = FiftyOnePlan(Family(copyShipsSigned), Family(radialShipsSigned));
        var world = new World { Copy = static signed => signed ? "named-axis" : "x-always", Radial = static signed => signed ? "radial" : "parallel" };
        var (record, _, _) = await Run(plan, world);

        Assert.True(record.Completed);
        foreach (var axis in Axes)
        {
            Assert.Equal([true], Matched(record, $"p51-copy-unsigned-{axis}"));
            Assert.Equal("x", Observed(record, $"c51-copy-unsigned-{axis}", "reversed_axis"));
            Assert.Equal([axis == "x", true], Matched(record, $"c51-copy-unsigned-{axis}"));
            Assert.Equal([true], Matched(record, $"p51-radial-unsigned-{axis}"));
            Assert.Equal("parallel-" + axis, Observed(record, $"c51-radial-unsigned-{axis}", "projection"));
            Assert.Equal([false], Matched(record, $"c51-radial-unsigned-{axis}"));
            Assert.Equal([true], Matched(record, $"c51-radial-signed-{axis}"));
        }

        // A projection that leaves the point where it was is named too.
        var still = await Run(FiftyOnePlan(Family(copyShipsSigned), Family(radialShipsSigned)), new World { Radial = static _ => "source" });
        Assert.Equal("source", Observed(still.Record, "c51-radial-signed-z", "projection"));
        Assert.Equal([false], Matched(still.Record, "c51-radial-signed-z"));
    }

    // A step the comparisons rest on: anything but what it requires stops the run before the
    // next step is sent, so no probe step runs on a fixture that is not as planned.
    [Theory]
    [InlineData("p51-frame", "mp-failed", ProbeSession.UnexpectedDispositionStop, "c51-frame")]
    [InlineData("p51-frame", "code-4", ProbeSession.RequirementStop, "c51-frame")]
    [InlineData("c51-frame", "mp-failed", ProbeSession.UnexpectedDispositionStop, "the first copy")]
    [InlineData("c51-frame", "no-observations", ProbeSession.RequirementStop, "the first copy")]
    [InlineData("s-plane-PS51", "mp-failed", ProbeSession.UnexpectedDispositionStop, "s-surface-S51")]
    [InlineData("s-surface-S51", "mp-failed", ProbeSession.UnexpectedDispositionStop, "p51-active-collection")]
    [InlineData("p51-active-collection", "mp-failed", ProbeSession.UnexpectedDispositionStop, "p51-parallel-y")]
    [InlineData("p51-active-collection", "code-4", ProbeSession.RequirementStop, "p51-parallel-y")]
    [InlineData("p51-parallel-y", "mp-failed", ProbeSession.UnexpectedDispositionStop, "c51-parallel-y")]
    [InlineData("c51-parallel-y", "mp-failed", ProbeSession.UnexpectedDispositionStop, "the first projection")]
    [InlineData("c51-parallel-y", "elsewhere", ProbeSession.RequirementStop, "the first projection")]
    public async Task AProbeFiftyOneFixtureStepStopsTheRunUnlessItIsAsRequired(string id, string reply, string reason, string next)
    {
        var plan = Select(ProbePhase.Worker, 51);

        // The first copy and the first projection send the family of axis name the target ships.
        next = next switch
        {
            "the first copy" => $"p51-copy-{Word(ShippedFamily(plan, "copy"))}-x",
            "the first projection" => $"p51-radial-{Word(ShippedFamily(plan, "radial"))}-x",
            _ => next
        };
        var planned = plan.Steps.Select(static step => step.Id).ToList();
        Assert.Equal(next, planned[planned.IndexOf(id) + 1]);
        var world = new World { ParallelLandsElsewhere = reply == "elsewhere" };
        switch (reply)
        {
            case "mp-failed":
                world.Replies[id] = TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
                break;
            case "code-4":
                world.Replies[id] = TestSupport.Outcome(ProbeOutcomeKind.Succeeded) with { MpResultCode = 4 };
                break;
            case "no-observations":
                world.Replies[id] = TestSupport.Outcome(ProbeOutcomeKind.Succeeded);
                break;
            default:
                break;
        }

        var (record, transport, _) = await Run(plan, world);

        Assert.Equal((reason, id), (record.StopReason, record.StoppedAt));
        Assert.False(record.Completed);
        Assert.Equal(id, transport.Executed[^1]);
        Assert.DoesNotContain(next, transport.Executed);
        Assert.Equal(StepClassification.NotRun, Of(record, next).Classification);
        if (reply == "elsewhere")
        {
            Assert.Equal("other", Observed(record, id, "projection"));
        }
    }

    // Probe 52: the second Z rotation

    [Fact]
    public void TheKnownRotationsAreSentAsTheDecompositionsDefineThem()
    {
        var plan = Select(ProbePhase.PublicApi, 52);
        (string Name, double[] Degrees)[] expected = [("first", [33, 47, 112]), ("second", [-140, 110, 25])];
        Assert.Equal(expected.Select(static rotation => rotation.Name), ProbeCatalog.EulerSecondRotations.Select(static rotation => rotation.Name));
        Assert.Equal(Rotations, expected.Select(static rotation => rotation.Name));
        Assert.Equal(8, plan.Steps.Count(static step => step.Probe == "52"));

        foreach (var (name, degrees) in expected)
        {
            Assert.Equal(degrees, ProbeCatalog.EulerSecondRotations.Single(rotation => rotation.Name == name).Degrees);

            // Two Z angles that differ and a middle angle away from 0 and 180: only then can a
            // repeated first angle be told from the right second one.
            Assert.True(SessionSixGeometry.Discriminates(degrees));
            foreach (var sequence in Sequences)
            {
                var middle = sequence == "zxz" ? 'X' : 'Y';
                var forward = Step(plan, $"p52-{sequence}-{name}");
                var inverse = Step(plan, $"p52-{sequence}-{name}-inverse");
                var values = EulerValues(middle, degrees);
                IReadOnlyList<double> Sent(ProbeStep step) => step.Request switch
                {
                    Api.DecomposeTransformIntoDoublesEulerZxzRequest zxz => zxz.InputTransform.Values,
                    Api.DecomposeTransformIntoDoublesEulerZyzRequest zyz => zyz.InputTransform.Values,
                    _ => throw new InvalidOperationException(step.Id)
                };

                Assert.Equal(sequence == "zxz", forward.Request is Api.DecomposeTransformIntoDoublesEulerZxzRequest);
                Assert.Equal(forward.Request.GetType(), inverse.Request.GetType());
                Assert.Equal(values, Sent(forward), static (expectedValue, actual) => Math.Abs(expectedValue - actual) <= 1e-12);
                Assert.Equal(TransposedValues(values), Sent(inverse), static (expectedValue, actual) => Math.Abs(expectedValue - actual) <= 1e-12);
                Assert.Equal(values, SessionSixGeometry.EulerTransform(middle, degrees), static (expectedValue, actual) => Math.Abs(expectedValue - actual) <= 1e-12);
                Assert.Equal(degrees, EulerAngles(middle, values), static (expectedValue, actual) => Math.Abs(expectedValue - actual) <= 1e-9);

                // Both steps are the shipped sequence, read both Rz angles through one getter
                // label, and the inverse step follows its forward step.
                Assert.All(new[] { forward, inverse }, static step =>
                {
                    Assert.Equal(VariantKind.Shipped, step.Variant.Kind);
                    Assert.Equal(OperatorCheckpoint.None, step.Checkpoints);
                    Assert.Equal(2, step.Command.OutputArguments.Count(static output => output.Name == "Euler Rz"));
                });
                Assert.Equal([forward.Id], inverse.Prerequisites);
                Assert.Equal(["second_rz_retrieval", "shipped_outputs_rebuild_input", "matrix_candidate", "matrix_second_matches_sent"],
                    forward.Hypotheses.Select(static hypothesis => hypothesis.ObservationKey));
                Assert.Equal(["shipped_outputs_rebuild_input", "complement_candidate", "complement_agrees_with_matrix"], inverse.Hypotheses.Select(static hypothesis => hypothesis.ObservationKey));

                // Exactly one reading of the first two angles fits each rotation.
                var rotation = SessionSixGeometry.Rotation(values);
                var reading = Assert.Single(SessionSixGeometry.Readings(middle, rotation, degrees[0], degrees[1]));
                Assert.Equal("as-sent", reading.Name);
                Assert.True(SessionSixGeometry.SameAngle(reading.SecondDegrees, degrees[2]));
                var transposed = EulerAngles(middle, TransposedValues(values));
                Assert.Equal("transposed", Assert.Single(SessionSixGeometry.Readings(middle, rotation, transposed[0], transposed[1])).Name);
                Assert.Equal("as-sent-radians",
                    Assert.Single(SessionSixGeometry.Readings(middle, rotation, degrees[0] * Math.PI / 180, degrees[1] * Math.PI / 180)).Name);
                Assert.Empty(SessionSixGeometry.Readings(middle, rotation, degrees[0] + 10, degrees[1]));
            }
        }
    }

    // A valid inverse control can coexist with a wrong public third angle.
    [Theory]
    [InlineData("distinct", "as-sent", "distinct", "verified", "true", "verified", "supplement-of-first", "true")]
    [InlineData("repeats-first", "as-sent", "repeats-first", "verified", "true", "verified", "supplement-of-first", "true")]
    [InlineData("repeats-first-radians", "as-sent-radians", "repeats-first", "verified", "true", "verified", "supplement-of-first", "true")]
    [InlineData("transposed-repeats-first", "transposed", "repeats-first", "verified", "true", "verified", "supplement-of-first", "true")]
    [InlineData("other-second", "as-sent", "other-value", "verified", "true", "verified", "supplement-of-first", "true")]
    [InlineData("wrong-first", "none", "inconclusive", "not-verified", null, "no-control", null, null)]
    [InlineData("not-a-number", null, "inconclusive", "inconclusive", null, "no-control", null, null)]
    public async Task ProbeFiftyTwoSeparatesARetrievalThatCannotWorkFromAnInconclusiveOne(
        string behaviour, string? convention, string retrieval, string matrix, string? matchesSent, string complement, string? rule, string? agrees)
    {
        var plan = Select(ProbePhase.PublicApi, 52);
        var (record, transport, console) = await Run(plan, new World { Euler = behaviour });

        Assert.True(record.Completed);
        Assert.Empty(console.Checkpoints);
        foreach (var sequence in Sequences)
        {
            foreach (var name in Rotations)
            {
                var forward = $"p52-{sequence}-{name}";
                var inverse = forward + "-inverse";
                Assert.Contains(forward, transport.Executed);
                Assert.Equal((convention, retrieval, matrix, matchesSent),
                    (Observed(record, forward, "convention"), Observed(record, forward, "second_rz_retrieval"),
                        Observed(record, forward, "matrix_candidate"), Observed(record, forward, "matrix_second_matches_sent")));
                Assert.Equal((complement, rule, agrees),
                    (Observed(record, inverse, "complement_candidate"), Observed(record, inverse, "complement_rule"),
                        Observed(record, inverse, "complement_agrees_with_matrix")));
                var reconstructs = behaviour == "distinct";
                Assert.Equal([retrieval == "distinct", reconstructs, matrix == "verified", matchesSent == "true"], Matched(record, forward));
                Assert.Equal([reconstructs, complement == "verified", agrees == "true"], Matched(record, inverse));
                if (behaviour is "distinct" or "repeats-first")
                {
                    Assert.Equal(("true", "true", behaviour == "distinct" ? "as-sent" : "no", "true"),
                        (Observed(record, forward, "first_rz_matches"), Observed(record, forward, "middle_matches"),
                            Observed(record, forward, "shipped_outputs_rebuild_input"), Observed(record, forward, "translation_zero")));
                    Assert.Equal(reconstructs ? "false" : "true", Observed(record, forward, "rz_outputs_equal"));
                    Assert.Equal(reconstructs ? "as-sent" : "no", Observed(record, inverse, "shipped_outputs_rebuild_input"));
                    Assert.Equal("true", Observed(record, inverse, "translation_zero"));
                }
            }
        }
    }

    [Fact]
    public async Task InverseTranslationsAreMeasuredIndependentlyOfTheForwardRotation()
    {
        var (record, _, _) = await Run(Select(ProbePhase.PublicApi, 52), new World { InverseTranslation = 1 });
        Assert.True(record.Completed);
        foreach (var sequence in Sequences)
        {
            foreach (var name in Rotations)
            {
                var forward = $"p52-{sequence}-{name}";
                Assert.Equal("true", Observed(record, forward, "translation_zero"));
                Assert.Equal("false", Observed(record, forward + "-inverse", "translation_zero"));
            }
        }
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public void TheSecondRotationFlagsNeedAControlTheyCanBeComparedWith(char middle)
    {
        double[] sent = [33, 47, 112];
        double[] zero = [0, 0, 0];
        var values = EulerValues(middle, sent);
        var inverse = TransposedValues(values);
        var inverseAngles = EulerAngles(middle, inverse);

        // No forward step yet: the inverse has nothing to be compared with.
        var rotation = new EulerSecondRotation(middle);
        Assert.Equal("no-control", Assert.Single(rotation.Inverse(inverse, inverseAngles)).Value);

        // A forward step that verified the matrix candidate, then each thing the inverse could return.
        var forward = rotation.Forward(sent, values, zero, [sent[0], sent[1], sent[0]]);
        Assert.Equal(("repeats-first", "verified", "true", "true"),
            (forward["second_rz_retrieval"], forward["matrix_candidate"], forward["matrix_second_matches_sent"], forward["rotation_discriminates"]));
        var supplement = rotation.Inverse(inverse, inverseAngles);
        Assert.Equal(("verified", "supplement-of-first", "true"),
            (supplement["complement_candidate"], supplement["complement_rule"], supplement["complement_agrees_with_matrix"]));
        var negated = rotation.Inverse(inverse, [-sent[2], -sent[1], -sent[0]]);
        Assert.Equal(("verified", "negated-first", "true"),
            (negated["complement_candidate"], negated["complement_rule"], negated["complement_agrees_with_matrix"]));
        var wrong = rotation.Inverse(inverse, [5, sent[1], 5]);
        Assert.Equal(("not-verified", "none", false), (wrong["complement_candidate"], wrong["complement_rule"], wrong.ContainsKey("complement_agrees_with_matrix")));
        Assert.Equal(("false", "inconclusive"),
            (rotation.Inverse(inverse, [double.NaN, 1, 2])["angles_readable"], rotation.Inverse(inverse, [double.NaN, 1, 2])["complement_candidate"]));
        Assert.Equal("inconclusive", rotation.Inverse([1, 2, 3], inverseAngles)["complement_candidate"]);

        // The inverse of another rotation is not this rotation's inverse: the comparison is refused.
        Assert.Equal("invalid-comparison", rotation.Inverse(TransposedValues(EulerValues(middle, [10, 20, 30])), inverseAngles)["complement_candidate"]);
        Assert.Equal("invalid-comparison", rotation.Inverse(values, inverseAngles)["complement_candidate"]);

        // A forward step that fits no reading clears the control again.
        Assert.Equal("not-verified", rotation.Forward(sent, values, zero, [sent[0] + 10, sent[1], sent[2]])["matrix_candidate"]);
        Assert.Equal("no-control", rotation.Inverse(inverse, inverseAngles)["complement_candidate"]);

        // A rotation that cannot tell the two Z angles apart is inconclusive, whatever is returned.
        double[] same = [30, 50, 30];
        var equalAngles = new EulerSecondRotation(middle).Forward(same, EulerValues(middle, same), zero, same);
        Assert.Equal(("false", "inconclusive", "verified"),
            (equalAngles["rotation_discriminates"], equalAngles["second_rz_retrieval"], equalAngles["matrix_candidate"]));
        double[] flat = [30, 0, 40];
        var severalReadings = new EulerSecondRotation(middle).Forward(flat, EulerValues(middle, flat), zero, flat);
        Assert.Equal(("ambiguous", "inconclusive", "inconclusive"),
            (severalReadings["convention"], severalReadings["second_rz_retrieval"], severalReadings["matrix_candidate"]));
        Assert.False(SessionSixGeometry.Discriminates([30, 180, 40]));
        Assert.False(SessionSixGeometry.Discriminates([30, 50]));

        // Unreadable outputs and a moved origin are recorded as such.
        var unreadable = new EulerSecondRotation(middle).Forward(sent, values, zero, [sent[0], double.NaN, sent[2]]);
        Assert.Equal(("false", "inconclusive", "inconclusive"),
            (unreadable["angles_readable"], unreadable["second_rz_retrieval"], unreadable["matrix_candidate"]));
        Assert.Equal("false", new EulerSecondRotation(middle).Forward(sent, [1, 2, 3], zero, sent)["angles_readable"]);
        Assert.Equal("false", new EulerSecondRotation(middle).Forward(sent, values, [0, 0, 1], sent)["translation_zero"]);

        // An angle within the tolerance still fits; one outside it does not.
        Assert.Equal("distinct", new EulerSecondRotation(middle).Forward(sent, values, zero, [sent[0] + 1e-4, sent[1], sent[2] + 360])["second_rz_retrieval"]);
        Assert.Equal("none", new EulerSecondRotation(middle).Forward(sent, values, zero, [sent[0] + 1e-2, sent[1], sent[2]])["convention"]);
        Assert.Equal("other-value", new EulerSecondRotation(middle).Forward(sent, values, zero, [sent[0], sent[1], sent[2] + 1e-2])["second_rz_retrieval"]);
    }

    // Probe 53: a clear with the list setter skipped, and one with the list setter called with no items

    private static string ListLabel(string kind) =>
        kind == "objects" ? ProbeCatalog.HighlightObjectsListLabel : ProbeCatalog.HighlightRelationshipsListLabel;

    [Theory]
    [InlineData("objects", "PA", "PB")]
    [InlineData("relationships", "R1", "R53")]
    public void TheSkippedListStepIsTheShippedClearAllAndTheEmptyListIsTheVariation(string kind, string first, string second)
    {
        var plan = Select(ProbePhase.Worker, 53);
        var label = ListLabel(kind);
        var steps = HighlightSteps.ToDictionary(static name => name, name => Step(plan, $"p53-{kind}-{name}"), StringComparer.Ordinal);
        var omit = steps["omit-clear"];
        var empty = steps["empty-clear"];
        static bool Flag(ProbeStep step) => step.Command.InputArguments.Single(static argument => argument.Kind == WorkerMpValueKind.Logical)
            .RequireValue<WorkerBooleanValue>().Value;

        // The step that skips the list setter is the shipped request that clears all highlights:
        // it names nothing, the list setter is not called, the flag is false, nothing else is sent.
        Assert.Equal(VariantKind.Shipped, omit.Variant.Kind);
        Assert.Empty(ProbeCatalog.HighlightedNames(omit.Request));
        var flagOnly = Assert.Single(omit.Command.InputArguments);
        Assert.Equal((WorkerMpValueKind.Logical, "SetBoolArg"), (flagOnly.Kind, flagOnly.SdkBinding));
        Assert.False(Flag(omit));
        Assert.DoesNotContain(ProbePlan.DescribeSequence(omit), line => line.Contains(label, StringComparison.Ordinal));

        // The varied step calls the list setter with no items and the flag false: the sequence
        // that request sent before it skipped the setter. It is the named clear of both with its
        // list emptied, so the list keeps its kind and its SDK binding, and the two steps differ
        // in that one setter call and in nothing else.
        var named = steps["named-clear-all"];
        Assert.Equal((VariantKind.EmptyListArgument, label), (empty.Variant.Kind, empty.Variant.ArgumentLabel));
        Assert.Equal(ProbeOutcomes.AnyDeterminateSdkOutcome, empty.Acceptable);
        Assert.Equal(Described(named.Command.InputArguments), Described(empty.ShippedCommand.InputArguments));
        Assert.Equal([label, flagOnly.Name], empty.Command.InputArguments.Select(static argument => argument.Name));
        Assert.Equal(Described(empty.Command.InputArguments.Where(argument => argument.Name != label)), Described(omit.Command.InputArguments));
        Assert.Empty(ListNames(Input(empty, label)));
        Assert.False(Flag(empty));
        Assert.Equal((Input(named, label).Kind, "SetCollectionObjectNameRefListArg"), (Input(empty, label).Kind, Input(empty, label).SdkBinding));
        Assert.Equal(Input(named, label).Value.GetType(), Input(empty, label).Value.GetType());
        Assert.Contains($"SetCollectionObjectNameRefListArg \"{label}\" = EMPTY LIST", ProbePlan.DescribeSequence(empty));

        // The two highlights before it are made by two calls that each name one item, so the last
        // list a call named holds the second item only. The later control names both; the named
        // clears name the first and both.
        Assert.Equal([first], ListNames(Input(steps["highlight-first"], label)));
        Assert.Equal([second], ListNames(Input(steps["highlight-second"], label)));
        Assert.Equal([first, second], ListNames(Input(steps["rehighlight"], label)));
        Assert.Equal([first], ListNames(Input(steps["named-clear-one"], label)));
        Assert.Equal([first, second], ListNames(Input(steps["named-clear-all"], label)));
        Assert.Equal([true, true, false, true, false, false, false], HighlightSteps.Select(name => Flag(steps[name])));
        Assert.Equal(
            [OperatorObservationText.HighlightsFirstOnly, OperatorObservationText.HighlightsBoth, null, OperatorObservationText.HighlightsBoth, null, null, null],
            HighlightSteps.Select(name => steps[name].RequiredOperatorDetail));
        foreach (var control in new[] { steps["highlight-first"], steps["highlight-second"], steps["rehighlight"] })
        {
            Assert.Equal((VariantKind.Shipped, ProbeOutcomes.Succeeded), (control.Variant.Kind, control.Acceptable));
            Assert.Empty(control.Hypotheses);
        }

        // Every step asks the operator which items show a highlight afterwards, and the steps run in this order.
        var ids = plan.Steps.Select(static step => step.Id).ToList();
        Assert.Equal(HighlightSteps.Select(name => steps[name].Id), ids.Where(id => id.StartsWith($"p53-{kind}-", StringComparison.Ordinal)));
        Assert.All(steps.Values, static step =>
        {
            Assert.Equal(OperatorCheckpoint.After, step.Checkpoints);
            Assert.True(ProbeCatalog.AsksHighlightCount(step));
            Assert.Contains("show a highlight: neither, the first only, the second only, or both", step.Purpose, StringComparison.Ordinal);
        });
        Assert.Equal([steps["highlight-first"].Id], steps["highlight-second"].Prerequisites);
        Assert.Equal([steps["highlight-second"].Id], omit.Prerequisites);
        Assert.Equal([steps["named-clear-one"].Id], empty.Prerequisites);

        // A hypothesis is about what a clearing step did between two reported states, never
        // about a count alone; and every step after the first works that out.
        Assert.All(steps.Values.SelectMany(static step => step.Hypotheses), static hypothesis => Assert.Equal(HighlightEffect.EffectKey, hypothesis.ObservationKey));
        Assert.Equal([HighlightEffect.ClearedAllShown, HighlightEffect.ClearedSecondKeptFirst], omit.Hypotheses.Select(static hypothesis => hypothesis.ExpectedValue));
        Assert.Equal([HighlightEffect.ClearedFirstKeptSecond, HighlightEffect.ClearedAllShown, HighlightEffect.ClearedAllShown],
            HighlightSteps.Skip(4).Select(name => Assert.Single(steps[name].Hypotheses).ExpectedValue));
        Assert.Equal([false, true, true, true, true, true, true], HighlightSteps.Select(name => steps[name].Derives is not null));

        // The second relationship is made first and must succeed; the objects run before the relationships.
        var relationship = Step(plan, "p53-relationship");
        Assert.Equal((ProbeOutcomes.Succeeded, "MP code 2"), (relationship.Acceptable, relationship.Requirement?.Description));
        Assert.False(ProbeCatalog.AsksHighlightCount(relationship));
        Assert.Equal(["p53-relationship", "p53-objects-named-clear-all"], Step(plan, "p53-relationships-highlight-first").Prerequisites);
    }

    // What the record says for each thing SpatialAnalyzer could do with the skipped list setter
    // and with the list setter called with no items. The reported items are the operator's; what a clear did
    // follows from the report before it and the report after it, and only when the step succeeded
    // and something was shown before it.
    [Theory]
    [InlineData("clears-all", "ArgumentRejected", "Succeeded", "0", "cleared-all-shown", "1-second", "not-evaluated", "cleared-all-shown")]
    [InlineData("last-list", "ArgumentRejected", "Succeeded", "1-first", "cleared-second-kept-first", "1-second", "not-evaluated", "cleared-all-shown")]
    [InlineData("no-change", "ArgumentRejected", "Succeeded", "2", "no-change", "1-second", "not-evaluated", "cleared-all-shown")]
    [InlineData("mp-failed", "ArgumentRejected", "MpFailed", "2", "not-evaluated", "1-second", "not-evaluated", "cleared-all-shown")]
    [InlineData("clears-all", "Succeeded", "Succeeded", "0", "cleared-all-shown", "0", "cleared-all-shown", "not-evaluated")]
    [InlineData("no-change", "MpFailed", "Succeeded", "2", "no-change", "1-second", "not-evaluated", "cleared-all-shown")]
    public async Task ProbeFiftyThreeRecordsWhatTheOperatorSawAfterEveryStepAndWhatEachClearDid(
        string omitted, string emptyListKind, string expectedOmitKind, string afterOmit, string omitEffect, string afterEmpty, string emptyEffect,
        string clearAllEffect)
    {
        var emptyList = Enum.Parse<ProbeOutcomeKind>(emptyListKind);
        var omitKind = Enum.Parse<ProbeOutcomeKind>(expectedOmitKind);
        var plan = Select(ProbePhase.Worker, 53);
        var world = new World { OmittedList = omitted, EmptyList = emptyList };
        var (record, transport, console) = await Run(plan, world);
        static List<bool> One(string effect) => effect == HighlightEffect.NotEvaluated ? [] : [true];

        Assert.True(record.Completed);
        foreach (var kind in HighlightKinds)
        {
            string? Count(string name) => Observed(record, $"p53-{kind}-{name}", OperatorObservationText.HighlightCountKey);
            string? Effect(string name) => Observed(record, $"p53-{kind}-{name}", HighlightEffect.EffectKey);
            Assert.Equal(["1-first", "2", afterOmit, "2", "1-second", afterEmpty, "0"], HighlightSteps.Select(Count));
            Assert.Equal(omitKind, Of(record, $"p53-{kind}-omit-clear").Outcome!.Kind);
            Assert.Equal(emptyList, Of(record, $"p53-{kind}-empty-clear").Outcome!.Kind);
            Assert.Equal([null, null, omitEffect, null, "cleared-first-kept-second", emptyEffect, clearAllEffect], HighlightSteps.Select(Effect));

            // A clear that was not evaluated matches no hypothesis; one that was matches the
            // hypothesis its effect names and no other.
            Assert.Equal(omitEffect == HighlightEffect.NotEvaluated ? [] : [omitEffect == "cleared-all-shown", omitEffect == "cleared-second-kept-first"],
                Matched(record, $"p53-{kind}-omit-clear"));
            Assert.Equal([true], Matched(record, $"p53-{kind}-named-clear-one"));
            Assert.Equal(One(emptyEffect), Matched(record, $"p53-{kind}-empty-clear"));
            Assert.Equal(One(clearAllEffect), Matched(record, $"p53-{kind}-named-clear-all"));
            Assert.Equal("2", Observed(record, $"p53-{kind}-omit-clear", HighlightEffect.BeforeKey));
            Assert.Equal(omitKind == ProbeOutcomeKind.Succeeded ? null : "step-did-not-succeed", Observed(record, $"p53-{kind}-omit-clear", HighlightEffect.ReasonKey));
            Assert.Equal(clearAllEffect == HighlightEffect.NotEvaluated ? "no-visible-before-state" : null,
                Observed(record, $"p53-{kind}-named-clear-all", HighlightEffect.ReasonKey));

            // The answer itself is kept as the operator gave it, next to the step's own outcome.
            foreach (var name in HighlightSteps)
            {
                var step = Of(record, $"p53-{kind}-{name}");
                var answer = Assert.Single(step.OperatorObservations);
                Assert.Equal((OperatorCheckpoint.After, "none highlights-" + Count(name)), (answer.Timing, answer.Text));
                Assert.Contains($"p53-{kind}-{name}:after", console.Checkpoints);
            }
        }

        Assert.Equal(14, transport.Executed.Count(static id => id.StartsWith("p53-", StringComparison.Ordinal) && id != "p53-relationship"));
        Assert.Equal(14, console.Checkpoints.Count);
    }

    // A control whose highlights the operator did not report: nothing later is sent, so the
    // varied step never runs on a state nobody saw.
    [Theory]
    [InlineData("p53-objects-highlight-first", "none highlights-2", ProbeSession.OperatorDetailStop, "p53-objects-highlight-second")]
    [InlineData("p53-objects-highlight-first", "none highlights-1-second", ProbeSession.OperatorDetailStop, "p53-objects-highlight-second")]
    [InlineData("p53-objects-highlight-first", "none", ProbeSession.OperatorDetailStop, "p53-objects-highlight-second")]
    [InlineData("p53-objects-highlight-second", "none highlights-1-first", ProbeSession.OperatorDetailStop, "p53-objects-omit-clear")]
    [InlineData("p53-objects-highlight-second", "none highlights-1-second", ProbeSession.OperatorDetailStop, "p53-objects-omit-clear")]
    [InlineData("p53-objects-rehighlight", "none highlights-0", ProbeSession.OperatorDetailStop, "p53-objects-named-clear-one")]
    [InlineData("p53-relationships-highlight-first", "none highlights-2", ProbeSession.OperatorDetailStop, "p53-relationships-highlight-second")]
    [InlineData("p53-objects-highlight-first", "license-prompt-abort", ProbeSession.LicensePromptStop, "p53-objects-highlight-second")]
    public async Task AHighlightControlTheOperatorDidNotSeeStopsTheRun(string id, string answer, string reason, string next)
    {
        var plan = Select(ProbePhase.Worker, 53);
        var world = new World();
        var (record, transport, _) = await Run(plan, world, (step, timing) => step.Id == id ? answer : world.Answer(step, timing));

        Assert.Equal((reason, id), (record.StopReason, record.StoppedAt));
        Assert.False(record.Completed);
        Assert.Equal(id, transport.Executed[^1]);
        Assert.DoesNotContain(next, transport.Executed);

        // The control's own outcome stands; only the run stops.
        Assert.Equal((StepClassification.Observed, ProbeOutcomeKind.Succeeded), (Of(record, id).Classification, Of(record, id).Outcome!.Kind));
        Assert.Equal(answer, Assert.Single(Of(record, id).OperatorObservations).Text);
        Assert.Equal(StepClassification.NotRun, Of(record, next).Classification);
    }

    [Theory]
    [InlineData("none highlights-2", "none highlights-2")]
    [InlineData("NONE HIGHLIGHTS-1-FIRST", "none highlights-1-first")]
    [InlineData("none highlights-1-second", "none highlights-1-second")]
    [InlineData("none highlights-0", "none highlights-0")]
    [InlineData("license-prompt-abort", "license-prompt-abort")]
    [InlineData("none", null)]
    [InlineData("none highlights-1", null)]
    [InlineData("dialog-dismissed highlights-0", null)]
    [InlineData("dialog-seen highlights-2", null)]
    [InlineData("none highlights-1-first lines-shown", null)]
    [InlineData("none highlight-shown", null)]
    [InlineData("none highlights-3", null)]
    [InlineData("none highlights-1-first highlights-2", null)]
    [InlineData("highlights-2", null)]
    [InlineData("license-prompt-abort highlights-2", null)]
    public void AHighlightAnswerIsAcceptedOnlyWhereItIsAskedAndSaysWhichItem(string raw, string? expected)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var plan = Select(ProbePhase.Worker, 53);
        var asks = Step(plan, "p53-relationships-omit-clear");

        Assert.Equal(expected is not null, OperatorObservationText.TryNormalize(raw, asks, OperatorCheckpoint.After, out var observation));
        Assert.Equal(expected ?? string.Empty, observation);

        // At a session 6 checkpoint that does not ask for it, a highlight word is refused, and
        // so is every other detail word and every word about a dialog.
        var plain = raw is "none" or "license-prompt-abort";
        foreach (var (step, timing) in new[] { (asks, OperatorCheckpoint.Before), (Step(plan, "p53-relationship"), OperatorCheckpoint.After) })
        {
            Assert.Equal(plain, OperatorObservationText.TryNormalize(raw, step, timing, out var elsewhere));
            Assert.Equal(plain, elsewhere.Length > 0);
        }

        // At a checkpoint of an earlier session a highlight word of probe 53 is refused, and
        // whatever was accepted before probe 53 still is.
        var counts = raw.Contains("highlights-", StringComparison.OrdinalIgnoreCase);
        var general = OperatorObservationText.TryNormalize(raw, out _);
        var earlier = Step(Select(ProbePhase.PublicApi, 44), "p44-objects-highlight");
        Assert.Equal(general && !counts, OperatorObservationText.TryNormalize(raw, earlier, OperatorCheckpoint.Before, out var before));
        Assert.Equal(general && !counts, before.Length > 0);

        var probeFortyFour = Step(Select(ProbePhase.PublicApi, 44), "p44-objects-clear");
        Assert.False(OperatorObservationText.TryNormalize("none highlights-2", probeFortyFour, OperatorCheckpoint.After, out _));
        Assert.True(OperatorObservationText.TryNormalize("none highlight-shown", probeFortyFour, OperatorCheckpoint.After, out _));
        Assert.True(OperatorObservationText.TryNormalize("dialog-dismissed highlight-shown", probeFortyFour, OperatorCheckpoint.After, out _));
    }

    [Fact]
    public void TheHighlightAnswerIsReadFromTheClosedVocabulary()
    {
        Assert.Equal(["highlights-0", "highlights-1-first", "highlights-1-second", "highlights-2"], OperatorObservationText.HighlightCounts);
        Assert.All(OperatorObservationText.HighlightCounts, static word => Assert.Contains(word, OperatorObservationText.Details));
        Assert.All(OperatorObservationText.HighlightCounts, static word => Assert.Contains(word, OperatorObservationText.SessionSixRule, StringComparison.Ordinal));
        Assert.DoesNotContain("highlights-", OperatorObservationText.Rule, StringComparison.Ordinal);
        Assert.DoesNotContain("dialog", OperatorObservationText.SessionSixRule, StringComparison.Ordinal);
        Assert.Equal(("2", "1-first", "1-second", "0", null), (OperatorObservationText.HighlightCountOf("none highlights-2"),
            OperatorObservationText.HighlightCountOf("none highlights-1-first"), OperatorObservationText.HighlightCountOf("none highlights-1-second"),
            OperatorObservationText.HighlightCountOf("none highlights-0"), OperatorObservationText.HighlightCountOf("none")));
        Assert.Null(OperatorObservationText.HighlightCountOf("highlights-2"));
        Assert.Null(OperatorObservationText.HighlightCountOf("none highlights-1"));
        Assert.True(OperatorObservationText.HasDetail("none highlights-2", "highlights-2"));
        Assert.False(OperatorObservationText.HasDetail("none highlights-1-first", "highlights-2"));
        Assert.False(OperatorObservationText.HasDetail("none", "highlights-2"));
    }

    [Theory]
    [InlineData("objects", true)]
    [InlineData("objects", false)]
    [InlineData("relationships", true)]
    [InlineData("relationships", false)]
    public void AControlThatClearsItsItemCannotEstablishHighlights(string kind, bool changeFirst)
    {
        var plan = Select(ProbePhase.Worker, 53);
        var first = Step(plan, $"p53-{kind}-highlight-first") with { Prerequisites = [] };
        var second = Step(plan, $"p53-{kind}-highlight-second");
        var omit = Step(plan, $"p53-{kind}-omit-clear");
        ProbePlan.Validate(ProbePhase.Worker, [first, second, omit]);

        var control = changeFirst ? first : second;
        if (control.Request is Api.HighlightObjectsRequest objects)
        {
            objects.HighLightObjects = false;
        }
        else
        {
            Assert.IsType<Api.HighlightRelationshipsRequest>(control.Request).HighLightRelationships = false;
        }

        var flag = Assert.Single(control.Command.InputArguments, static argument => argument.Kind == WorkerMpValueKind.Logical);
        Assert.False(flag.RequireValue<WorkerBooleanValue>().Value);
        var error = Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, [first, second, omit]));
        Assert.Contains("skips a highlight list setter without an operator answer after it", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePlanRefusesASkippedHighlightListWithoutItsControlsAndAnyVariationButTheEmptyList()
    {
        var plan = Select(ProbePhase.Worker, 53);
        var first = Step(plan, "p53-objects-highlight-first") with { Prerequisites = [] };
        var second = Step(plan, "p53-objects-highlight-second");
        var omit = Step(plan, "p53-objects-omit-clear");
        var both = Step(plan, "p53-objects-rehighlight") with { Prerequisites = [second.Id] };
        var named = Step(plan, "p53-objects-named-clear-one") with { Prerequisites = [] };
        var empty = Step(plan, "p53-objects-empty-clear") with { Prerequisites = [] };
        ProbePlan.Validate(ProbePhase.Worker, [first, second, omit]);
        ProbePlan.Validate(ProbePhase.Worker, [empty]);
        ProbePlan.Validate(ProbePhase.Worker, [Step(plan, "p53-relationships-empty-clear") with { Prerequisites = [] }]);

        // The step that skips the list setter needs the operator's answer after it, and before
        // it two controls that each named one item and whose highlights the operator confirmed,
        // the second of them the last highlight call before it.
        const string refusal = "skips a highlight list setter without an operator answer after it";
        foreach (var refused in new[]
        {
            [first with { RequiredOperatorDetail = null }, second, omit],
            [first, second with { RequiredOperatorDetail = null }, omit],
            [first, second, omit with { Checkpoints = OperatorCheckpoint.None }],
            new[] { first, second, both, omit with { Prerequisites = [both.Id] } }
        })
        {
            Assert.Contains(refusal, Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, refused)).Message, StringComparison.Ordinal);
        }

        Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, [first, second, omit with { Prerequisites = [] }]));

        // The one variation of a highlight sequence is its list setter called with no items,
        // with the operator's answer after it. Skipping the setter of a request that names
        // items, and another change to the list, are refused.
        const string label = ProbeCatalog.HighlightObjectsListLabel;
        const string variation = "varies a highlight sequence other than by calling its list setter with no items";
        foreach (var refused in new[]
        {
            empty with { Checkpoints = OperatorCheckpoint.None },
            empty with { Variant = CommandVariant.Omit(label) },
            empty with { Variant = CommandVariant.Recase(label, label.ToUpperInvariant()) }
        })
        {
            Assert.Contains(variation, Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, [refused])).Message, StringComparison.Ordinal);
        }

        // No step sends a list of no items with the flag true: not the variation, and not the
        // shipped sequence of a request that names nothing and sets the flag.
        var flagTrue = new Api.HighlightObjectsRequest { HighLightObjects = true };
        flagTrue.ObjectNames.Add(((Api.HighlightObjectsRequest)empty.Request).ObjectNames);
        const string unseen = "sends a highlight list with no items and the flag true";
        foreach (var refused in new[]
        {
            empty with { Request = flagTrue },
            omit with { Request = new Api.HighlightObjectsRequest { HighLightObjects = true }, Prerequisites = [] },
            Step(Select(ProbePhase.PublicApi, 44), "p44-objects-clear") with { Request = new Api.HighlightObjectsRequest { HighLightObjects = true }, Prerequisites = [] }
        })
        {
            Assert.Equal([0], refused.Command.InputArguments.Where(static argument => argument.Kind != WorkerMpValueKind.Logical).Select(static list => ListNames(list).Count));
            Assert.True(Assert.Single(refused.Command.InputArguments, static argument => argument.Kind == WorkerMpValueKind.Logical).RequireValue<WorkerBooleanValue>().Value);
            Assert.Contains(unseen, Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(refused.Phase, [refused])).Message, StringComparison.Ordinal);
        }

        var narrowed = Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, [empty with { Acceptable = ProbeOutcomes.Succeeded }]));
        Assert.Contains("must record every determinate outcome of its variant", narrowed.Message, StringComparison.Ordinal);

        // An item name list with no items exists as a value, but only the list of Highlight
        // Relationships may be sent that way: probe 49's summary list is refused.
        var summary = Step(Select(ProbePhase.Worker, 49), "p49-shipped") with
        {
            Variant = CommandVariant.EmptyList(ProbeCatalog.SummaryListLabel),
            Prerequisites = []
        };
        Assert.Empty(Assert.IsType<WorkerCollectionItemNameListValue>(Input(summary, ProbeCatalog.SummaryListLabel).Value).Values);
        var elsewhere = Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, [summary]));
        Assert.Contains("empties an item name list other than the list of Highlight Relationships", elsewhere.Message, StringComparison.Ordinal);

        // Every probe 53 highlight step has a checkpoint after it: the operator's report is its only measurement.
        var unwatched = Assert.Throws<InvalidOperationException>(() =>
            ProbePlan.Validate(ProbePhase.Worker, [named with { Checkpoints = OperatorCheckpoint.None }]));
        Assert.Contains("changes highlights that only the operator can report", unwatched.Message, StringComparison.Ordinal);

        // A required answer belongs to a shipped control with a checkpoint after it, and is a known word.
        foreach (var refused in new[]
        {
            [first, second, omit with { RequiredOperatorDetail = OperatorObservationText.HighlightsNone }],
            [first with { RequiredOperatorDetail = "both" }],
            [first with { Acceptable = ProbeOutcomes.AnyDeterminateSdkOutcome }],
            new[] { Step(plan, "p53-relationship") with { RequiredOperatorDetail = OperatorObservationText.HighlightsBoth } }
        })
        {
            var exception = Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.Worker, refused));
            Assert.Contains("requires an operator answer", exception.Message, StringComparison.Ordinal);
        }

        var dryRun = plan.RenderDryRun();
        Assert.Contains("OPERATOR ANSWER REQUIRED after the result: highlights-1-first; any other answer stops the run", dryRun, StringComparison.Ordinal);
        Assert.Contains("OPERATOR ANSWER REQUIRED after the result: highlights-2; any other answer stops the run", dryRun, StringComparison.Ordinal);
        Assert.Contains("DERIVED: flags worked out in memory from this step's and earlier steps' observations join its record", dryRun, StringComparison.Ordinal);
        Assert.Contains("SetCollectionObjectNameRefListArg \"Object Names (Empty to clear all)\" = EMPTY LIST", dryRun, StringComparison.Ordinal);
        Assert.Contains("SetCollectionObjectNameRefListArg \"Relationships (Empty to clear all)\" = EMPTY LIST", dryRun, StringComparison.Ordinal);
        Assert.DoesNotContain("OMITTED (setter not called)", dryRun, StringComparison.Ordinal);
    }

    // Probes 54 and 55: frame-set files

    private static ProbeDataFilePreparation PrepareAndRelease(ProbeDataFile file)
    {
        using var input = ProbeDataFile.Prepare(file, out var state);
        return state;
    }

    [Fact]
    public void AFrameSetFileIsPreparedByItsRoleAndObservedByFlagsOnly()
    {
        var root = Directory.CreateTempSubdirectory("briosa-frame-set-");
        try
        {
            var area = ProbeFileArea.At(Path.Combine(root.FullName, "area"));
            var control = new ProbeDataFileControl();
            var export = ProbeDataFile.AbsentBefore(area, "export.txt", captures: control);
            var other = ProbeDataFile.AbsentBefore(area, "other.txt", comparesWith: control);
            var harness = ProbeDataFile.HarnessWritten(area, "harness.txt", ["first 1", "second 2"]);
            var produced = ProbeDataFile.ProducedBy(export);
            static (string, string, string) Flags(IReadOnlyDictionary<string, string> observed) =>
                (observed["data_file_exists_after"], observed["data_file_created_or_changed"], observed["data_file_content_lines"]);

            Assert.Equal((ProbeDataFileRole.AbsentBefore, ProbeDataFileRole.HarnessWritten, ProbeDataFileRole.ProducedEarlier),
                (export.Role, harness.Role, produced.Role));
            Assert.Equal((export.Path, false, true, false), (produced.Path, export.ComparesWithControl, other.ComparesWithControl, export.ChecksFields));

            // An export's file: nothing exists until SpatialAnalyzer writes it. The directory is
            // created by the first preparation and by nothing earlier. A file whose export was
            // never observed is not produced.
            Assert.False(Directory.Exists(area.DirectoryPath));
            Assert.Equal(ProbeDataFilePreparation.NotProduced, PrepareAndRelease(produced));
            Assert.False(Directory.Exists(area.DirectoryPath));
            Assert.Equal(ProbeDataFilePreparation.Ready, PrepareAndRelease(export));
            Assert.True(Directory.Exists(area.DirectoryPath));
            var absent = export.Observe(stepSucceeded: true);
            Assert.Equal(("false", "false", "0", "false"), (Flags(absent).Item1, Flags(absent).Item2, Flags(absent).Item3, absent["data_file_written_by_step"]));
            Assert.Equal(ProbeDataFilePreparation.NotProduced, PrepareAndRelease(produced));

            // Before the control export wrote anything there is nothing to compare with, and a
            // file that is not there is not compared at all.
            Assert.Equal(ProbeDataFilePreparation.Ready, PrepareAndRelease(other));
            File.WriteAllText(other.Path, "x\n");
            Assert.Equal("no-control", other.Observe(stepSucceeded: true)["data_file_equals_control"]);
            Assert.Equal("no-control", new ProbeDataFileControl().Compare([1]));
            File.Delete(other.Path);
            Assert.Equal("not-compared", other.Observe(stepSucceeded: true)["data_file_equals_control"]);

            // A file of white space only was not written with content: it is no control, and it
            // is never read back.
            File.WriteAllText(export.Path, " \n\n\t\n");
            var blank = export.Observe(stepSucceeded: true);
            Assert.Equal(("true", "true", "0", "false"), (Flags(blank).Item1, Flags(blank).Item2, Flags(blank).Item3, blank["data_file_written_by_step"]));
            Assert.Equal(ProbeDataFilePreparation.NotProduced, PrepareAndRelease(produced));
            File.WriteAllText(export.Path, "1 2 3");
            Assert.Equal(ProbeDataFilePreparation.ChangedSinceProduced, PrepareAndRelease(produced));
            File.WriteAllText(other.Path, " \n\n\t\n");
            Assert.Equal("not-compared", other.Observe(stepSucceeded: true)["data_file_equals_control"]);

            // A step that did not succeed: whatever is on disk is not attributed to it, none of
            // its hypotheses is evaluated, and the file is no control and is never read back.
            File.WriteAllText(export.Path, "one 1\n\n   \ntwo 2\n");
            var failed = export.Observe(stepSucceeded: false);
            Assert.Equal(("true", "true", "2", "not-attributed"), (Flags(failed).Item1, Flags(failed).Item2, Flags(failed).Item3, failed["data_file_written_by_step"]));
            Assert.True(Observations.IsInconclusive(failed));
            Assert.Equal(ProbeDataFilePreparation.NotProduced, PrepareAndRelease(produced));
            File.WriteAllText(other.Path, "one 1\n\n   \ntwo 2\n");
            Assert.Equal("no-control", other.Observe(stepSucceeded: true)["data_file_equals_control"]);

            // The step succeeded and the file has content: it wrote it. Only now is the file a
            // control, and only now may the import that names it be sent.
            var written = export.Observe(stepSucceeded: true);
            Assert.Equal(("true", "true", "2", "true"), (Flags(written).Item1, Flags(written).Item2, Flags(written).Item3, written["data_file_written_by_step"]));
            Assert.False(Observations.IsInconclusive(written));
            Assert.Equal(ProbeDataFilePreparation.Ready, PrepareAndRelease(produced));
            Assert.Equal(("true", "false", "2"), Flags(produced.Observe(stepSucceeded: true)));
            Assert.False(produced.Observe(stepSucceeded: true).ContainsKey("data_file_equals_control"));
            Assert.False(produced.Observe(stepSucceeded: true).ContainsKey("data_file_written_by_step"));

            // The same bytes as the control, and other bytes.
            Assert.Equal("true", other.Observe(stepSucceeded: true)["data_file_equals_control"]);
            File.WriteAllText(other.Path, "one 1\ntwo 2\n");
            var different = other.Observe(stepSucceeded: true);
            Assert.Equal(("true", "true", "2", "false"), (Flags(different).Item1, Flags(different).Item2, Flags(different).Item3, different["data_file_equals_control"]));

            // The file an import is to read must still be the file its export's observation saw:
            // other bytes of the same size, fewer bytes, more bytes, no file, and the file again.
            File.WriteAllText(export.Path, "one 1\n\n   \ntwo 3\n");
            Assert.Equal(ProbeDataFilePreparation.ChangedSinceProduced, PrepareAndRelease(produced));
            File.WriteAllText(export.Path, "one 1\n");
            Assert.Equal(ProbeDataFilePreparation.ChangedSinceProduced, PrepareAndRelease(produced));
            File.WriteAllText(export.Path, "one 1\n\n   \ntwo 2\n" + new string('x', ProbeDataFile.MaximumCountedBytes));
            Assert.Equal(ProbeDataFilePreparation.ChangedSinceProduced, PrepareAndRelease(produced));
            File.Delete(export.Path);
            Assert.Equal(ProbeDataFilePreparation.ChangedSinceProduced, PrepareAndRelease(produced));
            File.WriteAllText(export.Path, "one 1\n\n   \ntwo 2\n");
            Assert.Equal(ProbeDataFilePreparation.Ready, PrepareAndRelease(produced));

            // A file that should be absent but exists is never overwritten, and its step is not sent.
            Assert.Equal(ProbeDataFilePreparation.Failed, PrepareAndRelease(export));
            Assert.Equal("one 1\n\n   \ntwo 2\n", File.ReadAllText(export.Path));

            // The harness's own file: its fixed lines, written once, then compared by hash.
            Assert.Equal(ProbeDataFilePreparation.Ready, PrepareAndRelease(harness));
            Assert.Equal("first 1\nsecond 2\n", File.ReadAllText(harness.Path));
            Assert.Equal(("true", "false", "2"), Flags(harness.Observe(stepSucceeded: true)));
            File.AppendAllText(harness.Path, "third 3\n");
            Assert.Equal(("true", "true", "3"), Flags(harness.Observe(stepSucceeded: true)));
            Assert.Equal(ProbeDataFilePreparation.Failed, PrepareAndRelease(harness));
            Assert.Equal("first 1\nsecond 2\nthird 3\n", File.ReadAllText(harness.Path));
            File.Delete(harness.Path);
            Assert.Equal(("false", "true", "0"), Flags(harness.Observe(stepSucceeded: true)));

            // A file that cannot be opened is recorded as unreadable: it was not seen written,
            // and it is compared with nothing.
            using (new FileStream(other.Path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var locked = other.Observe(stepSucceeded: true);
                Assert.Equal(("true", "unreadable", "unverified", "unreadable"), (locked["data_file_exists_after"], locked["data_file_content_lines"],
                    locked["data_file_written_by_step"], locked["data_file_equals_control"]));
            }

            // A file past the limit is not read or hashed: it was not seen written, and it is
            // compared with nothing.
            File.WriteAllText(other.Path, new string('x', ProbeDataFile.MaximumCountedBytes + 1));
            var over = other.Observe(stepSucceeded: true);
            Assert.Equal(("over-limit", "unverified", "not-compared"), (over["data_file_content_lines"], over["data_file_written_by_step"],
                over["data_file_equals_control"]));

            // A directory the harness did not create is not its own.
            Assert.Equal(ProbeDataFilePreparation.Failed, PrepareAndRelease(ProbeDataFile.AbsentBefore(ProbeFileArea.At(root.FullName), "elsewhere.txt")));
            Assert.Equal(ProbeDataFilePreparation.Failed, PrepareAndRelease(ProbeDataFile.HarnessWritten(ProbeFileArea.At(root.FullName), "elsewhere.txt", ["x"])));
            Assert.False(File.Exists(Path.Combine(root.FullName, "elsewhere.txt")));

            // Only an export's file can be read back; a harness file has content on every line;
            // a file is the control or is compared with it, never both.
            Assert.Throws<ArgumentException>(() => ProbeDataFile.ProducedBy(harness));
            Assert.Throws<ArgumentException>(() => ProbeDataFile.ProducedBy(produced));
            Assert.Throws<ArgumentException>(() => ProbeDataFile.HarnessWritten(area, "empty.txt", []));
            Assert.Throws<ArgumentException>(() => ProbeDataFile.HarnessWritten(area, "blank.txt", ["x", " "]));
            Assert.Throws<ArgumentException>(() => ProbeDataFile.HarnessWritten(area, "lines.txt", ["x\ny"]));
            Assert.Throws<ArgumentException>(() => ProbeDataFile.AbsentBefore(area, "both.txt", control, control));
            Assert.Throws<ArgumentException>(() => ProbeDataFile.AbsentBefore(area, Path.Combine("sub", "file.txt")));
            Assert.StartsWith(Path.Combine(Path.GetTempPath(), ProbeFileArea.FrameSetDirectoryPrefix), ProbeFileArea.CreateForFrameSets().DirectoryPath, StringComparison.Ordinal);
            Assert.NotEqual(ProbeFileArea.CreateForFrameSets().DirectoryPath, ProbeFileArea.CreateForFrameSets().DirectoryPath);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static readonly string[] FiftyFourSteps =
    [
        "p54-import-harness-frames", "c54-harness-frames", "c54-harness-frame-1", "c54-harness-frame-2",
        "p54-export-frame-layout", "p54-export-other-layout",
        "p54-reimport-frame-layout", "c54-reimport-frame-layout", "c54-reimport-frame-layout-frame-1", "c54-reimport-frame-layout-frame-2",
        "p54-import-harness-other", "c54-import-harness-other", "c54-import-harness-other-frame-1", "c54-import-harness-other-frame-2",
        "p54-reimport-other-layout", "c54-reimport-other-layout", "c54-reimport-other-layout-frame-1", "c54-reimport-other-layout-frame-2"
    ];

    [Fact]
    public void ProbeFiftyFourComparesOneOtherLayoutWithOneFrameLayoutAndReadsEveryFileInTheLayoutThatWroteIt()
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        Assert.Equal(FiftyFourSteps, plan.Steps.Where(static step => step.Probe == "54").Select(static step => step.Id));
        Assert.Equal(FrameLayoutNumbers, ProbeCatalog.FrameLayouts.Select(static layout => (int)layout));
        Assert.Equal(Enumerable.Range(1, 35).Append(44), ProbeCatalog.OtherLayouts.Select(static layout => (int)layout));
        Assert.Equal((36, 1), ((int)ProbeCatalog.ControlFrameLayout, (int)ProbeCatalog.ComparedOtherLayout));
        Assert.All(ProbeCatalog.FrameLayouts.Concat(ProbeCatalog.OtherLayouts), static layout => Assert.True(Enum.IsDefined(layout)));

        Api.ExportAsciiFrameSetRequest Export(string id) => (Api.ExportAsciiFrameSetRequest)Step(plan, id).Request;
        Api.ImportAsciiPredefinedFrameSetFormatsRequest Import(string id) => (Api.ImportAsciiPredefinedFrameSetFormatsRequest)Step(plan, id).Request;
        string Counted(string id) => ((Api.GetNumberOfFramesInFrameSetRequest)Step(plan, id).Request).FrameSetContainer.ObjectName;
        Api.GetTransformForIthFrameInFrameSetRequest Read(string id) => (Api.GetTransformForIthFrameInFrameSetRequest)Step(plan, id).Request;

        // Both exports write the one harness frame set, each to a file of its own that does not
        // exist, in the plainest form: space separated, no format header, never appended.
        var frame = Export("p54-export-frame-layout");
        var other = Export("p54-export-other-layout");
        Assert.Equal((36, 1), ((int)frame.FileFormat, (int)other.FileFormat));
        Assert.Equal(frame.FrameSetContainer, other.FrameSetContainer);
        Assert.Equal((FixtureNames.Collection, Api.ObjectType.FrameSet), (frame.FrameSetContainer.CollectionName, frame.FrameSetContainer.ObjectType));
        Assert.NotEqual(frame.AsciiFilePath.Path, other.AsciiFilePath.Path);
        Assert.All(new[] { frame, other }, static export =>
        {
            Assert.Equal((Api.ExportDataDelimeterType.Space, false, 6, false, false),
                (export.DataDelimiter, export.IncludeExportFormatInfo, export.DecimalPrecision, export.Append, export.AsciiFilePath.EmbeddedFile));
        });
        var frameFile = Step(plan, "p54-export-frame-layout").DataFile!;
        var otherFile = Step(plan, "p54-export-other-layout").DataFile!;
        Assert.Equal((ProbeDataFileRole.AbsentBefore, false, true), (frameFile.Role, frameFile.ComparesWithControl, frameFile.ChecksFields));
        Assert.Equal((ProbeDataFileRole.AbsentBefore, true, true), (otherFile.Role, otherFile.ComparesWithControl, otherFile.ChecksFields));

        // The control export accepts success only and must be seen to write its file. The
        // content of both exports is compared with the known frames, never counted only.
        Assert.Equal((ProbeOutcomes.Succeeded, "the export was seen to write its file"),
            (Step(plan, "p54-export-frame-layout").Acceptable, Step(plan, "p54-export-frame-layout").Requirement?.Description));
        Assert.Equal(ProbeOutcomes.AnyDeterminateSdkOutcome, Step(plan, "p54-export-other-layout").Acceptable);
        Assert.Equal(["data_file_fields"], Step(plan, "p54-export-frame-layout").Hypotheses.Select(static hypothesis => hypothesis.ObservationKey));
        Assert.Equal(["data_file_written_by_step", "data_file_fields"],
            Step(plan, "p54-export-other-layout").Hypotheses.Select(static hypothesis => hypothesis.ObservationKey));

        // Four imports, each of a file in the layout that wrote it, each into a frame set no
        // other step names, each counted by name.
        (string Id, int Layout, string File, ProbeDataFileRole Role, string? After)[] imports =
        [
            ("import-harness-frames", 36, "harness", ProbeDataFileRole.HarnessWritten, null),
            ("reimport-frame-layout", 36, frame.AsciiFilePath.Path, ProbeDataFileRole.ProducedEarlier, "p54-export-frame-layout"),
            ("import-harness-other", 1, "harness", ProbeDataFileRole.HarnessWritten, null),
            ("reimport-other-layout", 1, other.AsciiFilePath.Path, ProbeDataFileRole.ProducedEarlier, "p54-export-other-layout")
        ];
        string[] controlReads = ["c54-harness-frame-1", "c54-harness-frame-2"];
        foreach (var (id, layout, file, role, after) in imports)
        {
            var step = Step(plan, "p54-" + id);
            var request = Import(step.Id);
            var bootstrap = id == "import-harness-frames";
            Assert.Equal((layout, role, false, false), ((int)request.FileFormat, step.DataFile!.Role, request.EnsureUniqueName, request.AsciiFilePath.EmbeddedFile));
            Assert.Equal(step.DataFile.Path, request.AsciiFilePath.Path);
            if (file != "harness")
            {
                Assert.Equal(file, request.AsciiFilePath.Path);
            }

            Assert.Equal(after is null ? [] : [after], step.OnlyAfterSuccessOf);
            var count = Step(plan, bootstrap ? "c54-harness-frames" : "c54-" + id);
            Assert.Equal(request.FrameSetContainerName.ObjectName, Counted(count.Id));
            Assert.Contains(step.Id, count.Prerequisites);
            if (!bootstrap)
            {
                Assert.Equal([step.Id], count.OnlyAfterSuccessOf);
                Assert.Equal(("frame_count", "3"), (Assert.Single(count.Hypotheses).ObservationKey, count.Hypotheses[0].ExpectedValue));
            }

            // Two frames of the frame set are read, at the two indices that name a frame
            // whichever index is the first, and only after its count was three. A frame set a
            // later import made also waits for both reads of the harness's own frame set to
            // have given the known frames.
            string[] reads = bootstrap ? controlReads : [count.Id + "-frame-1", count.Id + "-frame-2"];
            RequiredObservation[] controls = bootstrap ? [] : [new RequiredObservation(controlReads[1], "control_pair_verified", "true")];
            Assert.Equal([1, 2], reads.Select(read => Read(read).FrameSetIndex));
            Assert.Equal([count.Id], Step(plan, reads[0]).OnlyAfterSuccessOf);
            Assert.Equal([count.Id, reads[0]], Step(plan, reads[1]).OnlyAfterSuccessOf);
            Assert.All(reads, read =>
            {
                var reading = Step(plan, read);
                Assert.Equal(request.FrameSetContainerName.ObjectName, Read(read).FrameSet.ObjectName);
                Assert.Equal([new RequiredObservation(count.Id, "frame_count", "3"), .. controls], reading.OnlyAfterObservation);
                Assert.Equal(["frame_position_known", "frame_rotation"], reading.Hypotheses.Select(static hypothesis => hypothesis.ObservationKey));
                Assert.Equal((OperatorCheckpoint.None, VariantKind.Shipped), (reading.Checkpoints, reading.Variant.Kind));
            });
        }

        Assert.Equal(4, imports.Select(import => Import("p54-" + import.Id).FrameSetContainerName.ObjectName).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(Import("p54-import-harness-frames").FrameSetContainerName, frame.FrameSetContainer);
        Assert.Equal((ProbeOutcomes.Succeeded, "MP code 2"), (Step(plan, "p54-import-harness-frames").Acceptable, Step(plan, "p54-import-harness-frames").Requirement?.Description));
        Assert.Equal(ProbeOutcomes.Succeeded, Step(plan, "c54-harness-frames").Acceptable);
        Assert.NotNull(Step(plan, "c54-harness-frames").Requirement);

        // No step reads a file with another layout than the one that wrote it.
        Assert.DoesNotContain(plan.Steps, static step => step.Id.Contains("frames-as", StringComparison.Ordinal));
        Assert.All(plan.Steps.Where(static step => step.DataFile?.Role == ProbeDataFileRole.ProducedEarlier), step =>
        {
            var producer = Export(Assert.Single(step.OnlyAfterSuccessOf));
            Assert.Equal((producer.FileFormat, producer.AsciiFilePath.Path), (Import(step.Id).FileFormat, Import(step.Id).AsciiFilePath.Path));
        });

        // The steps that send the other layout are watched; the frame-layout controls and the frame reads are not.
        Assert.Equal(
        [
            "p54-export-other-layout", "p54-import-harness-other", "c54-import-harness-other", "p54-reimport-other-layout", "c54-reimport-other-layout"
        ], plan.Steps.Where(static step => step.Checkpoints != OperatorCheckpoint.None).Select(static step => step.Id));
    }

    [Fact]
    public async Task ProbeFiftyFourRecordsFrameLayoutsThatWorkAndAnotherLayoutThatDoesNot()
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var world = World.FrameLayoutsOnly();
        var (record, transport, console) = await Run(plan, world);

        Assert.True(record.Completed);
        Assert.Empty(world.ReadsOfMissingObjects);

        // The harness wrote its own three frames, in the first frame layout, and SpatialAnalyzer
        // read them: the count is three, and the two frames read back are known frames.
        var bootstrap = world.Imports[0];
        Assert.Equal(("FS54", 36), (bootstrap.FrameSet, bootstrap.Layout));
        Assert.Equal(HarnessFrameLines.Select(static line => "FS54" + line), bootstrap.Lines);
        Assert.Equal(("true", "false", "3"), (Observed(record, "p54-import-harness-frames", "data_file_exists_after"),
            Observed(record, "p54-import-harness-frames", "data_file_created_or_changed"), Observed(record, "p54-import-harness-frames", "data_file_content_lines")));
        Assert.Equal("3", Observed(record, "c54-harness-frames", "frame_count"));
        Assert.Equal(("second", "as-expected"), (Observed(record, "c54-harness-frame-1", "frame_is"), Observed(record, "c54-harness-frame-1", "frame_data")));
        Assert.Equal(("third", "as-expected"), (Observed(record, "c54-harness-frame-2", "frame_is"), Observed(record, "c54-harness-frame-2", "frame_data")));

        // The frame layout in both directions: the export holds the known frames field by
        // field, and its import gives them back.
        Assert.Equal(("true", "true", "3"), (Observed(record, "p54-export-frame-layout", "data_file_exists_after"),
            Observed(record, "p54-export-frame-layout", "data_file_created_or_changed"), Observed(record, "p54-export-frame-layout", "data_file_content_lines")));
        Assert.Equal(("true", "as-expected", "as-sent", "as-sent"), (Observed(record, "p54-export-frame-layout", "data_file_written_by_step"),
            Observed(record, "p54-export-frame-layout", "data_file_fields"), Observed(record, "p54-export-frame-layout", "data_file_positions"),
            Observed(record, "p54-export-frame-layout", "data_file_frame_names")));
        Assert.Equal([true], Matched(record, "p54-export-frame-layout"));
        Assert.True(Of(record, "p54-export-frame-layout").RequirementSatisfied);
        Assert.Equal([true], Matched(record, "p54-reimport-frame-layout"));
        Assert.Equal([true], Matched(record, "c54-reimport-frame-layout"));
        Assert.Equal([true, true], Matched(record, "c54-reimport-frame-layout-frame-1"));
        Assert.Equal([true, true], Matched(record, "c54-reimport-frame-layout-frame-2"));

        // The other layout: the export failed, so nothing is attributed to it and none of its
        // hypotheses is evaluated; the import of the harness's positions failed; and nothing
        // that depended on either was sent.
        Assert.Equal(ProbeOutcomeKind.MpFailed, Of(record, "p54-export-other-layout").Outcome!.Kind);
        Assert.Equal(("false", "false", "not-attributed", "not-compared"), (Observed(record, "p54-export-other-layout", "data_file_exists_after"),
            Observed(record, "p54-export-other-layout", "data_file_created_or_changed"), Observed(record, "p54-export-other-layout", "data_file_written_by_step"),
            Observed(record, "p54-export-other-layout", "data_file_equals_control")));
        Assert.Empty(Matched(record, "p54-export-other-layout"));
        Assert.Equal([false], Matched(record, "p54-import-harness-other"));
        Assert.Equal(("true", "false"), (Observed(record, "p54-import-harness-other", "data_file_exists_after"),
            Observed(record, "p54-import-harness-other", "data_file_created_or_changed")));
        AssertNeverSent(record, transport, "c54-import-harness-other", "c54-import-harness-other-frame-1", "c54-import-harness-other-frame-2",
            "p54-reimport-other-layout", "c54-reimport-other-layout", "c54-reimport-other-layout-frame-1", "c54-reimport-other-layout-frame-2");

        // A step that was never sent is never asked about.
        Assert.Equal(["p54-export-other-layout:after", "p54-import-harness-other:after"], console.Checkpoints);
    }

    // "writes": the other layout writes positions only, so its own export read back gives the
    // rotated frame unturned, and that read's rotation hypothesis does not match. "writes-same":
    // it writes what the frame layout writes, which is not the form the harness knows for it.
    [Theory]
    [InlineData("writes", "false", "as-expected", "c54-reimport-other-layout-frame-1", "identity-instead")]
    [InlineData("writes-same", "true", "not-as-expected", "p54-export-other-layout", "as-expected")]
    public async Task ProbeFiftyFourRecordsAnotherLayoutThatWorks(string export, string equalsControl, string fields, string notMatched, string rotatedFrame)
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var world = new World { Export = _ => export };
        var (record, transport, console) = await Run(plan, world);

        Assert.True(record.Completed);
        Assert.Empty(world.ReadsOfMissingObjects);
        Assert.Equal(FiftyFourSteps, transport.Executed.Where(static id => id.Contains("54-", StringComparison.Ordinal)));
        Assert.Equal([notMatched], FiftyFourSteps.Where(id => Matched(record, id).Contains(false)));
        Assert.Equal(("true", "3", "true", fields, equalsControl), (Observed(record, "p54-export-other-layout", "data_file_exists_after"),
            Observed(record, "p54-export-other-layout", "data_file_content_lines"), Observed(record, "p54-export-other-layout", "data_file_written_by_step"),
            Observed(record, "p54-export-other-layout", "data_file_fields"), Observed(record, "p54-export-other-layout", "data_file_equals_control")));
        Assert.Null(Observed(record, "p54-export-frame-layout", "data_file_equals_control"));
        Assert.Equal(("second", rotatedFrame), (Observed(record, "c54-reimport-other-layout-frame-1", "frame_is"),
            Observed(record, "c54-reimport-other-layout-frame-1", "frame_rotation")));
        Assert.Equal(5, console.Checkpoints.Count);

        // The harness's positions file went in as written, with the other layout, and its
        // frames came back where they were sent, unturned as a file of positions leaves them.
        var positions = world.Imports.Single(static import => import.FrameSet == "FS54H");
        Assert.Equal(1, positions.Layout);
        Assert.Equal(HarnessPositionLines, positions.Lines);
        Assert.Equal(("second", "as-expected"), (Observed(record, "c54-import-harness-other-frame-1", "frame_is"),
            Observed(record, "c54-import-harness-other-frame-1", "frame_data")));
        Assert.Equal(["FS54", "FS54R", "FS54H", "FS54Q"], world.Imports.Select(static import => import.FrameSet));
    }

    // Three lines that are not frames are not an exported frame set, whatever their count; and
    // a file like that is not read back as one.
    [Fact]
    public async Task AnExportOfLinesThatAreNotFramesIsNotRecordedAsTheKnownFrames()
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var world = new World { Export = static _ => "garbage" };
        var (record, _, _) = await Run(plan, world);

        Assert.True(record.Completed);
        Assert.Equal(("true", "3", "not-as-expected"), (Observed(record, "p54-export-frame-layout", "data_file_written_by_step"),
            Observed(record, "p54-export-frame-layout", "data_file_content_lines"), Observed(record, "p54-export-frame-layout", "data_file_fields")));
        Assert.Equal([false], Matched(record, "p54-export-frame-layout"));
        Assert.Equal([true, false], Matched(record, "p54-export-other-layout"));
        Assert.Equal([false], Matched(record, "p54-reimport-frame-layout"));
        Assert.Equal(StepClassification.PrerequisiteNotMet, Of(record, "c54-reimport-frame-layout").Classification);
        Assert.Equal(StepClassification.PrerequisiteNotMet, Of(record, "c54-reimport-frame-layout-frame-1").Classification);
    }

    // An export that reports success and writes nothing leaves no file to import: the import is
    // not sent, and that is not an answer about importing.
    [Fact]
    public async Task AnExportThatWroteNoFileLeavesItsImportUnsent()
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var (record, transport, _) = await Run(plan, new World { Export = static layout => layout == 36 ? "writes" : "no-file" });
        string[] unsent = ["p54-reimport-other-layout", "c54-reimport-other-layout", "c54-reimport-other-layout-frame-1", "c54-reimport-other-layout-frame-2"];

        Assert.True(record.Completed);
        Assert.Equal((ProbeOutcomeKind.Succeeded, "false", "false"), (Of(record, "p54-export-other-layout").Outcome!.Kind,
            Observed(record, "p54-export-other-layout", "data_file_exists_after"), Observed(record, "p54-export-other-layout", "data_file_written_by_step")));
        Assert.Equal([false, false], Matched(record, "p54-export-other-layout"));
        AssertNeverSent(record, transport, unsent);
        Assert.Contains("c54-import-harness-other", transport.Executed);
        Assert.Contains("Never sent, because a step they are sent only after did not succeed or did not record what they wait for, " +
            "or the file an earlier step was to produce was not seen written: " + string.Join(", ", unsent.Select(static id => $"`{id}`")) + ".",
            ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
    }

    // The frame set every later step exports must exist and hold its frames, and the control
    // export must have written its file. Anything else stops the run.
    [Theory]
    [InlineData(54, "p54-import-harness-frames", "mp-failed", ProbeSession.UnexpectedDispositionStop, "c54-harness-frames")]
    [InlineData(54, "p54-import-harness-frames", "code-4", ProbeSession.RequirementStop, "c54-harness-frames")]
    [InlineData(54, "c54-harness-frames", "mp-failed", ProbeSession.UnexpectedDispositionStop, "p54-export-frame-layout")]
    [InlineData(54, "c54-harness-frames", "two-frames", ProbeSession.RequirementStop, "p54-export-frame-layout")]
    [InlineData(54, "p54-export-frame-layout", "mp-failed", ProbeSession.UnexpectedDispositionStop, "p54-export-other-layout")]
    [InlineData(54, "p54-export-frame-layout", "no-file", ProbeSession.RequirementStop, "p54-export-other-layout")]
    [InlineData(55, "p55-import-harness-frames", "mp-failed", ProbeSession.UnexpectedDispositionStop, "c55-harness-frames")]
    [InlineData(55, "c55-harness-frames", "two-frames", ProbeSession.RequirementStop, "p55-export-36")]
    public async Task TheHarnessFrameSetMustHoldItsFramesOrTheRunStops(int probe, string id, string reply, string reason, string next)
    {
        var plan = Select(ProbePhase.PublicApi, probe);
        var world = new World
        {
            FramesOfLines = lines => reply == "two-frames" ? 2 : lines,
            Export = layout => reply == "no-file" && layout == 36 ? "no-file" : "writes"
        };
        if (reply is "mp-failed" or "code-4")
        {
            world.Replies[id] = reply == "mp-failed"
                ? TestSupport.Outcome(ProbeOutcomeKind.MpFailed)
                : TestSupport.Outcome(ProbeOutcomeKind.Succeeded) with { MpResultCode = 4 };
        }

        var (record, transport, _) = await Run(plan, world);

        Assert.Equal((reason, id), (record.StopReason, record.StoppedAt));
        Assert.Equal(id, transport.Executed[^1]);
        Assert.DoesNotContain(next, transport.Executed);
        Assert.Equal(StepClassification.NotRun, Of(record, next).Classification);
    }

    [Fact]
    public async Task AFrameSetDirectoryTheHarnessDidNotCreateStopsTheRunBeforeTheStepIsSent()
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var directory = Assert.Single(FileAreas(plan));

        // The directory exists before the run, so it is not the harness's own.
        Directory.CreateDirectory(directory);
        var (record, transport, _) = await Run(plan, new World());

        Assert.Equal((ProbeSession.DataFileStop, "p54-import-harness-frames"), (record.StopReason, record.StoppedAt));
        Assert.Equal((StepClassification.Refused, ProbeSession.DataFileStop),
            (Of(record, "p54-import-harness-frames").Classification, Of(record, "p54-import-harness-frames").Outcome!.DiagnosticCode));
        Assert.DoesNotContain(transport.Executed, static id => id.Contains("54-", StringComparison.Ordinal));
    }

    [Fact]
    public void ProbeFiftyFiveNamesEveryLayoutOnceWithAFileAndAFrameSetOfItsOwn()
    {
        var plan = Select(ProbePhase.PublicApi, 55);
        var steps = plan.Steps.Where(static step => step.Probe == "55").ToList();
        var numbers = SweepOrder.Select(static layout => layout.ToString("00", CultureInfo.InvariantCulture)).ToList();

        Assert.Equal(44, SweepOrder.Distinct().Count());
        Assert.Equal(
        [
            "p55-import-harness-frames", "c55-harness-frames", "c55-harness-frame-1", "c55-harness-frame-2",
            .. numbers.SelectMany(static number => new[]
            {
                $"p55-export-{number}", $"p55-import-{number}", $"c55-count-{number}", $"c55-frame-1-{number}", $"c55-frame-2-{number}"
            })
        ], steps.Select(static step => step.Id));
        Assert.Equal(4 + (44 * 5), steps.Count);
        Assert.All(steps, static step => Assert.Equal(OperatorCheckpoint.None, step.Checkpoints));

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var frameSets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layout in SweepOrder)
        {
            var number = layout.ToString("00", CultureInfo.InvariantCulture);
            var export = Step(plan, $"p55-export-{number}");
            var import = Step(plan, $"p55-import-{number}");
            var count = Step(plan, $"c55-count-{number}");
            ProbeStep[] reads = [Step(plan, $"c55-frame-1-{number}"), Step(plan, $"c55-frame-2-{number}")];
            var exported = (Api.ExportAsciiFrameSetRequest)export.Request;
            var imported = (Api.ImportAsciiPredefinedFrameSetFormatsRequest)import.Request;

            // The file a layout's import reads is the one that layout's own export wrote.
            Assert.Equal((layout, layout), ((int)exported.FileFormat, (int)imported.FileFormat));
            Assert.Equal("FS55", exported.FrameSetContainer.ObjectName);
            Assert.Equal(exported.AsciiFilePath.Path, imported.AsciiFilePath.Path);
            Assert.True(files.Add(exported.AsciiFilePath.Path));
            Assert.True(frameSets.Add(imported.FrameSetContainerName.ObjectName));
            Assert.Equal(imported.FrameSetContainerName.ObjectName, ((Api.GetNumberOfFramesInFrameSetRequest)count.Request).FrameSetContainer.ObjectName);
            Assert.Equal((ProbeDataFileRole.AbsentBefore, ProbeDataFileRole.ProducedEarlier), (export.DataFile!.Role, import.DataFile!.Role));
            Assert.Equal(layout != 36, export.DataFile.ComparesWithControl);
            Assert.Equal([export.Id], import.OnlyAfterSuccessOf);
            Assert.Equal([import.Id], count.OnlyAfterSuccessOf);
            Assert.All(new[] { export, import }, static step => Assert.Equal(ProbeOutcomes.AnyDeterminateSdkOutcome, step.Acceptable));
            Assert.Contains(FrameLayoutNumbers.Contains(layout) ? "(a frame layout)" : "(not a frame layout)", export.Purpose, StringComparison.Ordinal);

            // The two layouts whose form the harness knows on its own have their fields compared.
            string[] hypotheses = layout is 36 or 1 ? ["data_file_written_by_step", "data_file_fields"] : ["data_file_written_by_step"];
            Assert.Equal(layout is 36 or 1, export.DataFile.ChecksFields);
            Assert.Equal(hypotheses, export.Hypotheses.Select(static hypothesis => hypothesis.ObservationKey));

            // Two frames of the imported frame set are read, only after its count was three and
            // both reads of the harness's own frame set gave the known frames.
            Assert.Equal([1, 2], reads.Select(static read => ((Api.GetTransformForIthFrameInFrameSetRequest)read.Request).FrameSetIndex));
            Assert.Equal([count.Id], reads[0].OnlyAfterSuccessOf);
            Assert.Equal([count.Id, reads[0].Id], reads[1].OnlyAfterSuccessOf);
            Assert.All(reads, read =>
            {
                Assert.Equal(imported.FrameSetContainerName.ObjectName, ((Api.GetTransformForIthFrameInFrameSetRequest)read.Request).FrameSet.ObjectName);
                Assert.Equal(
                [
                    new RequiredObservation(count.Id, "frame_count", "3"),
                    new RequiredObservation("c55-harness-frame-2", "control_pair_verified", "true")
                ], read.OnlyAfterObservation);
            });
        }

        // No step reads a file with another layout than the one that wrote it.
        Assert.Equal(44, frameSets.Count);
        Assert.DoesNotContain("FS55", frameSets);
        Assert.DoesNotContain(steps, static step => step.Id.Contains("frames-as", StringComparison.Ordinal));
    }

    // The counts: exports sent, imports sent, frame counts read, and frames read.
    [Theory]
    [InlineData("frame-layouts-only", 44, 8, 8, 16)]
    [InlineData("other-layouts-write-nothing", 44, 8, 8, 16)]
    [InlineData("every-layout-works", 44, 44, 44, 88)]
    [InlineData("other-layouts-export-only", 44, 44, 8, 16)]
    [InlineData("control-export-fails", 44, 43, 43, 86)]
    public async Task ProbeFiftyFiveImportsOnlyWhatAnExportWroteAndReadsOnlyWhatWasImported(
        string behaviour, int exports, int imports, int counts, int reads)
    {
        var plan = Select(ProbePhase.PublicApi, 55);
        static bool Frame(int layout) => layout is >= 36 and <= 43;
        var world = behaviour switch
        {
            "frame-layouts-only" => World.FrameLayoutsOnly(),
            "other-layouts-write-nothing" => new World { Export = static layout => Frame(layout) ? "writes" : "no-file" },
            "other-layouts-export-only" => new World { ImportWorks = Frame },
            "control-export-fails" => new World { Export = static layout => layout == 36 ? "mp-failed" : "writes" },
            _ => new World()
        };
        var (record, transport, console) = await Run(plan, world);
        int Sent(string prefix) => transport.Executed.Count(id => id.StartsWith(prefix, StringComparison.Ordinal));

        Assert.True(record.Completed);
        Assert.Empty(console.Checkpoints);
        Assert.Empty(world.ReadsOfMissingObjects);
        Assert.Equal((exports, imports, counts, reads, 2), (Sent("p55-export-"), Sent("p55-import-") - Sent("p55-import-harness-frames"),
            Sent("c55-count-"), Sent("c55-frame-"), Sent("c55-harness-frame-")));
        Assert.Equal((44 - imports) + (44 - counts) + (88 - reads),
            record.Steps.Count(static step => step.Classification == StepClassification.PrerequisiteNotMet));

        // Every import read a file in the layout that wrote it, into that layout's own frame set.
        Assert.All(world.Imports.Skip(1), static import =>
            Assert.Equal("FS55I" + import.Layout.ToString("00", CultureInfo.InvariantCulture), import.FrameSet));
        if (behaviour == "control-export-fails")
        {
            // A control export that failed is no control: nothing is attributed to it, none of
            // its hypotheses is evaluated, it is never imported, and no other export is
            // compared with it.
            Assert.Equal("not-attributed", Observed(record, "p55-export-36", "data_file_written_by_step"));
            Assert.Empty(Matched(record, "p55-export-36"));
            AssertNeverSent(record, transport, "p55-import-36", "c55-count-36", "c55-frame-1-36", "c55-frame-2-36");
            Assert.Equal([true], Matched(record, "p55-import-37"));
            Assert.Equal("no-control", Observed(record, "p55-export-37", "data_file_equals_control"));
            return;
        }

        // Every frame layout answered in full: the export, the import, the count and both frames.
        foreach (var layout in FrameLayoutNumbers)
        {
            Assert.All(Matched(record, $"p55-export-{layout}"), Assert.True);
            Assert.Equal([true], Matched(record, $"p55-import-{layout}"));
            Assert.Equal("3", Observed(record, $"c55-count-{layout}", "frame_count"));
            Assert.Equal(layout == 36 ? null : "false", Observed(record, $"p55-export-{layout}", "data_file_equals_control"));
            Assert.Equal([true, true], Matched(record, $"c55-frame-1-{layout}"));
            Assert.Equal([true, true], Matched(record, $"c55-frame-2-{layout}"));
        }

        Assert.Equal(("true", "as-expected"), (Observed(record, "p55-export-36", "data_file_written_by_step"), Observed(record, "p55-export-36", "data_file_fields")));

        // The first other layout shows the behaviour. An export that failed evaluates nothing.
        List<bool> firstOther = behaviour switch
        {
            "frame-layouts-only" => [],
            "other-layouts-write-nothing" => [false, false],
            _ => [true, true]
        };
        Assert.Equal(firstOther, Matched(record, "p55-export-01"));
        Assert.Equal(behaviour == "every-layout-works" ? StepClassification.Observed : StepClassification.PrerequisiteNotMet,
            Of(record, "c55-count-44").Classification);
        if (behaviour == "every-layout-works")
        {
            // A layout of positions only gives the positions back and the rotated frame
            // unturned: the count is three, and the rotation hypothesis still does not match.
            Assert.Equal(("3", "second", "identity-instead"), (Observed(record, "c55-count-44", "frame_count"),
                Observed(record, "c55-frame-1-44", "frame_is"), Observed(record, "c55-frame-1-44", "frame_rotation")));
            Assert.Equal([true, false], Matched(record, "c55-frame-1-44"));
            Assert.Equal([true, true], Matched(record, "c55-frame-2-44"));
        }

        if (behaviour == "other-layouts-export-only")
        {
            Assert.Equal((ProbeOutcomeKind.MpFailed, StepClassification.Observed), (Of(record, "p55-import-01").Outcome!.Kind, Of(record, "p55-import-01").Classification));
            Assert.Equal([false], Matched(record, "p55-import-01"));
        }
    }

    [Fact]
    public void ThePlanRefusesAFrameSetFileThatIsNotTheHarnessesOwnOrIsNotHeldBack()
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var steps = plan.Steps.ToList();
        ProbePlan.Validate(ProbePhase.PublicApi, steps);
        var area = Step(plan, "p54-export-frame-layout").DataFile!.Area;
        var export = Step(plan, "p54-export-frame-layout");
        var bootstrap = Step(plan, "p54-import-harness-frames");
        var reimport = Step(plan, "p54-reimport-frame-layout");
        string Refused(string id, Func<ProbeStep, ProbeStep> change) => Assert.Throws<InvalidOperationException>(() =>
            ProbePlan.Validate(ProbePhase.PublicApi, [.. steps.Select(step => step.Id == id ? change(step) : step)])).Message;

        // A frame-set request has a harness file, and the file is the one the request names, in
        // the harness's directory.
        Assert.Contains("without a harness file", Refused(export.Id, static step => step with { DataFile = null }), StringComparison.Ordinal);
        Assert.Contains("has a harness file its request cannot name",
            Refused("c54-harness-frames", step => step with { DataFile = bootstrap.DataFile }), StringComparison.Ordinal);
        Assert.Contains("does not name", Refused(export.Id, static step => step with
        {
            DataFile = ProbeDataFile.AbsentBefore(ProbeFileArea.CreateForFrameSets(), "p54-export-frame-layout.txt")
        }), StringComparison.Ordinal);

        // An export never names a file that may exist; an import never names one that does not.
        Assert.Contains("exports to a file that may exist", Refused(export.Id, step => step with
        {
            DataFile = ProbeDataFile.HarnessWritten(area, Path.GetFileName(export.DataFile!.Path), ["x"])
        }), StringComparison.Ordinal);
        Assert.Contains("imports a file that does not", Refused(bootstrap.Id, step => step with
        {
            DataFile = ProbeDataFile.AbsentBefore(area, Path.GetFileName(bootstrap.DataFile!.Path))
        }), StringComparison.Ordinal);

        // An import of an export is held back until that export succeeded, and names an export of the plan.
        Assert.Contains("is not held back until that export succeeded",
            Refused(reimport.Id, static step => step with { OnlyAfterSuccessOf = [] }), StringComparison.Ordinal);
        var never = ProbeDataFile.AbsentBefore(area, "never-exported.txt");
        var request = ((Api.ImportAsciiPredefinedFrameSetFormatsRequest)reimport.Request).Clone();
        request.AsciiFilePath.Path = never.Path;
        Assert.Contains("imports a file that no earlier export step names",
            Refused(reimport.Id, step => step with { Request = request, DataFile = ProbeDataFile.ProducedBy(never) }), StringComparison.Ordinal);

        // Two steps never write one file.
        var again = Assert.Throws<InvalidOperationException>(() => ProbePlan.Validate(ProbePhase.PublicApi,
            [.. steps, export with { Id = "p54-export-again" }]));
        Assert.Contains("names a frame-set file another step writes", again.Message, StringComparison.Ordinal);

        // A step held back on another step names it as a prerequisite, and is a probe or check step.
        Assert.Contains("is sent only after a step that is not one of its prerequisites",
            Refused(reimport.Id, static step => step with { Prerequisites = ["c54-harness-frames"] }), StringComparison.Ordinal);
        var setup = steps.Where(static step => step.Kind == ProbeStepKind.Setup).Take(2).ToList();
        Assert.Contains("or is a guard or setup step", Refused(setup[1].Id, step => step with
        {
            Prerequisites = [.. step.Prerequisites, setup[0].Id],
            OnlyAfterSuccessOf = [setup[0].Id]
        }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoFrameSetPathOrContentReachesADryRunOrARecord()
    {
        var plan = Select(ProbePhase.PublicApi, 54, 55);
        var directory = Assert.Single(FileAreas(plan));
        var dryRun = plan.RenderDryRun();
        var dryRecord = ProbeRecorder.ToJson(ProbeSession.DryRun(plan, Clock));

        // Planning creates nothing.
        Assert.False(Directory.Exists(directory));
        var (record, _, _) = await Run(plan, new World());
        Assert.True(record.Completed);
        Assert.False(Directory.Exists(directory));

        foreach (var text in new[] { dryRun, dryRecord, ProbeRecorder.ToJson(record), ProbeRecorder.ToMarkdown(record) })
        {
            Assert.DoesNotContain(ProbeFileArea.FrameSetDirectoryPrefix, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.GetFileName(directory), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(".txt", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("FS54", text, StringComparison.Ordinal);
            Assert.DoesNotContain("FS55", text, StringComparison.Ordinal);
            Assert.DoesNotContain("10.0 20.0", text, StringComparison.Ordinal);
            Assert.DoesNotContain("10.000000", text, StringComparison.Ordinal);
            Assert.DoesNotContain("90.000000", text, StringComparison.Ordinal);
            Assert.DoesNotContain(TestSupport.Sentinel, text, StringComparison.Ordinal);
        }

        Assert.Contains("FRAME-SET FILE: the harness writes the file, right before the step", dryRun, StringComparison.Ordinal);
        Assert.Contains("FRAME-SET FILE: the file does not exist", dryRun, StringComparison.Ordinal);
        Assert.Contains("FRAME-SET FILE: the file an earlier export step of this run names; sent only when that step was seen to write it " +
            "and it is still that file (same presence, size and SHA-256, compared in memory); a file that changed stops the run", dryRun, StringComparison.Ordinal);
        Assert.Contains(", whether the step wrote it, whether its fields are the known frames', and whether it equals the control export; a file over",
            dryRun, StringComparison.Ordinal);
        Assert.Contains("is not read, hashed or imported; never the path, content or hash", dryRun, StringComparison.Ordinal);
        Assert.Contains("recorded frame_count = 3; otherwise never sent and recorded as prerequisite-not-met", dryRun, StringComparison.Ordinal);
        Assert.Contains("prints that folder's exact name when it ends. Only that one folder is the run's to delete afterwards, never by a wildcard.",
            dryRun, StringComparison.Ordinal);
    }

    // Unknown outcomes and the record

    [Theory]
    [InlineData("worker", 51, "p51-copy-signed-y")]
    [InlineData("worker", 51, "p51-copy-unsigned-x")]
    [InlineData("worker", 51, "p51-radial-unsigned-z")]
    [InlineData("worker", 53, "p53-objects-omit-clear")]
    [InlineData("worker", 53, "p53-relationships-omit-clear")]
    [InlineData("worker", 53, "p53-objects-empty-clear")]
    [InlineData("worker", 53, "p53-relationships-empty-clear")]
    [InlineData("public-api", 52, "p52-zyz-first")]
    [InlineData("public-api", 54, "p54-export-other-layout")]
    [InlineData("public-api", 54, "p54-reimport-other-layout")]
    [InlineData("public-api", 54, "c54-reimport-frame-layout-frame-1")]
    [InlineData("public-api", 55, "p55-export-01")]
    [InlineData("public-api", 55, "p55-import-37")]
    [InlineData("public-api", 55, "c55-frame-2-01")]
    public async Task AnUnknownOutcomeOfASessionSixStepStopsTheRunAndIsNeverReplayed(string phase, int probe, string id)
    {
        foreach (var unknown in new[]
        {
            ProbeOutcome.Unknown("fake", "fake-outcome-unknown"), TestSupport.Outcome(ProbeOutcomeKind.ExecuteStepRejected),
            TestSupport.Outcome(ProbeOutcomeKind.MpResultUnavailable)
        })
        {
            var plan = Select(phase == "worker" ? ProbePhase.Worker : ProbePhase.PublicApi, probe);
            var world = new World();
            world.Replies[id] = unknown;
            var (record, transport, _) = await Run(plan, world);
            var position = record.Steps.ToList().FindIndex(step => step.Step.Id == id);

            Assert.True(unknown.CompletionUnknown);
            Assert.Equal((ProbeSession.UnknownOutcomeStop, id), (record.StopReason, record.StoppedAt));
            Assert.False(record.Completed);
            Assert.Single(transport.Executed, sent => sent == id);
            Assert.Equal(id, transport.Executed[^1]);
            Assert.Equal(StepClassification.Unexpected, Of(record, id).Classification);
            Assert.All(record.Steps.Skip(position + 1), static step => Assert.Equal(StepClassification.NotRun, step.Classification));
            Assert.NotEmpty(record.Steps.Skip(position + 1));
        }
    }

    [Fact]
    public async Task TheRecordStatesTheSessionSixFields()
    {
        var worker = Select(ProbePhase.Worker, 51, 53);
        var (workerRecord, _, _) = await Run(worker, World.OnlyUnsignedAxesWork());
        var workerJson = ProbeRecorder.ToJson(workerRecord);
        var workerMarkdown = ProbeRecorder.ToMarkdown(workerRecord);
        using var workerDocument = JsonDocument.Parse(workerJson);
        var steps = workerDocument.RootElement.GetProperty("steps").EnumerateArray().ToDictionary(static step => step.GetProperty("id").GetString()!);

        Assert.True(workerRecord.Completed);
        Assert.Equal(8, ProbeRecorder.SchemaVersion);
        Assert.Equal(8, workerDocument.RootElement.GetProperty("schema_version").GetInt32());

        // A read that was never sent: its classification, what it waited for, and no outcome.
        var unsent = steps["c51-copy-signed-x"];
        Assert.Equal(("prerequisite-not-met", JsonValueKind.Null), (unsent.GetProperty("classification").GetString(), unsent.GetProperty("outcome").ValueKind));
        Assert.Equal(["p51-copy-signed-x"], unsent.GetProperty("only_after_success_of").EnumerateArray().Select(static id => id.GetString()));
        Assert.Empty(steps["p51-copy-signed-x"].GetProperty("only_after_success_of").EnumerateArray());
        Assert.Contains("| `c51-copy-signed-x` |", workerMarkdown, StringComparison.Ordinal);
        Assert.Contains("Not run: a step it is sent only after did not succeed or did not record what it waits for, " +
            "or the file an earlier step was to produce was not seen written; not sent and not a pass.", workerMarkdown, StringComparison.Ordinal);
        Assert.Contains("That is not a pass, and it is not an answer to the step's own question.", workerMarkdown, StringComparison.Ordinal);

        // Each pair's varied step is recorded with the family the target does not ship, and its control as shipped.
        var copySent = Other(ShippedFamily(worker, "copy"));
        var radialSent = Other(ShippedFamily(worker, "radial"));
        Assert.Contains($"`Axis to reverse` {Word(copySent)} axis name", workerMarkdown, StringComparison.Ordinal);
        Assert.Equal($"{Word(radialSent)}-axis-name", steps[$"p51-radial-{Word(radialSent)}-z"].GetProperty("variant").GetProperty("kind").GetString());
        Assert.Equal("shipped", steps[$"p51-radial-{Word(Other(radialSent))}-z"].GetProperty("variant").GetProperty("kind").GetString());
        Assert.Equal("shipped", steps[$"p51-copy-{Word(Other(copySent))}-x"].GetProperty("variant").GetProperty("kind").GetString());

        // Probe 53: the answer each control requires, what the operator reported, and what the
        // step that skips the list setter did between the report before it and the report after
        // it. That step is recorded as shipped, and the list setter with no items as the variation.
        Assert.Equal("highlights-1-first", steps["p53-objects-highlight-first"].GetProperty("required_operator_detail").GetString());
        Assert.Equal("highlights-2", steps["p53-objects-highlight-second"].GetProperty("required_operator_detail").GetString());
        Assert.Equal(JsonValueKind.Null, steps["p53-objects-omit-clear"].GetProperty("required_operator_detail").ValueKind);
        Assert.Equal("shipped", steps["p53-objects-omit-clear"].GetProperty("variant").GetProperty("kind").GetString());
        Assert.Equal(("empty-list-argument", ProbeCatalog.HighlightObjectsListLabel), (steps["p53-objects-empty-clear"].GetProperty("variant").GetProperty("kind").GetString(),
            steps["p53-objects-empty-clear"].GetProperty("variant").GetProperty("argument").GetString()));
        Assert.Contains($"`{ProbeCatalog.HighlightRelationshipsListLabel}` empty list", workerMarkdown, StringComparison.Ordinal);
        var omitted = steps["p53-objects-omit-clear"].GetProperty("outcome").GetProperty("observations");
        Assert.Equal(("0", "2", "cleared-all-shown"), (omitted.GetProperty(OperatorObservationText.HighlightCountKey).GetString(),
            omitted.GetProperty(HighlightEffect.BeforeKey).GetString(), omitted.GetProperty(HighlightEffect.EffectKey).GetString()));
        Assert.Equal("none highlights-0", Assert.Single(steps["p53-objects-omit-clear"].GetProperty("operator_observations").EnumerateArray())
            .GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, steps["p53-objects-omit-clear"].GetProperty("data_file").ValueKind);
        Assert.Equal((false, true), (steps["p53-objects-highlight-first"].GetProperty("derives_flags").GetBoolean(),
            steps["p53-objects-omit-clear"].GetProperty("derives_flags").GetBoolean()));

        // Probe 54: each file's role, never its name.
        var publicPlan = Select(ProbePhase.PublicApi, 52, 54);
        var (publicRecord, _, _) = await Run(publicPlan, World.FrameLayoutsOnly());
        var publicJson = ProbeRecorder.ToJson(publicRecord);
        using var publicDocument = JsonDocument.Parse(publicJson);
        var publicSteps = publicDocument.RootElement.GetProperty("steps").EnumerateArray().ToDictionary(static step => step.GetProperty("id").GetString()!);
        (string?, bool, bool) File(string id) => (publicSteps[id].GetProperty("data_file").GetProperty("role").GetString(),
            publicSteps[id].GetProperty("data_file").GetProperty("compares_with_control").GetBoolean(),
            publicSteps[id].GetProperty("data_file").GetProperty("checks_fields").GetBoolean());

        Assert.True(publicRecord.Completed);
        Assert.Equal(("harness-written", false, false), File("p54-import-harness-frames"));
        Assert.Equal(("absent-before", false, true), File("p54-export-frame-layout"));
        Assert.Equal(("absent-before", true, true), File("p54-export-other-layout"));
        Assert.Equal(("produced-earlier", false, false), File("p54-reimport-frame-layout"));
        Assert.Equal(JsonValueKind.Null, publicSteps["c54-harness-frames"].GetProperty("data_file").ValueKind);
        Assert.Equal("prerequisite-not-met", publicSteps["p54-reimport-other-layout"].GetProperty("classification").GetString());

        // A frame read: what it waited for, and flags only for what it read.
        var read = publicSteps["c54-reimport-frame-layout-frame-1"];
        Assert.Equal(
        [
            "c54-reimport-frame-layout frame_count 3", "c54-harness-frame-2 control_pair_verified true"
        ], read.GetProperty("only_after_observation").EnumerateArray().Select(static needed =>
            $"{needed.GetProperty("step").GetString()} {needed.GetProperty("key").GetString()} {needed.GetProperty("value").GetString()}"));
        Assert.Equal(["frame_data", "frame_is", "frame_position", "frame_position_known", "frame_readable", "frame_reading", "frame_rotation"],
            read.GetProperty("outcome").GetProperty("observations").EnumerateObject().Select(static flag => flag.Name)
                .Where(static name => name.StartsWith("frame_", StringComparison.Ordinal)));
        Assert.Empty(publicSteps["p54-export-other-layout"].GetProperty("only_after_observation").EnumerateArray());
        Assert.Equal("repeats-first", (await Run(Select(ProbePhase.PublicApi, 52), new World { Euler = "repeats-first" })).Record.Steps
            .Single(static step => step.Step.Id == "p52-zxz-first").Outcome!.Observations["second_rz_retrieval"]);
        Assert.DoesNotContain(TestSupport.Sentinel, workerJson + workerMarkdown + publicJson + ProbeRecorder.ToMarkdown(publicRecord), StringComparison.Ordinal);
    }

    // What the dry run, the console and the record print for probes 51 to 57 names no harness
    // object and no request value; the runbook holds those.
    [Fact]
    public void NoSessionSixTextNamesAHarnessObjectOrARequestValue()
    {
        var names = typeof(FixtureNames).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Concat(typeof(SessionSixNames).GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(static field => field.IsLiteral).Select(static field => (string)field.GetRawConstantValue()!)
            .Concat([SessionSixNames.SignedCopy(string.Empty), SessionSixNames.UnsignedCopy(string.Empty), SessionSixNames.SignedRadialGroup(string.Empty),
                SessionSixNames.UnsignedRadialGroup(string.Empty), SessionSixNames.SweepImportedFrameSet(string.Empty), "R56"])
            .ToList();
        var steps = new[] { ProbePhase.PublicApi, ProbePhase.Worker }
            .SelectMany(static phase => ProbeCatalog.Create(phase, TestSupport.SentinelManifest(), InteractionModeSettings.Placeholder))
            .Where(static step => IsSessionSix(step) || step.PreparesProbes.Contains("51")).ToList();

        Assert.Contains("B277", names);
        Assert.Contains("F51", names);
        Assert.Contains("FS55I", names);
        Assert.Equal(SessionSixProbes.Select(static probe => $"{probe}"), steps.Select(static step => step.Probe).Where(static probe => probe != "setup")
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        foreach (var step in steps)
        {
            Assert.DoesNotMatch("[0-9]", step.Purpose);
            foreach (var text in step.Hypotheses.Select(static hypothesis => hypothesis.Label).Append(step.Purpose).Append(step.Requirement?.Description ?? string.Empty))
            {
                Assert.DoesNotMatch("(^|\\s)[+-][XYZ]\\b", text);
                Assert.DoesNotMatch("\\b[XYZ] Axis", text);
                Assert.All(names, name => Assert.DoesNotContain(name, text, StringComparison.Ordinal));
            }
        }
    }

    // Runbook

    private static string RunbookSection()
    {
        var runbook = File.ReadAllText(Path.Combine(TestSupport.TargetRoot(), "docs", "testing", "licensed-probe-session.md"));
        var start = runbook.IndexOf("## Licensed session 6 (#573)", StringComparison.Ordinal);
        var end = runbook.IndexOf("## Recording\n", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "The runbook has no Licensed session 6 section.");
        return runbook[start..end];
    }

    private static readonly (string Name, ProbePhase Phase, int[] Probes)[] RunbookRuns =
    [
        ("S6-P1", ProbePhase.PublicApi, [52, 54]), ("S6-W1", ProbePhase.Worker, [51, 53]),
        ("S6-W2", ProbePhase.Worker, [56]), ("S6-P2", ProbePhase.PublicApi, [55]),
        ("S6-P3", ProbePhase.PublicApi, [57])
    ];

    [Fact]
    public void TheRunbooksSessionSixCommandsMatchTheirSelectionsAndTheSignedTrialIsDryRunOnly()
    {
        var section = RunbookSection();
        var lines = section.Split('\n');
        ProbeOptions Command(string run)
        {
            var start = section.IndexOf("```powershell\n", section.IndexOf(run + "'s harness command", StringComparison.Ordinal), StringComparison.Ordinal) +
                "```powershell\n".Length;
            return ParseRunbookCommand(section[start..section.IndexOf("```", start, StringComparison.Ordinal)].Replace(" `\n", " ", StringComparison.Ordinal));
        }

        static string Selection(int[] probes) => string.Join(' ', probes);
        static string PhaseName(ProbePhase phase) => phase == ProbePhase.PublicApi ? "public-api" : "worker";

        // The dry runs to check before the session are exactly the five selections the runs use.
        var dryRuns = lines.Where(static line => line.TrimStart().StartsWith("& $probe", StringComparison.Ordinal) && line.Contains("--dry-run", StringComparison.Ordinal))
            .Select(ParseRunbookCommand).ToList();
        Assert.Equal(RunbookRuns.Select(static run => (run.Phase, true, Selection(run.Probes))),
            dryRuns.Select(static options => (options.Phase, options.DryRun, string.Join(' ', options.SelectedProbes))));

        var firstPublic = Select(ProbePhase.PublicApi, 52, 54);
        foreach (var (name, phase, probes) in RunbookRuns)
        {
            // Keep the historical command traceable, but never permit its signed radial trial.
            var historical = name == "S6-W1";
            if (historical)
            {
                Assert.Contains("S6-W1's harness command (historical only)", section, StringComparison.Ordinal);
                var refusal = Assert.Throws<ProbeUsageException>(() => Command(name));
                Assert.Contains("signed radial", refusal.Message, StringComparison.Ordinal);
            }

            var options = historical ? Assert.Single(dryRuns, run => run.SelectedProbes.Contains(51)) : Command(name);
            Assert.Equal((phase, historical, Selection(probes)), (options.Phase, options.DryRun, string.Join(' ', options.SelectedProbes)));
            var plan = ProbePlan.Create(options.Phase, TestSupport.SentinelManifest(), [], options.InteractionMode, options.SelectedProbes);
            var row = Assert.Single(lines, line => line.StartsWith("| " + name + " |", StringComparison.Ordinal));

            // The table states the plan's own step count and selection.
            Assert.Contains(" | " + plan.Steps.Count.ToString(CultureInfo.InvariantCulture) + " | ", row, StringComparison.Ordinal);
            Assert.Contains("`--phase " + PhaseName(phase) + " --probe " + string.Join(" --probe ", probes) + "`", row, StringComparison.Ordinal);
            Assert.Empty(plan.MissingFixtures);
            if (phase == ProbePhase.Worker)
            {
                Assert.Contains("| no server |", row, StringComparison.Ordinal);
                continue;
            }

            // The server arguments in the table are the ones the public dry runs print.
            Assert.Equal(TimeSpan.FromSeconds(150), options.StepTimeout);
            Assert.Null(options.RestoreSaInteractionMode);
            if (name == "S6-P3")
            {
                // This isolated run admits just its selector beyond the standard profile.
                Assert.Equal(
                    ["--Briosa:Security:Operations:Profile=standard",
                     "--Briosa:Security:Operations:Overrides:construction_operations:make_collection_object_name_runtime_select=allow"],
                    plan.ServerAdmissionArguments);
                Assert.Equal(firstPublic.ServerSettingArguments, plan.ServerSettingArguments);
                Assert.All(plan.ServerAdmissionArguments.Concat(plan.ServerSettingArguments),
                    argument => Assert.Contains("`" + argument + "`", row, StringComparison.Ordinal));
                Assert.Equal(1, row.Split(":Overrides:").Length - 1);
                Assert.All(RunbookRuns.Where(static run => run.Name != "S6-P3"), run => Assert.DoesNotContain(":Overrides:",
                    Assert.Single(lines, line => line.StartsWith("| " + run.Name + " |", StringComparison.Ordinal)), StringComparison.Ordinal));
                continue;
            }

            Assert.Equal(firstPublic.ServerAdmissionArguments.Concat(firstPublic.ServerSettingArguments),
                plan.ServerAdmissionArguments.Concat(plan.ServerSettingArguments));
            if (name == "S6-P1")
            {
                Assert.All(plan.ServerAdmissionArguments.Concat(plan.ServerSettingArguments),
                    argument => Assert.Contains("`" + argument + "`", row, StringComparison.Ordinal));
            }
            else
            {
                Assert.Contains("| as S6-P1 |", row, StringComparison.Ordinal);
            }
        }

        var record = $"probe-session-6-{ProbeTarget.SpatialAnalyzerTarget}-2026-12-13.md";
        Assert.Contains($"(evidence/{record})", section, StringComparison.Ordinal);
        var evidence = File.ReadAllText(Path.Combine(TestSupport.TargetRoot(), "docs", "testing", "evidence", record));
        Assert.StartsWith($"# SA {ProbeTarget.SpatialAnalyzerTarget} licensed probe session 6, 2026-12-13\n",
            evidence, StringComparison.Ordinal);
        Assert.DoesNotContain("**Status: prepared, not run.**", section, StringComparison.Ordinal);

        // Every confirmation flag in the section is this target's own.
        var flags = section.Split(CommandSeparators, StringSplitOptions.RemoveEmptyEntries)
            .Where(static token => token.StartsWith("--confirm-licensed-", StringComparison.Ordinal)).ToList();
        Assert.Equal(RunbookRuns.Length, flags.Count);
        Assert.All(flags, static flag => Assert.Equal(ProbeTarget.ConfirmFlag, flag));
    }

    private static ProbeOptions ParseRunbookCommand(string text)
    {
        foreach (var (placeholder, value) in RunbookPlaceholders)
        {
            text = text.Replace(placeholder, value, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("<", text, StringComparison.Ordinal);
        var arguments = text.Split(CommandSeparators, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(("&", "$probe"), (arguments[0], arguments[1]));
        return ProbeOptions.Parse(arguments[2..]);
    }

    private static readonly char[] CommandSeparators = [' ', '\n'];

    private static readonly (string Placeholder, string Value)[] RunbookPlaceholders =
    [
        ("<manifest>", @"C:\briosa-573\fixtures.json"),
        ("<new folder for S6-P1>", @"C:\briosa-573\p1"),
        ("<new folder for S6-W1>", @"C:\briosa-573\w1"),
        ("<new folder for S6-W2>", @"C:\briosa-573\w2"),
        ("<new folder for S6-P2>", @"C:\briosa-573\p2"),
        ("<new folder for S6-P3>", @"C:\briosa-573\p3"),
        (@"<extracted package>\Briosa.Worker.exe", @"C:\briosa-573\package\Briosa.Worker.exe"),
        ("<sha>", new string('b', 40))
    ];

    // A step's identifier as the runbook writes it: the axis, the decomposition and rotation,
    // the highlight kind and the layout number are written once, as a pattern.
    private static string RunbookForm(string id)
    {
        if (id.StartsWith("p51-copy-", StringComparison.Ordinal) || id.StartsWith("c51-copy-", StringComparison.Ordinal) ||
            id.StartsWith("p51-radial-", StringComparison.Ordinal) || id.StartsWith("c51-radial-", StringComparison.Ordinal))
        {
            return id[..^1] + "<a>";
        }

        if (id.StartsWith("p52-", StringComparison.Ordinal))
        {
            return "p52-<s>-<r>" + (id.EndsWith("-inverse", StringComparison.Ordinal) ? "-inverse" : string.Empty);
        }

        if (id.StartsWith("p53-objects-", StringComparison.Ordinal) || id.StartsWith("p53-relationships-", StringComparison.Ordinal))
        {
            return "p53-<k>-" + id[(id.IndexOf('-', 4) + 1)..];
        }

        // A frame read is written with its read number as a pattern, and probe 55's with its layout too.
        if (id.StartsWith("c55-frame-", StringComparison.Ordinal))
        {
            return "c55-frame-<i>-<nn>";
        }

        if (id.StartsWith("c54-", StringComparison.Ordinal) && id.Contains("-frame-", StringComparison.Ordinal) && char.IsAsciiDigit(id[^1]))
        {
            return id[..^1] + "<i>";
        }

        if (id.StartsWith("c55-harness-frame-", StringComparison.Ordinal))
        {
            return id[..^1] + "<i>";
        }

        return id.StartsWith("p55-export-", StringComparison.Ordinal) || id.StartsWith("c55-count-", StringComparison.Ordinal) ||
            (id.StartsWith("p55-import-", StringComparison.Ordinal) && char.IsAsciiDigit(id[^1]))
            ? id[..^2] + "<nn>"
            : id;
    }

    private static readonly string[] UnansweredRows = ["| 51 |", "| 52 |", "| 53 |", "| 54, 55 |", "| 55 |", "| 56 |", "| 57 |"];

    private static readonly string[] WordsThatAreNotAnswers =
    [
        "`inconclusive`", "`other-value`", "`no-control`", "`invalid-comparison`", "`repeats-first`", "`other`", "`not-evaluated`", "`not-attributed`",
        "`unverified`", "`not-as-expected`", "`not-compared`", "`prerequisite-not-met`"
    ];

    [Fact]
    public void AssociatedDataReadNeedsItsOwnScopeAndNoEarlierProbe()
    {
        var section = RunbookSection();
        var template = File.ReadAllText(Path.Combine(TestSupport.TargetRoot(), "docs", "testing", "evidence", "probe-session-6-template.md"));
        Assert.Contains("S6-W2 can run independently", section, StringComparison.Ordinal);
        var plan = Select(ProbePhase.Worker, 56);
        var setup = plan.Steps.TakeWhile(static step => step.Probe != "56").Count();
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"The {plan.Steps.Count} steps comprise the\n{setup} setup steps"), section, StringComparison.Ordinal);
        Assert.Contains("S6-W2 is independent and may run alone", section, StringComparison.Ordinal);
        Assert.Contains("In the clean state, F1 and F7", section, StringComparison.Ordinal);
        Assert.Contains("The maintainer reviews each earlier record", section, StringComparison.Ordinal);
        Assert.Contains("A shared step with unknown completion", section, StringComparison.Ordinal);
        Assert.Contains("requires a new decision from the maintainer", section, StringComparison.Ordinal);
        Assert.Contains("decision for each shared step with unknown completion", template, StringComparison.Ordinal);
        Assert.DoesNotContain("Each run still needs its own go-ahead", section, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Before each run", section, StringComparison.Ordinal);
        Assert.Contains("G8 replaces D11", section, StringComparison.Ordinal);
        Assert.Contains("date and scope", template, StringComparison.Ordinal);
        Assert.DoesNotContain("agreed on #573", template, StringComparison.Ordinal);
    }

    [Fact]
    public void AssociatedDataCategoriesDoNotProveHowTheSdkWroteAnEmptyList()
    {
        var section = RunbookSection();
        var template = File.ReadAllText(Path.Combine(TestSupport.TargetRoot(), "docs", "testing", "evidence", "probe-session-6-template.md"));
        Assert.Contains("leaves the initial empty array unchanged also yields\n  `retrieved-empty`", section, StringComparison.Ordinal);
        Assert.DoesNotContain("delivered empty", template, StringComparison.Ordinal);
        Assert.Contains("a null result and an unreadable entry", section, StringComparison.Ordinal);
        Assert.Contains("A `value-malformed` result is inconclusive", template, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRunbookNamesEverySessionSixStepItsCheckpointsAndWhatTheProbesCannotAnswer()
    {
        var section = RunbookSection();
        var runbook = File.ReadAllText(Path.Combine(TestSupport.TargetRoot(), "docs", "testing", "licensed-probe-session.md"));
        var worker = Select(ProbePhase.Worker, 51, 53);
        var publicPlan = Select(ProbePhase.PublicApi, 52, 54, 55);
        var readBack = Select(ProbePhase.Worker, 56);
        var singleSelect = Select(ProbePhase.PublicApi, 57);
        var steps = worker.Steps.Concat(publicPlan.Steps).Concat(readBack.Steps).Concat(singleSelect.Steps)
            .Where(static step => IsSessionSix(step) || step.PreparesProbes.Contains("51")).ToList();

        // Every planned step is in the probe table, and every pattern there is a planned step.
        Assert.Equal(31 + 15 + 8 + 18 + 224 + 2 + 2, steps.Count);
        var forms = steps.Select(static step => RunbookForm(step.Id)).Distinct(StringComparer.Ordinal).ToList();
        Assert.Equal(15 + 8 + 2 + 14 + 7 + 2 + 2, forms.Count);
        Assert.All(forms, form => Assert.Contains("`" + form + "`", section, StringComparison.Ordinal));
        Assert.Equal("p51-copy-unsigned-<a>", RunbookForm("p51-copy-unsigned-z"));
        Assert.Equal("p52-<s>-<r>-inverse", RunbookForm("p52-zyz-second-inverse"));
        Assert.Equal("p53-<k>-omit-clear", RunbookForm("p53-relationships-omit-clear"));
        Assert.Equal("c55-frame-<i>-<nn>", RunbookForm("c55-frame-2-44"));
        Assert.Equal("c54-reimport-other-layout-frame-<i>", RunbookForm("c54-reimport-other-layout-frame-1"));
        Assert.Equal("c55-harness-frame-<i>", RunbookForm("c55-harness-frame-2"));
        Assert.Equal("p55-import-<nn>", RunbookForm("p55-import-36"));
        Assert.Equal("p55-import-harness-frames", RunbookForm("p55-import-harness-frames"));

        // Every step with a checkpoint is named in the checkpoint table, and the operator's
        // count words and their rule are written out.
        var checkpoints = Assert.Single(runbook.Split('\n'), static line => line.Contains("| after | #573:", StringComparison.Ordinal));
        Assert.Contains("every probe 53 highlight step", checkpoints, StringComparison.Ordinal);
        Assert.All(steps.Where(static step => step.Probe == "54" && step.Checkpoints != OperatorCheckpoint.None),
            step => Assert.Contains("`" + step.Id + "`", checkpoints, StringComparison.Ordinal));
        Assert.All(steps.Where(static step => step.Checkpoints != OperatorCheckpoint.None), static step => Assert.True(step.Probe is "53" or "54" or "57"));

        // Probe 57's two selections have a checkpoint before and after, in a row of their own.
        var selections = Assert.Single(runbook.Split('\n'), static line => line.Contains("| before and after | #543:", StringComparison.Ordinal));
        Assert.Equal(2, steps.Count(static step => step.Probe == "57"));
        Assert.All(steps.Where(static step => step.Probe == "57"), step =>
        {
            Assert.Equal(OperatorCheckpoint.Before | OperatorCheckpoint.After, step.Checkpoints);
            Assert.Contains("`" + step.Id + "`", selections, StringComparison.Ordinal);
            Assert.DoesNotContain("`" + step.Id + "`", checkpoints, StringComparison.Ordinal);
        });
        Assert.All(OperatorObservationText.HighlightCounts, word => Assert.Contains("`" + word + "`", section, StringComparison.Ordinal));
        Assert.Contains("`" + ProbeSession.OperatorDetailStop + "`", section, StringComparison.Ordinal);
        Assert.Contains("`" + ProbeSession.DataFileStop + "`", section, StringComparison.Ordinal);
        Assert.Contains("`" + ProbeSession.DataFileChangedStop + "`", section, StringComparison.Ordinal);
        Assert.Contains("`" + ProbeSession.UnknownOutcomeStop + "`", section, StringComparison.Ordinal);
        Assert.Contains("`" + ProbeSession.OperatorStopSignalStop + "`", section, StringComparison.Ordinal);
        Assert.Contains("`" + ProbeSession.OperatorStopPendingCode + "`", section, StringComparison.Ordinal);
        Assert.Contains("`prerequisite-not-met`", section, StringComparison.Ordinal);

        // The run's own scratch folder is named by the harness and never matched by a wildcard,
        // and the operator's stop file is named exactly.
        Assert.DoesNotContain(ProbeFileArea.FrameSetDirectoryPrefix + "*", runbook, StringComparison.Ordinal);
        Assert.DoesNotContain("The stop shows that this file form was not accepted", section, StringComparison.Ordinal);
        Assert.Contains("A failed import leaves the format inconclusive", section, StringComparison.Ordinal);
        Assert.Contains("`" + FileOperatorConsole.DirectoryName + "\\" + FileOperatorConsole.OperatorStopFileName + "`", section, StringComparison.Ordinal);

        // Every flag a session 6 step can record is named, so no record holds a word the runbook does not explain.
        Assert.All(
            new[]
            {
                HighlightEffect.BeforeKey, HighlightEffect.EffectKey, HighlightEffect.ReasonKey, "data_file_written_by_step", "data_file_fields",
                "data_file_positions", "data_file_frame_names", "data_file_equals_control", "frame_count", "frame_is", "frame_position_known",
                "frame_position", "frame_rotation", "frame_data", "control_pair_verified", "frame_reading", "convention", "second_rz_retrieval", "matrix_candidate",
                "matrix_second_matches_sent", "complement_candidate", "complement_rule", "complement_agrees_with_matrix"
            },
            key => Assert.Contains("`" + key + "`", section, StringComparison.Ordinal));
        Assert.All(
            new[]
            {
                HighlightEffect.ClearedAllShown, HighlightEffect.ClearedFirstKeptSecond, HighlightEffect.ClearedSecondKeptFirst, HighlightEffect.NoChange,
                "step-did-not-succeed", "before-state-unknown", "no-operator-count", "no-visible-before-state"
            },
            word => Assert.Contains("`" + word + "`", section, StringComparison.Ordinal));

        // Probe 51: which step of a pair is varied depends on what the build ships, so both
        // variation kinds are named, each with what the dry run prints for it.
        Assert.Contains("`unsigned-axis-name`", section, StringComparison.Ordinal);
        Assert.Contains("`signed-axis-name`", section, StringComparison.Ordinal);
        Assert.Contains("`unsigned axis name (shipped: the same axis with a plus sign)`", section, StringComparison.Ordinal);
        Assert.Contains("`signed axis name with a plus sign (shipped: the unsigned name of the same axis)`", section, StringComparison.Ordinal);
        Assert.Contains("(the shipped sequence)", section, StringComparison.Ordinal);

        // What the probes cannot answer is stated for every probe, and the answers that are
        // not answers are named.
        var unanswered = section[section.IndexOf("### Not answered by session 6", StringComparison.Ordinal)..section.IndexOf("### Session 6 fixtures and files", StringComparison.Ordinal)];
        Assert.All(UnansweredRows, row => Assert.Contains(row, unanswered, StringComparison.Ordinal));
        Assert.All(WordsThatAreNotAnswers, word => Assert.Contains(word, section, StringComparison.Ordinal));
        Assert.Contains("This target is observed on its own.", section, StringComparison.Ordinal);
        Assert.Contains(ProbeTarget.SpatialAnalyzerTarget, section, StringComparison.Ordinal);

        // The evidence template is this target's, is marked as a template, and names every run and probe.
        var template = File.ReadAllText(Path.Combine(TestSupport.TargetRoot(), "docs", "testing", "evidence", "probe-session-6-template.md"));
        Assert.StartsWith($"# SA {ProbeTarget.SpatialAnalyzerTarget} licensed probe session 6 — TEMPLATE\n", template, StringComparison.Ordinal);
        Assert.Contains("**This is a template, not evidence.**", template, StringComparison.Ordinal);
        Assert.All(RunbookRuns, run => Assert.Contains("| " + run.Name + " ", template, StringComparison.Ordinal));
        Assert.All(SessionSixProbes, probe => Assert.Contains($"- Probe {probe}", template, StringComparison.Ordinal));
        Assert.All(steps.Where(static step => step.Probe is "51" or "52" or "54" or "56" or "57").Select(static step => step.Id),
            id => Assert.Contains("`" + id + "`", template, StringComparison.Ordinal));
    }
}
