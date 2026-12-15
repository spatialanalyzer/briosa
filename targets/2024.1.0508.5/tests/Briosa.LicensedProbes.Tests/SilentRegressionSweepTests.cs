using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Google.Protobuf;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

/// <summary>
/// The fixed plan of the Silent regression sweep (#619) against an in-memory job: the exact requests,
/// the step that sees each wrong behavior, and what a record may hold. Nothing here connects to a
/// server, the SDK or SpatialAnalyzer.
/// </summary>
public sealed partial class SilentRegressionSweepTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // Written out from the plan, not read from its constants, so that a changed value, name, order or
    // call is visible. Each line starts with its step. "#" is the run's token, "@" a fixed reference.
    private static readonly string[] ExpectedCalls =
    [
        "1 AnalysisOperations/GetNumberOfCollections {}",
        """2 AnalysisOperations/GetIthCollectionName {"collectionIndex":0}""",
        """2 AnalysisOperations/GetIthCollectionName {"collectionIndex":1}""",
        "3 ConstructionOperations/GetActiveCollectionName {}",
        """4 ConstructionOperations/ConstructCollection {"collectionName":{"name":"SILENTA#"},"folderPath":"","makeDefaultCollection":false}""",
        """5 ConstructionOperations/ConstructCollection {"collectionName":{"name":"SILENTG#"},"folderPath":"","makeDefaultCollection":false}""",
        "6 AnalysisOperations/GetNumberOfCollections {}",
        """7 AnalysisOperations/GetIthCollectionName {"collectionIndex":0}""",
        """7 AnalysisOperations/GetIthCollectionName {"collectionIndex":1}""",
        """7 AnalysisOperations/GetIthCollectionName {"collectionIndex":2}""",
        """7 AnalysisOperations/GetIthCollectionName {"collectionIndex":3}""",
        "8 ConstructionOperations/GetActiveCollectionName {}",
        """9 ConstructionOperations/SetOrConstructDefaultCollection {"collectionName":{"name":"SILENTA#"}}""",
        "10 ConstructionOperations/GetActiveCollectionName {}",
        "11 AnalysisOperations/GetNumberOfCollections {}",
        """12 ConstructionOperations/ConstructPointInWorkingCoordinates {"pointName":@P1,"workingCoordinates":{"x":3.75,"y":10.5,"z":7.5}}""",
        """12 ConstructionOperations/ConstructPointInWorkingCoordinates {"pointName":@P2,"workingCoordinates":{"x":15.75,"y":4.5,"z":6.5}}""",
        """12 ConstructionOperations/ConstructPointInWorkingCoordinates {"pointName":@P3,"workingCoordinates":{"x":6.75,"y":20.5,"z":1.5}}""",
        """12 ConstructionOperations/ConstructPointInWorkingCoordinates {"pointName":@P4,"workingCoordinates":{"x":-9.75,"y":12.5,"z":11}}""",
        """12 ConstructionOperations/ConstructPointInWorkingCoordinates {"pointName":@P5,"workingCoordinates":{"x":21.75,"y":-6.5,"z":10}}""",
        """13 AnalysisOperations/GetPointCoordinate {"pointName":@P1}""",
        """13 AnalysisOperations/GetPointCoordinate {"pointName":@P2}""",
        """13 AnalysisOperations/GetPointCoordinate {"pointName":@P3}""",
        """13 AnalysisOperations/GetPointCoordinate {"pointName":@P4}""",
        """13 AnalysisOperations/GetPointCoordinate {"pointName":@P5}""",
        """14 AnalysisOperations/GetNumberOfPointsInGroup {"groupName":@GROUP}""",
        """15 ConstructionOperations/MakePointNameRefListFromGroup {"groupName":@GROUP}""",
        """16 ConstructionOperations/MakeCollectionObjectNameRefListWildcardSelection {"collectionWildcardCriteria":"SILENTG#","objectWildcardCriteria":"*","objectType":"OBJECT_TYPE_ANY"}""",
        """17 AnalysisOperations/FitGeometryToPointGroup {"geometryType":"GEOMETRY_TYPE_PLANE","groupToFit":@GROUP,"resultingObjectName":@PLANE,"reportDeviations":false,"ignoreOutOfTolerancePoints":false}""",
        """18 AnalysisOperations/GetPlaneProperties {"planeName":@PLANE}""",
        """19 ConstructionOperations/MakeCollectionObjectNameRefListWildcardSelection {"collectionWildcardCriteria":"SILENTG#","objectWildcardCriteria":"*","objectType":"OBJECT_TYPE_PLANE"}""",
        """20 ConstructionOperations/ConstructFrame {"newFrameName":@FRAME,"transformInWorkingCoordinates":{"values":[2/7,3/7,6/7,11.25,6/7,2/7,-3/7,-7.5,-3/7,6/7,-2/7,4.75,0,0,0,1]}}""",
        """21 ConstructionOperations/GetWorkingTransformOfObjectFixedXyz {"objectName":@FRAME}""",
        """22 ConstructionOperations/MakeCollectionObjectNameRefListWildcardSelection {"collectionWildcardCriteria":"SILENTG#","objectWildcardCriteria":"*","objectType":"OBJECT_TYPE_FRAME"}""",
        """23 Variables/SetBooleanVariable {"name":"SILENTVBOOLEAN#","value":true}""",
        """24 Variables/GetBooleanVariable {"name":"SILENTVBOOLEAN#"}""",
        """25 Variables/SetBooleanVariable {"name":"SILENTVBOOLEAN#","value":false}""",
        """26 Variables/GetBooleanVariable {"name":"SILENTVBOOLEAN#"}""",
        """27 Variables/SetIntegerVariable {"name":"SILENTVINTEGER#","value":-1234567}""",
        """28 Variables/GetIntegerVariable {"name":"SILENTVINTEGER#"}""",
        """29 Variables/SetDoubleVariable {"name":"SILENTVDOUBLE#","value":-1234567.890625}""",
        """30 Variables/GetDoubleVariable {"name":"SILENTVDOUBLE#"}""",
        """31 Variables/SetStringVariable {"name":"SILENTVTEXT#","value":"Silent sweep, text value 42"}""",
        """32 Variables/GetStringVariable {"name":"SILENTVTEXT#"}""",
        """33 Variables/SetVectorVariable {"name":"SILENTVVECTOR#","value":{"x":-3.5,"y":1234567.890625,"z":0.625}}""",
        """34 Variables/GetVectorVariable {"name":"SILENTVVECTOR#"}""",
        """35 Variables/SetStringRefListVariable {"name":"SILENTVTEXTS#","value":["Delta","alpha one","Charlie, two"]}""",
        """36 Variables/GetStringRefListVariable {"name":"SILENTVTEXTS#"}""",
        """37 Variables/SetNamedDoubleListVariable {"name":"SILENTVDOUBLES#","doubleListVariable":[4.5,-2.25,1234567.890625,0.125]}""",
        """38 Variables/GetNamedDoubleListVariable {"name":"SILENTVDOUBLES#"}""",
        """39 Variables/GetNamedDoubleListVariableMinMax {"name":"SILENTVDOUBLES#"}""",
        """40 Variables/SetTransformVariable {"name":"SILENTVTRANSFORM#","value":{"values":[2/7,3/7,6/7,-21.5,6/7,2/7,-3/7,1234567.890625,-3/7,6/7,-2/7,8.25,0,0,0,1]}}""",
        """41 Variables/GetTransformVariable {"name":"SILENTVTRANSFORM#"}""",
        """42 ConstructionOperations/DecomposeTransformIntoVectorsOriginAndAxes {"transform":{"values":[2/7,3/7,6/7,-21.5,6/7,2/7,-3/7,1234567.890625,-3/7,6/7,-2/7,8.25,0,0,0,1]}}""",
        """43 Variables/SetPointNameVariable {"name":"SILENTVPOINT#","value":@P3}""",
        """44 Variables/GetPointNameVariable {"name":"SILENTVPOINT#"}""",
        """45 Variables/SetPointNameRefListVariable {"name":"SILENTVPOINTS#","value":[@P1,@P2,@P3,@P4,@P5]}""",
        """46 Variables/GetPointNameRefListVariable {"name":"SILENTVPOINTS#"}""",
        """47 Variables/SetCollectionObjectRefListVariable {"name":"SILENTVOBJECTS#","value":[@GROUP,@PLANE,@FRAME]}""",
        """48 Variables/GetCollectionObjectRefListVariable {"name":"SILENTVOBJECTS#"}"""
    ];

    /// <summary>The step of every call in a run against the model's two collections.</summary>
    internal static IReadOnlyList<SilentRegressionStep> StepOfEachCall { get; } =
        [.. ExpectedCalls.Select(static call => SilentRegressionSweep.Steps[int.Parse(call.Split(' ')[0], CultureInfo.InvariantCulture) - 1])];

    public static TheoryData<string> FaultNames => [.. SilentRegressionFaults.All.Keys];

    [GeneratedRegex("SILENTA([0-9A-F]{12})")]
    private static partial Regex Token();

    [GeneratedRegex(@"@P(\d)")]
    private static partial Regex PointReference();

    [GeneratedRegex(@"(-?\d)/7")]
    private static partial Regex Sevenths();

    [Fact]
    public async Task SendsExactlyTheFixedRequestsInOrderAndPasses()
    {
        var fake = new SilentRegressionFakeServer();

        var report = await RunAsync(fake);

        Assert.Equal(SilentRegressionStatus.Passed, report.Status);
        Assert.Equal(ProbeTarget.SpatialAnalyzerTarget, report.SpatialAnalyzerTarget);
        Assert.Equal(48, report.Records.Count);
        Assert.All(report.Records, static record => Assert.Equal(SilentRegressionDecision.Accepted, record.Decision));
        var token = TokenOf(fake);
        Assert.Equal(ExpectedCalls.Select(Expand), fake.Calls.Select((call, index) => string.Create(CultureInfo.InvariantCulture,
            $"{StepOfEachCall[index].Position} {call.Method["/briosa.".Length..]} {Compact(call.Request).Replace(token, "#", StringComparison.Ordinal)}")));
    }

    [Fact]
    public async Task GivesEveryCallItsOwnDeadlineAndTheCallersToken()
    {
        using var source = new CancellationTokenSource();
        var fake = new SilentRegressionFakeServer();
        var sentAfter = DateTime.UtcNow;
        fake.During = call =>
        {
            Assert.InRange(call.Options.Deadline!.Value, sentAfter + Timeout, DateTime.UtcNow + Timeout);
            sentAfter = DateTime.UtcNow;
        };

        var report = await SilentRegressionSweep.RunAsync(fake, Timeout, cancellationToken: source.Token);

        Assert.Equal(SilentRegressionStatus.Passed, report.Status);
        Assert.All(fake.Calls, call =>
        {
            Assert.Equal(source.Token, call.Options.CancellationToken);
            Assert.False(call.Options.IsWaitForReady);
            Assert.Null(call.Options.Headers);
            Assert.Null(call.Host);
        });
    }

    [Fact]
    public async Task DrawsNewScratchNamesForEveryRun()
    {
        var first = new SilentRegressionFakeServer();
        var second = new SilentRegressionFakeServer();

        await RunAsync(first);
        await RunAsync(second);

        Assert.NotEqual(TokenOf(first), TokenOf(second));
        Assert.DoesNotContain(first.Calls, static call => call.Request.ToString()!.Contains("B277", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, "SILENTA")]
    [InlineData(false, "SILENTG")]
    [InlineData(true, "silenta")]
    [InlineData(false, "silentg")]
    public async Task RefusesAJobThatAlreadyHoldsAScratchName(bool active, string start)
    {
        ArgumentNullException.ThrowIfNull(start);
        var state = new SilentRegressionState { InitialCount = 3 };
        var name = active ? state.Names.ActiveCollection : state.Names.GeometryCollection;
        var fake = new SilentRegressionFakeServer();
        fake.Collections.Add(start + name[start.Length..]);
        var caller = new SilentRegressionCaller(fake, Timeout, null, CancellationToken.None);

        var stop = await Assert.ThrowsAsync<SilentRegressionStopException>(() => SilentRegressionPlan.Checks[1].RunAsync(caller, state));

        Assert.Equal(SilentRegressionDecision.ObservationContradictory, stop.Decision);
    }

    [Theory]
    [MemberData(nameof(FaultNames))]
    public async Task StopsAtTheStepThatSeesAWrongBehavior(string fault)
    {
        var (position, arrange) = SilentRegressionFaults.All[fault];
        var fake = new SilentRegressionFakeServer();
        arrange(fake);

        var report = await RunAsync(fake);

        Assert.Equal(SilentRegressionStatus.Failed, report.Status);
        AssertStoppedAt(report, position, SilentRegressionDecision.ObservationContradictory);
        // The last call belongs to the step that stopped, so nothing was sent after it.
        Assert.Equal(report.Records[position - 1].Step.FullyQualifiedMethod, fake.Calls[^1].Method);
        Assert.InRange(fake.Calls.Count, StepOfEachCall.Count(step => step.Position < position) + 1,
            StepOfEachCall.Count(step => step.Position <= position));
    }

    [Fact]
    public void HasAWrongBehaviorForEveryStepThatObservesSomething()
    {
        // A step without outputs cannot contradict anything itself; a later step observes its effect.
        var observing = SilentRegressionSweep.Steps
            .Where(static step => SilentRegressionShipped.Outputs(step.FullyQualifiedMethod).Count > 0)
            .Select(static step => step.Position);

        Assert.Equal(observing, SilentRegressionFaults.All.Values.Select(static fault => fault.Position).Distinct().Order());
    }

    // A point that the model cannot find is an MP failure, not a wrong value.
    [Fact]
    public async Task StopsWhenAPointWentToAnotherCollection()
    {
        var fake = new SilentRegressionFakeServer();
        SilentRegressionFaults.Request<Api.ConstructPointInWorkingCoordinatesRequest>(1, static request =>
            request.PointName.CollectionName = "Main")(fake);

        AssertStoppedAt(await RunAsync(fake), 13, SilentRegressionDecision.MpFailed);
    }

    [Fact]
    public async Task AcceptsWhatSpatialAnalyzerMayChoose()
    {
        var fake = new SilentRegressionFakeServer
        {
            Alter = static (_, reply) =>
            {
                switch (reply)
                {
                    case Api.GetPlanePropertiesResult plane:
                        // The opposite normal, another point of the plane and the other sign of D.
                        SilentRegressionFaults.Scale(plane.NormalDirection, -1);
                        plane.PointOnPlane = new Api.Vector { X = 42, Y = 0, Z = 0 };
                        plane.DParameter = -plane.DParameter;
                        break;
                    case Api.MakePointNameRefListFromGroupResult names:
                        SilentRegressionFaults.Replace(names.ResultantPointNameList, names.ResultantPointNameList.Reverse());
                        break;
                    case Api.GetPointNameRefListVariableResult names:
                        SilentRegressionFaults.Replace(names.Value, names.Value.Reverse());
                        break;
                    case Api.GetCollectionObjectRefListVariableResult names:
                        SilentRegressionFaults.Replace(names.Value, names.Value.Reverse());
                        break;
                    case Api.GetWorkingTransformOfObjectFixedXyzResult frame:
                        frame.Transform.Values[3] += 1e-9;
                        break;
                }
            }
        };

        Assert.Equal(SilentRegressionStatus.Passed, (await RunAsync(fake)).Status);
    }

    [Fact]
    public async Task RecordsOnlyFixedWordsAndOperationIdentities()
    {
        var told = new List<SilentRegressionRecord>();
        var fake = new SilentRegressionFakeServer();

        var report = await SilentRegressionSweep.RunAsync(fake, Timeout, progress: told.Add);

        var allowed = SilentRegressionSweep.Steps.SelectMany(static step => new[] { step.OperationId, step.FullyQualifiedMethod })
            .Append(ProbeTarget.SpatialAnalyzerTarget).ToHashSet(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(report));
        Assert.All(Strings(document.RootElement), value => Assert.Contains(value, allowed));
        var text = document.RootElement.GetRawText() + JsonSerializer.Serialize(told) + report + string.Concat(told);
        Assert.All([TokenOf(fake), "SILENT", "Main", "Reference", "1234567", "alpha one", "\"P1\""],
            secret => Assert.DoesNotContain(secret, text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RecordsTheSameStepsWhateverTheJobHolds()
    {
        var (one, eight) = (new List<SilentRegressionRecord>(), new List<SilentRegressionRecord>());
        var (small, large) = (new SilentRegressionFakeServer(), new SilentRegressionFakeServer());
        small.Collections.Remove("Reference");
        large.Collections.AddRange(["C", "D", "E", "F", "G", "H"]);

        var first = await SilentRegressionSweep.RunAsync(small, Timeout, progress: one.Add);
        var second = await SilentRegressionSweep.RunAsync(large, Timeout, progress: eight.Add);

        Assert.Equal(SilentRegressionStatus.Passed, first.Status);
        Assert.Equal(first.Records, second.Records);
        Assert.Equal(one, eight);
        Assert.NotEqual(small.Calls.Count, large.Calls.Count);
    }

    [Fact]
    public void ReadsEveryOutputThatTheShippedOperationsReport()
    {
        var operations = typeof(SilentRegressionOperations).GetProperties()
            .Select(static property => property.GetValue(null)!).ToList();

        Assert.Equal(SilentRegressionSweep.RequiredMethods.Order(StringComparer.Ordinal),
            operations.Select(static operation => Get<string>(operation, "FullyQualifiedMethod")).Order(StringComparer.Ordinal));
        Assert.All(operations, static operation =>
        {
            var outputs = Get<IReadOnlyList<string>>(operation, "Outputs");
            var result = (IMessage)Activator.CreateInstance(operation.GetType().GetGenericArguments()[1])!;
            Assert.Equal(SilentRegressionShipped.Outputs(Get<string>(operation, "FullyQualifiedMethod")), outputs);
            Assert.Equal(result.Descriptor.Fields.InDeclarationOrder().Select(static field => field.Name), outputs.Append("execution"));
        });
    }

    // The profile admits every request as it is sent, not only every operation.
    [Fact]
    public async Task SendsOnlyRequestsThatTheStandardProfileAdmits()
    {
        var fake = new SilentRegressionFakeServer();
        await RunAsync(fake);

        Assert.All(fake.Calls, static call => Assert.Equal("Allowed", SilentRegressionShipped.Decide(call.Method, call.Request)));

        // The control: the same fit with its deviation report needs an operator and is denied.
        var fit = fake.Calls.Single(static call => call.Request is Api.FitGeometryToPointGroupRequest);
        var reporting = ((Api.FitGeometryToPointGroupRequest)fit.Request).Clone();
        reporting.ReportDeviations = true;
        Assert.NotEqual("Allowed", SilentRegressionShipped.Decide(fit.Method, reporting));
    }

    [Fact]
    public void UsesPointsThatDefineOnePlaneWithoutHidingASwap()
    {
        var points = SilentRegressionFixture.Points.Select(static point => point.Position).ToArray();

        Assert.All(points, static point =>
        {
            // Whole quarters keep the plane equation exact.
            Assert.Equal(84, 2 * point.X + 3 * point.Y + 6 * point.Z);
            Assert.Equal(3, new[] { point.X, point.Y, point.Z }.Select(Math.Abs).Distinct().Count(static value => value != 0));
        });
        var triples =
            from first in Enumerable.Range(0, points.Length)
            from second in Enumerable.Range(first + 1, points.Length - first - 1)
            from third in Enumerable.Range(second + 1, points.Length - second - 1)
            select (points[second].Minus(points[first]), points[third].Minus(points[first]));
        // No three points are on one line.
        Assert.All(triples, static pair => Assert.True(
            pair.Item1.Dot(pair.Item1) * pair.Item2.Dot(pair.Item2) - Math.Pow(pair.Item1.Dot(pair.Item2), 2) > 1));
    }

    [Fact]
    public void UsesARightHandedRotationThatIsNotItsOwnTranspose()
    {
        var t = SilentRegressionFixture.FrameTransform;
        double Columns(int left, int right) => t[left] * t[right] + t[4 + left] * t[4 + right] + t[8 + left] * t[8 + right];

        Assert.All([Columns(0, 0), Columns(1, 1), Columns(2, 2)], static length => Assert.Equal(1, length, 12));
        Assert.All([Columns(0, 1), Columns(0, 2), Columns(1, 2)], static cosine => Assert.Equal(0, cosine, 12));
        Assert.Equal(1, t[0] * (t[5] * t[10] - t[6] * t[9]) - t[1] * (t[4] * t[10] - t[6] * t[8]) + t[2] * (t[4] * t[9] - t[5] * t[8]), 12);
        Assert.All([t[1] - t[4], t[2] - t[8], t[6] - t[9]], static difference => Assert.True(Math.Abs(difference) > 0.1));
    }

    [Fact]
    public void UsesValuesThatSinglePrecisionCannotHold() =>
        Assert.All(
            [SilentRegressionFixture.Double, SilentRegressionFixture.Vector.Y, SilentRegressionFixture.VariableOrigin.Y, SilentRegressionFixture.Doubles[2]],
            static value => Assert.True(Math.Abs(value - (float)value) > 1e-3));

    internal static Task<SilentRegressionReport> RunAsync(SilentRegressionFakeServer fake) =>
        SilentRegressionSweep.RunAsync(fake, Timeout);

    internal static void AssertStoppedAt(SilentRegressionReport report, int position, SilentRegressionDecision decision)
    {
        Assert.Equal(decision, report.Decision);
        Assert.Equal(SilentRegressionSweep.Steps, report.Records.Select(static record => record.Step));
        Assert.All(report.Records, record => Assert.Equal(
            record.Step.Position < position ? SilentRegressionDecision.Accepted :
                record.Step.Position == position ? decision : SilentRegressionDecision.NotReached,
            record.Decision));
    }

    private static string TokenOf(SilentRegressionFakeServer fake) =>
        Token().Match(string.Concat(fake.Calls.Select(static call => call.Request.ToString()))).Groups[1].Value;

    private static T Get<T>(object source, string property) => (T)source.GetType().GetProperty(property)!.GetValue(source)!;

    private static string Expand(string call) => Sevenths().Replace(
        PointReference().Replace(call, """{"collectionName":"SILENTG#","groupName":"SILENTPOINTS","targetName":"P$1"}""")
            .Replace("@GROUP", """{"collectionName":"SILENTG#","objectName":"SILENTPOINTS","objectType":"OBJECT_TYPE_POINT_GROUP"}""", StringComparison.Ordinal)
            .Replace("@PLANE", """{"collectionName":"SILENTG#","objectName":"SILENTPLANE","objectType":"OBJECT_TYPE_PLANE"}""", StringComparison.Ordinal)
            .Replace("@FRAME", """{"collectionName":"SILENTG#","objectName":"SILENTFRAME","objectType":"OBJECT_TYPE_FRAME"}""", StringComparison.Ordinal),
        static match => (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) / 7d).ToString("R", CultureInfo.InvariantCulture));

    private static string Compact(IMessage message)
    {
        using var document = JsonDocument.Parse(JsonFormatter.Default.Format(message));
        return JsonSerializer.Serialize(document.RootElement);
    }

    private static IEnumerable<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => element.EnumerateObject().SelectMany(static property => Strings(property.Value)),
        _ => []
    };
}
