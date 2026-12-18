using Briosa.Cli.Engine;
using Briosa.Cli.Tests.Mcp;
using Briosa.Worker.Control;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Xunit.Abstractions;

namespace Briosa.Cli.Tests;

/// <summary>
/// Retrieval rows and the result fields they name, checked by the shared classifier for
/// every operation (#630). Each case starts from the server's own clean reply and changes
/// one thing. Over every operation, the genuine replies stay their real outcome.
/// </summary>
public sealed class RetrievalRowEvidenceTests(ITestOutputHelper output)
{
    private const string AlongCurve = "analysis_operations.query_point_to_point_along_curve";
    private const string Distance = "distance_along_curve";
    private const string Getter = "sdk-output-getter-rejected";
    private const string Average = "construction_operations.average_set_of_groups";
    private const string Origin = "construction_operations.construct_point_at_object_origin";
    private const string RuntimeSelect = "construction_operations.make_point_name_runtime_select";
    private const BridgeOutcome Rejected = BridgeOutcome.CompletionEvidenceUnavailable;
    private static readonly string[] ConflictCodes = ["result-output-missing", "operation-error-inconsistent"];
    private static readonly int[] CompletedCodes = [2, 4];

    private static (BridgeOutcome Outcome, string? Code) Classify(GenuineOperation operation, GenuineReply reply) =>
        Read(GenuineResponses.Classify(operation, reply));

    private static (BridgeOutcome Outcome, string? Code) Classify(GenuineOperation operation, StatusCode status,
        OperationError error) => Read(GenuineResponses.Classify(operation, status, error));

    private static (BridgeOutcome Outcome, string? Code) Read(BridgeEnvelope envelope) =>
        (envelope.Outcome, envelope.Failure?["diagnostic_code"]?.GetValue<string>());

    private static FieldDescriptor[] OutputFields(MessageDescriptor result) =>
        [.. result.Fields.InFieldNumberOrder().Where(field => field.FieldNumber != ProtocolCatalog.ExecutionFieldNumber)];

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void AnAlongCurveDistanceOfZeroIsPresentAndItsAbsenceOrACodedRowIsRefused(int code)
    {
        var operation = GenuineResponses.Operation(AlongCurve);
        var reply = GenuineResponses.CompleteWithZeros(operation, code);
        var result = Assert.IsType<QueryPointToPointAlongCurveResult>(reply.Result);
        var rows = result.Execution.OutputRetrievals;
        var row = Assert.Single(rows);
        var expected = (code == 2 ? BridgeOutcome.Succeeded : BridgeOutcome.PartialSuccess, (string?)null);
        Assert.Equal((Distance, OutputRetrievalState.Retrieved, false), (row.FieldName, row.State, row.HasDiagnosticCode));
        Assert.Equal((true, 0d), (result.HasDistanceAlongCurve, result.DistanceAlongCurve));
        Assert.Equal(expected, Classify(operation, reply));

        result.ClearDistanceAlongCurve();
        Assert.Equal((Rejected, "result-output-missing"), Classify(operation, reply));
        result.DistanceAlongCurve = 0;
        Assert.Equal(expected, Classify(operation, reply));

        foreach (var diagnostic in new[] { Getter, "" })
        {
            row.DiagnosticCode = diagnostic;
            Assert.Equal((Rejected, "result-execution-contract-violation"), Classify(operation, reply));
        }

        row.ClearDiagnosticCode();
        Assert.Equal(expected, Classify(operation, reply));
        rows.Add(row.Clone());
        Assert.Equal((Rejected, "result-output-missing"), Classify(operation, reply));
        rows.RemoveAt(1);
        Assert.Equal(expected, Classify(operation, reply));
    }

