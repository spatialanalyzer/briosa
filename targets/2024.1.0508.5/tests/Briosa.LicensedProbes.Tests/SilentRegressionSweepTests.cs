using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Briosa.Server.Tests;
using Briosa.Worker.Control;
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
        """12 Variables/SetBooleanVariable {"name":"SILENTVBOOLEAN#","value":true}""",
        """13 Variables/GetBooleanVariable {"name":"SILENTVBOOLEAN#"}""",
        """14 Variables/SetBooleanVariable {"name":"SILENTVBOOLEAN#","value":false}""",
        """15 Variables/GetBooleanVariable {"name":"SILENTVBOOLEAN#"}""",
        """16 Variables/SetIntegerVariable {"name":"SILENTVINTEGER#","value":-1234567}""",
        """17 Variables/GetIntegerVariable {"name":"SILENTVINTEGER#"}""",
        """18 Variables/SetDoubleVariable {"name":"SILENTVDOUBLE#","value":-1234567.890625}""",
        """19 Variables/GetDoubleVariable {"name":"SILENTVDOUBLE#"}""",
        """20 Variables/SetStringVariable {"name":"SILENTVTEXT#","value":"Silent sweep, text value 42"}""",
        """21 Variables/GetStringVariable {"name":"SILENTVTEXT#"}""",
        """22 Variables/SetVectorVariable {"name":"SILENTVVECTOR#","value":{"x":-3.5,"y":1234567.890625,"z":0.625}}""",
        """23 Variables/GetVectorVariable {"name":"SILENTVVECTOR#"}""",
        """24 Variables/SetStringRefListVariable {"name":"SILENTVTEXTS#","value":["Delta","alpha one","Charlie, two"]}""",
        """25 Variables/GetStringRefListVariable {"name":"SILENTVTEXTS#"}""",
        """26 Variables/SetNamedDoubleListVariable {"name":"SILENTVDOUBLES#","doubleListVariable":[4.5,-2.25,1234567.890625,0.125]}""",
        """27 Variables/GetNamedDoubleListVariable {"name":"SILENTVDOUBLES#"}""",
        """28 Variables/GetNamedDoubleListVariableMinMax {"name":"SILENTVDOUBLES#"}""",
        """29 Variables/SetTransformVariable {"name":"SILENTVTRANSFORM#","value":{"values":[2/7,3/7,6/7,-21.5,6/7,2/7,-3/7,1234567.890625,-3/7,6/7,-2/7,8.25,0,0,0,1]}}""",
        """30 Variables/GetTransformVariable {"name":"SILENTVTRANSFORM#"}""",
        """31 ConstructionOperations/ConstructPointInWorkingCoordinates {"pointName":@P1,"workingCoordinates":{"x":3.75,"y":10.5,"z":7.5}}""",
        """32 ConstructionOperations/ConstructPointInWorkingCoordinates {"pointName":@P2,"workingCoordinates":{"x":15.75,"y":4.5,"z":6.5}}""",
        """33 ConstructionOperations/ConstructPointInWorkingCoordinates {"pointName":@P3,"workingCoordinates":{"x":6.75,"y":20.5,"z":1.5}}""",
        """34 ConstructionOperations/ConstructPointInWorkingCoordinates {"pointName":@P4,"workingCoordinates":{"x":-9.75,"y":12.5,"z":11}}""",
        """35 ConstructionOperations/ConstructPointInWorkingCoordinates {"pointName":@P5,"workingCoordinates":{"x":21.75,"y":-6.5,"z":10}}""",
        """36 AnalysisOperations/GetPointCoordinate {"pointName":@P1}""",
        """36 AnalysisOperations/GetPointCoordinate {"pointName":@P2}""",
        """36 AnalysisOperations/GetPointCoordinate {"pointName":@P3}""",
        """36 AnalysisOperations/GetPointCoordinate {"pointName":@P4}""",
        """36 AnalysisOperations/GetPointCoordinate {"pointName":@P5}""",
        """37 AnalysisOperations/GetNumberOfPointsInGroup {"groupName":@GROUP}""",
        """38 ConstructionOperations/MakePointNameRefListFromGroup {"groupName":@GROUP}""",
        """39 ConstructionOperations/MakeCollectionObjectNameRefListWildcardSelection {"collectionWildcardCriteria":"SILENTG#","objectWildcardCriteria":"SILENTPOINTS","objectType":"OBJECT_TYPE_ANY"}""",
        """40 Variables/SetPointNameVariable {"name":"SILENTVPOINT#","value":@P3}""",
        """41 Variables/GetPointNameVariable {"name":"SILENTVPOINT#"}""",
        """42 ConstructionOperations/ConstructPointInWorkingCoordinates {"pointName":@OTHERPOINT,"workingCoordinates":{"x":-5.25,"y":8.5,"z":2.75}}""",
        """43 AnalysisOperations/GetPointCoordinate {"pointName":@OTHERPOINT}""",
        """44 Variables/SetPointNameRefListVariable {"name":"SILENTVPOINTS#","value":[@P1,@P2,@P3,@P4,@P5,@OTHERPOINT]}""",
        """45 Variables/GetPointNameRefListVariable {"name":"SILENTVPOINTS#"}""",
        """46 AnalysisOperations/FitGeometryToPointGroup {"geometryType":"GEOMETRY_TYPE_PLANE","groupToFit":@GROUP,"resultingObjectName":@PLANE,"reportDeviations":false,"ignoreOutOfTolerancePoints":false}""",
        """47 AnalysisOperations/GetPlaneProperties {"planeName":@PLANE}""",
        """48 ConstructionOperations/MakeCollectionObjectNameRefListWildcardSelection {"collectionWildcardCriteria":"SILENTG#","objectWildcardCriteria":"SILENTPLANE","objectType":"OBJECT_TYPE_PLANE"}""",
        """49 ConstructionOperations/DecomposeTransformIntoVectorsOriginAndAxes {"transform":{"values":[2/7,3/7,6/7,-21.5,6/7,2/7,-3/7,1234567.890625,-3/7,6/7,-2/7,8.25,0,0,0,1]}}""",
        """50 ConstructionOperations/ConstructFrame {"newFrameName":@FRAME,"transformInWorkingCoordinates":{"values":[2/7,3/7,6/7,11.25,6/7,2/7,-3/7,-7.5,-3/7,6/7,-2/7,4.75,0,0,0,1]}}""",
        """51 ConstructionOperations/GetWorkingTransformOfObjectFixedXyz {"objectName":@FRAME}""",
        """52 ConstructionOperations/MakeCollectionObjectNameRefListWildcardSelection {"collectionWildcardCriteria":"SILENTG#","objectWildcardCriteria":"SILENTFRAME","objectType":"OBJECT_TYPE_FRAME"}""",
        """53 Variables/SetCollectionObjectRefListVariable {"name":"SILENTVOBJECTS#","value":[@GROUP,@PLANE,@FRAME,@OTHERGROUP]}""",
        """54 Variables/GetCollectionObjectRefListVariable {"name":"SILENTVOBJECTS#"}""",
        """55 ConstructionOperations/MakeCollectionItemNameRefListWildcardSelection {"collectionWildcardCriteria":"SILENTG#","itemWildcardCriteria":"SILENTPLANE","itemType":"ITEM_TYPE_PLANE"}""",
        """56 Variables/SetCollectionObjectNameVariable {"name":"SILENTVOBJECT#","value":@PLANE}""",
        """57 Variables/GetCollectionObjectNameVariable {"name":"SILENTVOBJECT#"}"""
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

    [GeneratedRegex("\"([^\"]*)\"")]
    private static partial Regex ListEntry();

    [Fact]
    public async Task SendsExactlyTheFixedRequestsInOrderAndPasses()
    {
        var fake = new SilentRegressionFakeServer();

        var report = await RunAsync(fake);

        Assert.Equal(SilentRegressionStatus.Passed, report.Status);
        Assert.Equal(ProbeTarget.SpatialAnalyzerTarget, report.SpatialAnalyzerTarget);
        Assert.Equal(57, report.Records.Count);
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
        fake.Collections.Insert(1, start + name[start.Length..]);
        var caller = new SilentRegressionCaller(fake, Timeout, null, CancellationToken.None);

        var stop = await Assert.ThrowsAsync<SilentRegressionStopException>(() => SilentRegressionPlan.Checks[1].RunAsync(caller, state));

        Assert.Equal(SilentRegressionDecision.ObservationContradictory, stop.Decision);
        // The job holds a third collection, whose name was not read.
        Assert.Equal(2, fake.Calls.Count);
    }

    /// <summary>The step that enumerates, the index of the wrong name, and that name.</summary>
    [Theory]
    [InlineData(2, 0, "")]
    [InlineData(2, 0, " ")]
    [InlineData(2, 1, "Main")]
    [InlineData(7, 0, "")]
    [InlineData(7, 0, " ")]
    [InlineData(7, 1, "Main")]
    [InlineData(7, 0, "Renamed")]
    [InlineData(7, 2, "third")]
    public async Task ReadsNoFurtherCollectionAfterAWrongName(int position, int index, string name)
    {
        var fake = new SilentRegressionFakeServer();
        fake.Collections.Add("Third");
        // The first enumeration reads three names, the second one five.
        var occurrence = index + (position == 2 ? 1 : 4);
        SilentRegressionFaults.Reply<Api.GetIthCollectionNameResult>(occurrence, reply => reply.ResultantName = name)(fake);

        var report = await RunAsync(fake);

        AssertStoppedAt(report, position, SilentRegressionDecision.ObservationContradictory);
        Assert.Equal(occurrence, fake.Calls.Count(static call => call.Request is Api.GetIthCollectionNameRequest));
        Assert.Equal(index, Assert.IsType<Api.GetIthCollectionNameRequest>(fake.Calls[^1].Request).CollectionIndex);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task ReadsNoFurtherPointAfterAnIncorrectCoordinate(int occurrence)
    {
        var fake = new SilentRegressionFakeServer();
        SilentRegressionFaults.Reply<Api.GetPointCoordinateResult>(occurrence, static reply => reply.VectorRepresentation.Z += 1e-4)(fake);

        var report = await RunAsync(fake);

        AssertStoppedAt(report, 36, SilentRegressionDecision.ObservationContradictory);
        Assert.Equal(occurrence, fake.Calls.Count(static call => call.Request is Api.GetPointCoordinateRequest));
        var read = Assert.IsType<Api.GetPointCoordinateRequest>(fake.Calls[^1].Request);
        Assert.Equal(SilentRegressionFixture.Points[occurrence - 1].Target, read.PointName.TargetName);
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

        AssertStoppedAt(await RunAsync(fake), 36, SilentRegressionDecision.MpFailed);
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

    // No evidence says that a new collection is empty, so each query names the object it expects.
    [Fact]
    public async Task AcceptsObjectsThatTheSweepDidNotConstruct()
    {
        var fake = new SilentRegressionFakeServer { AddsDefaultObjects = true };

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

    // The shipped worker adapter answers from a script here. This shows which getter each request
    // selects and what it accepts. It does not show what SpatialAnalyzer answers.
    [Fact]
    public async Task ReadsOneObjectNameWithNoDefaultForAnOmittedType()
    {
        var read = (await CallsAsync()).Single(static call => call.Request is Api.GetCollectionObjectNameVariableRequest);

        // The two-string getter can return true with a bare name (#619). The typed
        // answer is a test value in the shape observed for the selector in #543.
        var script = new SdkScript();
        script.MethodGetters[("GetCollectionObjectNameArg", "Value")] = SdkGetter.DeliversBuffers("SILENTG", "SILENTPLANE");
        script.MethodGetters[("GetObjectNameArg", "Value")] = SdkGetter.Delivers("SILENTG,SILENTPLANE,Plane,");
        var command = SilentRegressionShipped.CreateCommand(read.Method, read.Request);
        var (result, calls) = ProductionWorkerAdapterRecorder.Execute(command, script);
        Assert.Equal(new WorkerCollectionObjectNameValue("SILENTG", "SILENTPLANE", WorkerObjectTypeValue.Plane),
            Assert.Single(result.OutputValues).ReadValue());
        Assert.Equal(["ExecuteStep()", "GetMPStepResult()", "GetObjectNameArg(\"Value\")"], calls.Skip(2));

        Assert.False(Execute(read, "Value", SdkGetter.Delivers("SILENTG,SILENTPLANE,")).Output.Retrieved);
    }

    [Fact]
    public async Task ReadsAnItemListWithTheItemTypes()
    {
        const string label = "Resultant Collection Item Name Reference List";
        var read = (await CallsAsync()).Single(static call => call.Request is Api.MakeCollectionItemNameRefListWildcardSelectionRequest);

        var (items, calls) = Execute(read, label, SdkGetter.DeliversList("SILENTG::SILENTPLANE::Plane"));
        Assert.Equal(
            ["SetStringArg(\"Collection Wildcard Criteria\", \"SILENTG\")", "SetStringArg(\"Item Wildcard Criteria\", \"SILENTPLANE\")",
                "SetStringArg(\"Item Type\", \"Plane\")"],
            calls.Where(static call => call.StartsWith("SetStringArg(", StringComparison.Ordinal)));
        Assert.Contains($"GetCollectionObjectNameRefListArg(\"{label}\")", calls);
        Assert.Equal([new WorkerCollectionItemNameValue("SILENTG", "SILENTPLANE", WorkerItemTypeValue.Plane)],
            Assert.IsType<WorkerCollectionItemNameListValue>(items.ReadValue()).Values);

        Assert.False(Execute(read, label, SdkGetter.DeliversList("SILENTG::SILENTPLANE")).Output.Retrieved);
    }

    [Fact]
    public async Task TheSecondGroupReachesBothPointSetters()
    {
        var calls = await CallsAsync();
        foreach (var call in new[]
        {
            calls.Last(static c => c.Request is Api.ConstructPointInWorkingCoordinatesRequest),
            calls.Last(static c => c.Request is Api.GetPointCoordinateRequest)
        })
        {
            var setters = ProductionWorkerAdapterRecorder.Record(SilentRegressionShipped.CreateCommand(call.Method, call.Request));
            Assert.Contains("SetPointNameArg(\"Point Name\", \"SILENTA\", \"SILENTMORE\", \"P1\")", setters);
        }
    }

    [Fact]
    public async Task WritesListsWhoseEntriesDifferInCollectionAndGroup()
    {
        var calls = await CallsAsync();
        string[] Entries<T>(string setter) where T : IMessage => Recorded(calls.Single(static call => call.Request is T), setter);

        Assert.Equal(
            ["SILENTG::SILENTPOINTS::P1", "SILENTG::SILENTPOINTS::P2", "SILENTG::SILENTPOINTS::P3", "SILENTG::SILENTPOINTS::P4", "SILENTG::SILENTPOINTS::P5", "SILENTA::SILENTMORE::P1"],
            Entries<Api.SetPointNameRefListVariableRequest>("SetPointNameRefListArg"));
        Assert.Equal(
            ["SILENTG::SILENTPOINTS::Point Group", "SILENTG::SILENTPLANE::Plane", "SILENTG::SILENTFRAME::Frame", "SILENTA::SILENTMORE::Point Group"],
            Entries<Api.SetCollectionObjectRefListVariableRequest>("SetCollectionObjectNameRefListArg"));
    }

    [Fact]
    public void UsesPointsThatDefineOnePlaneWithoutHidingASwap()
    {
        var points = SilentRegressionFixture.Points.Select(static point => point.Position).ToArray();

        Assert.All(points, static point =>
        {
            // Whole quarters keep the plane equation exact.
            Assert.Equal(84, 2 * point.X + 3 * point.Y + 6 * point.Z);
            Assert.True(SilentRegressionFixture.IsInPlane(point));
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
        // The second group's point shares its target name with the first point, but not its position.
        Assert.False(SilentRegressionFixture.IsInPlane(SilentRegressionFixture.SecondPosition));
        Assert.DoesNotContain(points, static point => point.Matches(SilentRegressionFixture.SecondPosition, 1));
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

    // The calls of one passing run, with the run's token removed from each request.
    private static async Task<IReadOnlyList<SilentRegressionCall>> CallsAsync()
    {
        var fake = new SilentRegressionFakeServer();
        Assert.Equal(SilentRegressionStatus.Passed, (await RunAsync(fake)).Status);
        var token = TokenOf(fake);
        return [.. fake.Calls.Select(call => call with
        {
            Request = JsonParser.Default.Parse(JsonFormatter.Default.Format(call.Request).Replace(token, string.Empty, StringComparison.Ordinal), call.Request.Descriptor)
        })];
    }

    private static (WorkerMpOutputValue Output, IReadOnlyList<string> Calls) Execute(SilentRegressionCall call, string label, SdkGetter getter)
    {
        var script = new SdkScript();
        script.Getters[label] = getter;
        var (result, calls) = ProductionWorkerAdapterRecorder.Execute(SilentRegressionShipped.CreateCommand(call.Method, call.Request), script);
        return (Assert.Single(result.OutputValues), calls);
    }

    private static string[] Recorded(SilentRegressionCall call, string setter)
    {
        var recorded = ProductionWorkerAdapterRecorder.Record(SilentRegressionShipped.CreateCommand(call.Method, call.Request))
            .Single(line => line.StartsWith(setter, StringComparison.Ordinal));
        return [.. ListEntry().Matches(recorded[recorded.IndexOf('[', StringComparison.Ordinal)..]).Select(static match => match.Groups[1].Value)];
    }

    private static string TokenOf(SilentRegressionFakeServer fake) =>
        Token().Match(string.Concat(fake.Calls.Select(static call => call.Request.ToString()))).Groups[1].Value;

    private static T Get<T>(object source, string property) => (T)source.GetType().GetProperty(property)!.GetValue(source)!;

    private static string Expand(string call) => Sevenths().Replace(
        PointReference().Replace(call, """{"collectionName":"SILENTG#","groupName":"SILENTPOINTS","targetName":"P$1"}""")
            .Replace("@OTHERPOINT", """{"collectionName":"SILENTA#","groupName":"SILENTMORE","targetName":"P1"}""", StringComparison.Ordinal)
            .Replace("@OTHERGROUP", """{"collectionName":"SILENTA#","objectName":"SILENTMORE","objectType":"OBJECT_TYPE_POINT_GROUP"}""", StringComparison.Ordinal)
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