    // Both DATA_LOSS replies of the operation: a failed getter with its code, and bounded
    // delivery without one. A retrieved row for the same distance contradicts either.
    [Fact]
    public void ADataLossReplyCannotPairARetrievedDistanceWithAFailedOne()
    {
        var operation = GenuineResponses.Operation(AlongCurve);
        foreach (var (reply, serverCode) in new[]
        {
            (GenuineResponses.FirstOutputFailed(operation), "sdk-output-retrieval-failed"),
            (GenuineResponses.Map(operation, new WorkerMpOutputsUnavailable(2, 1, null)), "worker-output-encoding-rejected")
        })
        {
            var (status, error) = GenuineResponses.Trailer(reply);
            Assert.Equal(StatusCode.DataLoss, status);
            var rows = error.MpExecution.OutputRetrievals;
            var failed = Assert.Single(rows);
            Assert.Equal((Distance, OutputRetrievalState.Failed), (failed.FieldName, failed.State));
            Assert.Equal((BridgeOutcome.OutputsIncomplete, serverCode), Classify(operation, status, error));

            var retrieved = new OutputRetrievalDetails { FieldName = Distance, State = OutputRetrievalState.Retrieved };
            foreach (var index in new[] { 1, 0 })
            {
                rows.Insert(index, retrieved);
                Assert.Equal((Rejected, "operation-error-inconsistent"), Classify(operation, status, error));
                rows.RemoveAt(index);
            }

            rows.Add(failed.Clone());
            Assert.Equal((Rejected, "operation-error-inconsistent"), Classify(operation, status, error));
            rows.RemoveAt(1);
            Assert.Equal((BridgeOutcome.OutputsIncomplete, serverCode), Classify(operation, status, error));
        }
    }

    // Over every genuine reply of every operation, only a FAILED row carries a code. Adding
    // one to any other row, in a result or in any error shape, makes the reply unusable.
    [Fact]
    public void OnlyAFailedRowCanCarryACodeInAnyReplyOfAnyOperation()
    {
        var shapes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var operation in GenuineResponses.Operations)
        {
            foreach (var (label, reply) in AllOperationsGenuineResponseTests.Replies(operation))
            {
                var expected = AllOperationsGenuineResponseTests.Expected(reply);
                var (status, error) = reply.Result is null ? GenuineResponses.Trailer(reply) : (StatusCode.OK, null);
                var rows = (error is null ? reply.Details : error.MpExecution)?.OutputRetrievals ?? [];
                var eligible = rows.Where(row => row.State != OutputRetrievalState.Failed).ToArray();
                if (eligible.Length == 0)
                {
                    continue;
                }

                BridgeOutcome Outcome() => error is null
                    ? GenuineResponses.Classify(operation, reply).Outcome
                    : GenuineResponses.Classify(operation, status, error).Outcome;
                Assert.Equal(expected, Outcome());
                Assert.DoesNotContain(eligible, row => row.HasDiagnosticCode);
                foreach (var row in new[] { eligible[0], eligible[^1] }.Distinct())
                {
                    row.DiagnosticCode = Getter;
                    Assert.Equal(Rejected, Outcome());
                    row.ClearDiagnosticCode();
                }

                Assert.Equal(expected, Outcome());
                shapes[label] = shapes.GetValueOrDefault(label) + 1;
            }
        }

        foreach (var (label, count) in shapes)
        {
            output.WriteLine($"{label}: {count}");
        }

        Assert.Equal(["arguments-rejected", "execute-rejected", "first-output-failed", "mp-failure-0", "mp-failure-3",
            "partial-success", "result-mapping-failed", "result-unavailable", "sdk-fault-execute-step",
            "sdk-fault-output-getter", "sdk-fault-result-retrieval", "success"], shapes.Keys);
    }

    // Every operation's clean reply with zero, false and empty values keeps its real outcome.
    // Each top-level output with presence must be set, even when its getters name only
    // nested fields. The unused TCP fixture encoding is the only exception.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void EveryGenuineZeroReplyIsItsRealOutcomeAndEachNamedFieldIsRequired(int code)
    {
        int operations = 0, required = 0;
        var unmapped = new List<string>();
        var unnamedUnset = new List<string>();
        foreach (var operation in GenuineResponses.Operations)
        {
            operations++;
            var reply = GenuineResponses.CompleteWithZeros(operation, code);
            var expected = AllOperationsGenuineResponseTests.Expected(reply);
            Assert.Equal(expected, GenuineResponses.Classify(operation, reply).Outcome);
            if (reply.Result is not { } result)
            {
                unmapped.Add(operation.OperationId);
                continue;
            }

            foreach (var field in OutputFields(result.Descriptor).Where(field => field.HasPresence))
            {
                if (!field.Accessor.HasValue(result))
                {
                    unnamedUnset.Add(operation.OperationId + "." + field.Name);
                    continue;
                }

                required++;
                var value = field.Accessor.GetValue(result);
                field.Accessor.Clear(result);
                Assert.Equal((Rejected, "result-output-missing"), Classify(operation, reply));
                field.Accessor.SetValue(result, value);
                Assert.Equal(expected, GenuineResponses.Classify(operation, reply).Outcome);
            }
        }

        output.WriteLine($"operations: {operations}; required fields: {required}; unmapped: {string.Join(", ", unmapped)}");
        Assert.Equal(GenuineResponses.Operations.Count, operations);
        // Only the robot link mapping rejects the sample text; code 4 also fails the reviewed exceptions.
        Assert.Equal(GenuineResponses.PartialSuccessFailures.Where(_ => code == 4)
            .Append("robot_operations.get_robot_machine_model_link_parameters").Order(StringComparer.Ordinal),
            unmapped.Order(StringComparer.Ordinal));
        // The one legitimate omission: the TCP fixture encoding the request did not use.
        Assert.Equal(["instrument_operations.construct_tcp_fixture.resulting_tcp_fixture"], unnamedUnset);
        Assert.True(required > 0, $"{required} required fields");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void BareStatusRowsNeedTheirContainingMessageEvenWhenEveryFlagIsFalse(int code)
    {
        var operation = GenuineResponses.Operation("relationship_operations.get_relationship_status");
        var reply = GenuineResponses.CompleteWithZeros(operation, code);
        var result = Assert.IsType<GetRelationshipStatusResult>(reply.Result);
        Assert.Equal(["dormant", "success", "measured", "failed", "unmeasured"],
            result.Execution.OutputRetrievals.Select(row => row.FieldName));
        var expected = (code == 2 ? BridgeOutcome.Succeeded : BridgeOutcome.PartialSuccess, (string?)null);
        var status = result.Status;
        Assert.NotNull(status);
        Assert.Equal(expected, Classify(operation, reply));
        result.Status = null;
        Assert.Equal((Rejected, "result-output-missing"), Classify(operation, reply));
        result.Status = status;
        Assert.Equal(expected, Classify(operation, reply));
    }

    // The generic text sample is not a valid link type. Supply valid answers from both
    // getters so the mapper builds a real success instead of a result-mapping failure.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void RobotLinkOutputsIncludeEveryFieldWithPresence(int code)
    {
        var operation = GenuineResponses.Operation("robot_operations.get_robot_machine_model_link_parameters");
        var outputs = GenuineResponses.Retrieved(operation).Select(value => value.Name switch
        {
            "Link Type" => new WorkerRetrievedOutput(value.Name, value.Kind, new WorkerTextValue("DH")),
            "Active Joint Component" => new WorkerRetrievedOutput(value.Name, value.Kind, new WorkerTextValue("NONE")),
            _ => value
        }).ToArray();
        var reply = GenuineResponses.Map(operation, new WorkerMpResultAvailable(code, 1, outputs, null));
        var result = Assert.IsType<GetRobotMachineModelLinkParametersResult>(reply.Result);
        var expected = (code == 2 ? BridgeOutcome.Succeeded : BridgeOutcome.PartialSuccess, (string?)null);
        Assert.Equal(expected, Classify(operation, reply));
        var fields = OutputFields(operation.Result).Where(field => field.HasPresence).ToArray();
        Assert.NotEmpty(fields);
        foreach (var field in fields)
        {
            Assert.True(field.Accessor.HasValue(result), field.Name);
            var value = field.Accessor.GetValue(result);
            field.Accessor.Clear(result);
            Assert.Equal((Rejected, "result-output-missing"), Classify(operation, reply));
            field.Accessor.SetValue(result, value);
            Assert.Equal(expected, Classify(operation, reply));
        }
    }

    // A row that names a nested output by its dotted path vouches for every field along the
    // path that tracks presence (#630). Zero values stay values.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void ANestedOutputNamedByItsPathMustBePresent(int code)
    {
        var expected = (code == 2 ? BridgeOutcome.Succeeded : BridgeOutcome.PartialSuccess, (string?)null);
        var average = GenuineResponses.Operation(Average);
        var reply = GenuineResponses.CompleteWithZeros(average, code);
        var result = Assert.IsType<AverageSetOfGroupsResult>(reply.Result);
        Assert.Equal(["statistics.rms_deviation", "statistics.max_absolute_deviation", "statistics.average_deviation"],
            result.Execution.OutputRetrievals.Select(row => row.FieldName));
        Assert.Equal(expected, Classify(average, reply));
        var statistics = result.Statistics;
        result.Statistics = null;
        Assert.Equal((Rejected, "result-output-missing"), Classify(average, reply));
        result.Statistics = statistics;
        Assert.Equal(expected, Classify(average, reply));

        var construct = GenuineResponses.Operation(Origin);
        reply = GenuineResponses.CompleteWithZeros(construct, code);
        var origin = Assert.IsType<ConstructPointAtObjectOriginResult>(reply.Result).Origin;
        Assert.Equal(new Vector(), origin.VectorRepresentation);
        Assert.Equal(expected, Classify(construct, reply));
        var vector = origin.VectorRepresentation;
        origin.VectorRepresentation = null;
        Assert.Equal((Rejected, "result-output-missing"), Classify(construct, reply));
        origin.VectorRepresentation = vector;
        Assert.Equal(expected, Classify(construct, reply));
    }

    // Over every operation's clean reply with zero, false and empty values, each field that
    // tracks presence along a row's exact or dotted name is set, and clearing it alone refuses
    // the reply. A bare nested name is not resolved, because it can name fields in more than
    // one place; fields without presence and lists are not checked.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void EveryPresenceFieldAlongANamedPathIsRequired(int code)
    {
        int required = 0, operations = 0, noPresence = 0, bare = 0;
        foreach (var operation in GenuineResponses.Operations)
        {
            var reply = GenuineResponses.CompleteWithZeros(operation, code);
            if (reply.Result is not { } result)
            {
                continue;
            }

            var expected = AllOperationsGenuineResponseTests.Expected(reply);
            var checkedPaths = new HashSet<string>(StringComparer.Ordinal);
            var dotted = false;
            foreach (var row in reply.Details!.OutputRetrievals)
            {
                if (!row.FieldName.Contains('.', StringComparison.Ordinal) && result.Descriptor.FindFieldByName(row.FieldName) is null)
                {
                    bare++;
                    continue;
                }

                IMessage message = result;
                var path = "";
                foreach (var segment in row.FieldName.Split('.'))
                {
                    var field = message.Descriptor.FindFieldByName(segment)!;
                    path = path.Length == 0 ? segment : path + "." + segment;
                    if (field.IsRepeated)
                    {
                        break;
                    }

                    if (!field.HasPresence)
                    {
                        noPresence++;
                        break;
                    }

                    Assert.True(field.Accessor.HasValue(message), $"{operation.OperationId}: {path}");
                    if (checkedPaths.Add(path))
                    {
                        required++;
                        dotted |= row.FieldName.Contains('.', StringComparison.Ordinal);
                        var value = field.Accessor.GetValue(message);
                        field.Accessor.Clear(message);
                        Assert.Equal((Rejected, "result-output-missing"), Classify(operation, reply));
                        field.Accessor.SetValue(message, value);
                        Assert.Equal(expected, GenuineResponses.Classify(operation, reply).Outcome);
                    }

                    if (field.FieldType != FieldType.Message)
                    {
                        break;
                    }

                    message = (IMessage)field.Accessor.GetValue(message);
                }
            }

            operations += dotted ? 1 : 0;
        }

        output.WriteLine($"presence fields required: {required}; operations whose dotted rows require one: {operations}; " +
            $"rows ending at a field without presence: {noPresence}; bare rows: {bare}");
        Assert.True(operations > 0 && required > operations && noPresence > 0 && bare > 0);
    }

    // The server writes one row per output contract, and no operation has two contracts
    // with one name, so a second row with a name, for a scalar, message, list or nested
    // output, is not the server's (#630).
    [Fact]
    public void NoGenuineReplyRepeatsARowNameAndASecondRowForAnyOutputIsRefused()
    {
        var kinds = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var operation in GenuineResponses.Operations)
        {
            var replies = AllOperationsGenuineResponseTests.Replies(operation)
                .Concat(CompletedCodes.Select(code => ("zeros", GenuineResponses.CompleteWithZeros(operation, code))));
            foreach (var (_, reply) in replies)
            {
                var (status, error) = reply.Result is null ? GenuineResponses.Trailer(reply) : (StatusCode.OK, null);
                var rows = (error is null ? reply.Details : error.MpExecution)?.OutputRetrievals;
                if (rows is not { Count: > 0 })
                {
                    continue;
                }

                Assert.Equal(rows.Count, rows.Select(row => row.FieldName).Distinct(StringComparer.Ordinal).Count());
                var expected = AllOperationsGenuineResponseTests.Expected(reply);
                BridgeOutcome Outcome() => error is null
                    ? GenuineResponses.Classify(operation, reply).Outcome
                    : GenuineResponses.Classify(operation, status, error).Outcome;
                Assert.Equal(expected, Outcome());
                foreach (var row in new[] { rows[0], rows[^1] }.Distinct())
                {
                    rows.Add(row.Clone());
                    Assert.Equal(Rejected, Outcome());
                    rows.RemoveAt(rows.Count - 1);
                    var kind = Kind(operation.Result, row.FieldName);
                    kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
                }

                Assert.Equal(expected, Outcome());
            }
        }

        output.WriteLine(string.Join("; ", kinds.Select(entry => $"{entry.Key}: {entry.Value}")));
        Assert.Equal(["bare", "dotted", "list", "message", "scalar"], kinds.Keys);

        // The case found in review: a failed getter for a message output, and a retrieved row beside it.
        var select = GenuineResponses.Operation(RuntimeSelect);
        var (lossStatus, loss) = GenuineResponses.Trailer(GenuineResponses.FirstOutputFailed(select));
        var failed = Assert.Single(loss.MpExecution.OutputRetrievals);
        Assert.Equal(("resultant_point_name", OutputRetrievalState.Failed), (failed.FieldName, failed.State));
        Assert.Equal(BridgeOutcome.OutputsIncomplete, GenuineResponses.Classify(select, lossStatus, loss).Outcome);
        loss.MpExecution.OutputRetrievals.Add(new OutputRetrievalDetails { FieldName = failed.FieldName, State = OutputRetrievalState.Retrieved });
        Assert.Equal((Rejected, "operation-error-inconsistent"), Classify(select, lossStatus, loss));
    }

    private static string Kind(MessageDescriptor result, string name) =>
        name.Contains('.', StringComparison.Ordinal) ? "dotted"
        : result.FindFieldByName(name) is not { } field ? "bare"
        : field.IsRepeated ? "list"
        : field.FieldType == FieldType.Message ? "message"
        : "scalar";

    // Composite outputs can share leaf names with each other or with a top-level scalar,
    // rows can name nested fields by their bare names, and a list can repeat a value. None
    // of these is a second row for one output.
    [Fact]
    public void SharedLeafNamesBareRowsAndRepeatedListValuesStayValid()
    {
        var shared = new SortedSet<string>(StringComparer.Ordinal);
        var scalarLeaf = new SortedSet<string>(StringComparer.Ordinal);
        var bare = new SortedSet<string>(StringComparer.Ordinal);
        var repeated = 0;
        foreach (var operation in GenuineResponses.Operations)
        {
            var fields = OutputFields(operation.Result);
            var scalars = fields.Where(field => !field.IsRepeated && field.FieldType != FieldType.Message)
                .Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
            var leaves = fields.Where(field => field.FieldType == FieldType.Message)
                .Select(field => Leaves(field.MessageType, []).ToHashSet(StringComparer.Ordinal)).ToArray();
            var cases = new[]
            {
                (Set: shared, Applies: leaves.Where((set, index) => leaves.Skip(index + 1).Any(set.Overlaps)).Any()),
                (Set: scalarLeaf, Applies: leaves.Any(set => set.Overlaps(scalars))),
                (Set: bare, Applies: operation.Contracts.Any(contract => fields.All(field => field.Name != contract.FieldName) &&
                    !contract.FieldName.Contains('.', StringComparison.Ordinal)))
            };
            if (cases.Any(entry => entry.Applies))
            {
                foreach (var entry in cases.Where(entry => entry.Applies))
                {
                    entry.Set.Add(operation.OperationId);
                }

                foreach (var reply in CompletedCodes.SelectMany(code => new[]
                    { GenuineResponses.Complete(operation, code), GenuineResponses.CompleteWithZeros(operation, code) }))
                {
                    Assert.Equal(AllOperationsGenuineResponseTests.Expected(reply), GenuineResponses.Classify(operation, reply).Outcome);
                }
            }

            if (operation.Contracts.Any(contract => contract.Kind is WorkerMpValueKind.DoubleArray or WorkerMpValueKind.StringList or
                WorkerMpValueKind.PointNameList or WorkerMpValueKind.CollectionObjectNameList))
            {
                repeated++;
                var reply = GenuineResponses.Map(operation, new WorkerMpResultAvailable(2, 1,
                    [.. GenuineResponses.Retrieved(operation).Select(Twice)], null));
                Assert.Equal(AllOperationsGenuineResponseTests.Expected(reply), GenuineResponses.Classify(operation, reply).Outcome);
            }
        }

        output.WriteLine($"composites sharing a leaf: {shared.Count}; scalar named like a leaf: {string.Join(", ", scalarLeaf)}; " +
            $"bare rows: {string.Join(", ", bare)}; list outputs: {repeated}");
        Assert.Contains("gdt_operations.get_feature_check_datum_references", shared);
        Assert.Contains("utility_operations.get_working_frame_properties", scalarLeaf);
        Assert.Contains("relationship_operations.get_relationship_status", bare);
        Assert.True(repeated > 0, $"{repeated} operations with a list output");
    }

    private static IEnumerable<string> Leaves(MessageDescriptor message, HashSet<string> visited)
    {
        if (!visited.Add(message.FullName))
        {
            yield break;
        }

        foreach (var field in message.Fields.InFieldNumberOrder())
        {
            yield return field.Name;
            if (field.FieldType == FieldType.Message)
            {
                foreach (var leaf in Leaves(field.MessageType, visited))
                {
                    yield return leaf;
                }
            }
        }
    }

    private static WorkerMpOutputValue Twice(WorkerMpOutputValue output) => output.ReadValue() switch
    {
        WorkerDoubleArrayValue list => new WorkerRetrievedOutput(output.Name, output.Kind,
            new WorkerDoubleArrayValue([.. list.Values, .. list.Values])),
        WorkerStringListValue list => new WorkerRetrievedOutput(output.Name, output.Kind,
            new WorkerStringListValue([.. list.Values, .. list.Values])),
        WorkerPointNameListValue list => new WorkerRetrievedOutput(output.Name, output.Kind,
            new WorkerPointNameListValue([.. list.Values, .. list.Values])),
        WorkerCollectionObjectNameListValue list => new WorkerRetrievedOutput(output.Name, output.Kind,
            new WorkerCollectionObjectNameListValue([.. list.Values, .. list.Values])),
        _ => output
    };

    // The reviewed incomplete read keeps its coded FAILED rows. A code on one of its
    // retrieved rows is refused.
    [Fact]
    public void TheReviewedPartialReadKeepsItsCodedFailedRowsAlone()
    {
        var result = ReviewedOutputGetterRefusalsTests.Genuine();
        var context = ReviewedOutputGetterRefusalsTests.Reviewed.Context with { AllowPartialResults = true };
        BridgeEnvelope Classify()
        {
            var envelope = new BridgeEnvelope("call", BridgeOutcome.Succeeded);
            envelope.Outcome = MpOutcome.Classify(
                new MpCallObservation(result, StatusCode.OK, new Metadata(), false, false), context, envelope);
            return envelope;
        }

        var accepted = Classify();
        Assert.Equal(BridgeOutcome.Succeeded, accepted.Outcome);
        Assert.Contains(accepted.Warnings, warning => warning.Code == ReviewedOutputGetterRefusals.WarningCode);
        Assert.Equal(3, result.Execution.OutputRetrievals.Count(row => row.HasDiagnosticCode));
        var type = result.Execution.OutputRetrievals[0];
        type.DiagnosticCode = Getter;
        Assert.Equal(Rejected, Classify().Outcome);
        type.ClearDiagnosticCode();
        Assert.Equal(BridgeOutcome.Succeeded, Classify().Outcome);
    }

    [Fact]
    public async Task BothToolsShowAZeroDistanceAndRefuseItsAbsenceAndARetrievedFailedPair()
    {
        var operation = GenuineResponses.Operation(AlongCurve);
        var result = Assert.IsType<QueryPointToPointAlongCurveResult>(GenuineResponses.CompleteWithZeros(operation, 2).Result);
        var (status, error) = GenuineResponses.Trailer(GenuineResponses.FirstOutputFailed(operation));
        error.MpExecution.OutputRetrievals.Add(new OutputRetrievalDetails { FieldName = Distance, State = OutputRetrievalState.Retrieved });
        const string request = """
            {"value_1st_point":{"collection_name":"A","group_name":"G","target_name":"P1"},"value_2nd_point":{"collection_name":"A","group_name":"G","target_name":"P2"},"curve":{"collection_name":"A","object_name":"C","object_type":"OBJECT_TYPE_LINE"}}
            """;
        var phase = 0;
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => phase == 2 ? FakeReply.Error(status, error) : FakeReply.Ok(result);
        await using var mcp = McpRun.Start(server.Endpoint);
        await mcp.InitializeAsync();
        var runs = new List<(CliRun Cli, McpToolResult Query)>();
        for (; phase < 3; phase++)
        {
            if (phase == 1)
            {
                result.ClearDistanceAlongCurve();
            }

            var cli = await CliRun.RunAsync(["call", AlongCurve, "--json", request, "--endpoint", server.Endpoint]);
            var query = await mcp.ToolAsync(11 + phase, "briosa_query",
                "{\"operation_id\":\"" + AlongCurve + "\",\"request\":" + request + "}");
            runs.Add((cli, query));
        }

        Assert.Equal(0, await mcp.CloseAsync());
        var (cleanCli, cleanQuery) = runs[0];
        Assert.Equal((0, "succeeded"), (cleanCli.ExitCode, cleanCli.Outcome));
        Assert.Equal(0d, cleanCli.Data["result"]![Distance]!.GetValue<double>());
        McpQueryOutcomeTests.AssertResult(cleanQuery, "succeeded", isError: false, doNotRetry: false);
        Assert.Equal(0d, cleanQuery.Data["result"]![Distance]!.GetValue<double>());
        foreach (var ((cli, query), code) in runs.Skip(1).Zip(ConflictCodes))
        {
            EvidenceConsistencyTests.AssertConflict(cli, code);
            Assert.Contains("operation-evidence-conflict", CallOutcomeTests.Warnings(cli));
            McpQueryOutcomeTests.AssertResult(query, "completion_evidence_unavailable", isError: false, doNotRetry: true);
            Assert.Equal(code, query.DiagnosticCode);
            Assert.Null(query.Execution["disposition"]);
            Assert.Null(query.Execution["replay_guidance"]);
            Assert.Contains("operation-evidence-conflict", query.Warnings);
        }

        Assert.False(runs[1].Cli.Data["result"]!.AsObject().ContainsKey(Distance));
        Assert.Equal(6, server.MpCalls.Count);
    }
}
