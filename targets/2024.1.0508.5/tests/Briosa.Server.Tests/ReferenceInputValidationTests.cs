using System.Collections.Immutable;
using Briosa.Server.Operations;
using Briosa.Server.Operations.GdtOperations;
using Briosa.Server.Operations.ReportingOperations;
using Briosa.Server.Operations.UtilityOperations;
using Briosa.Server.Operations.Values;
using Briosa.Server.Operations.ViewControl;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Api = global::Briosa;
using Sweep = Briosa.Server.Tests.RequestValidationDetailTests;

namespace Briosa.Server.Tests;

public sealed class ReferenceInputValidationTests
{
    // Enumerate actual public request mappings, including optional wrappers and
    // lists assembled by individual operations. A single reference has no join.
    [Fact]
    public void EveryJoinedReferenceReportsTheExactUnrepresentableMember()
    {
        var families = new HashSet<Type>
        {
            typeof(Api.PointName), typeof(Api.VectorName), typeof(Api.CollectionGroupName),
            typeof(Api.CollectionVectorGroupName), typeof(Api.CollectionObjectName),
            typeof(Api.CollectionItemName), typeof(Api.CollectionInstrumentId)
        };
        var observed = new HashSet<Type>();
        var problems = new List<string>();
        foreach (var operation in Sweep.ImplementedOperations())
        {
            var baseline = Sweep.Baseline(operation, out var failure);
            Assert.True(baseline is not null, $"{operation.Descriptor.OperationId}: {failure}");
            foreach (var path in Sweep.Paths(baseline, ImmutableList<FieldDescriptor>.Empty, 0))
            {
                var field = path[^1];
                if (path.Count < 2 || field.FieldType != FieldType.String || !path[^2].IsRepeated ||
                    !families.Contains(field.ContainingType.ClrType))
                    continue;

                observed.Add(field.ContainingType.ClrType);
                var name = string.Join('.', path.Select(member => member.Name));
                foreach (var value in new[] { ":edge", "edge:", "a::b", "a:b" })
                {
                    var request = Sweep.Copy(baseline);
                    field.Accessor.SetValue(Sweep.Parent(request, path)!, value);
                    var error = Sweep.Build(operation, request).Exception;
                    if (value == "a:b" ? error is null :
                        error is RequestFieldViolation violation &&
                        violation.ToDetails(operation.Request) is { } details &&
                        details.FieldPath == name && details.Constraint == Api.RequestFieldConstraint.SupportedChoice)
                        continue;
                    problems.Add($"{operation.Descriptor.OperationId} {name}: {value} ({error?.GetType().Name ?? "accepted"})");
                }
            }
        }
        Assert.True(families.SetEquals(observed));
        Assert.True(problems.Count == 0, $"{problems.Count} unexpected mappings: {string.Join(", ", problems.Take(10))}");
    }

    [Theory]
    [InlineData("A::B", "C", "collection_name")]
    [InlineData("A", "B::C", "file_name")]
    [InlineData("A:", "B", "collection_name")]
    [InlineData(":A", "B", "collection_name")]
    [InlineData("A", ":B", "file_name")]
    [InlineData("A", "B:", "file_name")]
    public void EmbeddedReportNamesMustRemainDistinct(string collection, string file, string member)
    {
        var options = EmbeddedReport(collection, file);
        var error = Assert.Throws<RequestFieldViolation>(() =>
            ReportOutputOptionsMapper.WithDefault(options, "report_output_options"));
        Assert.Equal("report_output_options.embedded_file." + member, error.FieldPath);
        Assert.Equal(Api.RequestFieldConstraint.SupportedChoice, error.Constraint);
    }

    [Fact]
    public void SeparateNamesExternalPathsAndNonDestructiveBlankEntriesAreUnchanged()
    {
        var point = PointNameMapper.Required(new() { CollectionName = "C:", GroupName = ":G", TargetName = "P::1" }, "point");
        Assert.Equal(new WorkerPointNameValue("C:", ":G", "P::1"), point);
        Assert.Equal("A::B", CollectionObjectNameMapper.Required(new() { ObjectName = "A::B" }, "object").ObjectName);
        Assert.Equal("A:", CollectionItemNameMapper.Required(new() { ItemName = "A:" }, "item").ItemName);
        Assert.Equal("C:", CollectionInstrumentIdMapper.Required(new() { CollectionName = "C:", InstrumentId = 1 }, "instrument").CollectionName);

        const string path = @"C:\Reports\output.pdf:stream";
        var external = ReportOutputOptionsMapper.WithDefault(
            new() { OutputType = Api.ReportOutputType.SaReport, ExternalPath = path }, "options");
        Assert.Equal(path, external.ExternalPath);
        var embedded = ReportOutputOptionsMapper.WithDefault(EmbeddedReport("A:B", "C:D"), "options");
        Assert.Equal(new WorkerEmbeddedReportFileValue("A:B", "C:D"), embedded.EmbeddedFile);
        Assert.Equal(" ", Assert.Single(CollectionItemNameMapper.RequiredList([new() { ItemName = " " }], "items").Values).ItemName);
        Assert.Equal("", Assert.Single(CollectionObjectNameMapper.RequiredList([new()], "objects").Values).ObjectName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DatumAcceptsTheObjectDomainWithItsOriginalItemNumbers(bool set)
    {
        var shared = Enum.GetNames<Api.ObjectType>().ToHashSet(StringComparer.Ordinal);
        var rejected = 0;
        foreach (var type in Enum.GetValues<Api.ItemType>())
        {
            var datum = new Api.CollectionItemName { ItemName = "D", ItemType = type };
            if (type != Api.ItemType.Unspecified && shared.Contains(type.ToString()))
            {
                var value = Assert.IsType<WorkerCollectionItemNameValue>(Command(datum).InputArguments[0].Value);
                Assert.Equal((int)type, (int)value.ItemType);
            }
            else
            {
                var error = Assert.Throws<RequestFieldViolation>(() => Command(datum));
                Assert.Equal("datum.item_type", error.FieldPath);
                Assert.Equal(Api.RequestFieldConstraint.SupportedChoice, error.Constraint);
                if (type != Api.ItemType.Unspecified) ++rejected;
            }
        }
        Assert.Equal(16, rejected);
        Assert.Equal(WorkerItemTypeValue.Any, Assert.IsType<WorkerCollectionItemNameValue>(
            Command(new() { ItemName = "D" }).InputArguments[0].Value).ItemType);

        WorkerMpCommand Command(Api.CollectionItemName datum) => set
            ? SetDatumMeasurementsOperation.CreateCommand(SetDatum(datum))
            : GetDatumMeasurementsOperation.CreateCommand(new() { Datum = datum });
    }

    [Fact]
    public async Task InvalidReferencesAndBlankDeleteNamesNeverReachTheWorker()
    {
        var worker = new RecordingWorker();
        var host = await GrpcTestHost.StartAsync(worker, app =>
        {
            app.MapGrpcService<ViewControlService>();
            app.MapGrpcService<ReportingOperationsService>();
            app.MapGrpcService<GdtOperationsService>();
            app.MapGrpcService<UtilityOperationsService>();
        }).ConfigureAwait(true);
        await using var lifetime = host.ConfigureAwait(true);
        var view = new Api.ViewControl.ViewControlClient(host.Channel);
        var reports = new Api.ReportingOperations.ReportingOperationsClient(host.Channel);
        var gdt = new Api.GdtOperations.GdtOperationsClient(host.Channel);
        var utility = new Api.UtilityOperations.UtilityOperationsClient(host.Channel);
        var options = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(30));
        foreach (var (collection, group, invalid) in new[] { ("C:", "G", "collection_name"), ("C", ":G", "group_name") })
        {
            await Reject(view.ShowHidePointsAsync(new()
            {
                PointNames = { new Api.PointName { CollectionName = collection, GroupName = group, TargetName = "P" } }
            }, options).ResponseAsync, "point_names." + invalid);
        }
        await Reject(reports.GenerateQuickReportFromTabOrderAsync(new()
        {
            ReportOutputOptions = EmbeddedReport("A::B", "C")
        }, options).ResponseAsync, "report_output_options.embedded_file.collection_name");
        var template = Assert.Single(Sweep.ImplementedOperations(), operation =>
            operation.Request.ClrType == typeof(Api.DefineReportTemplateRequest));
        var request = Assert.IsType<Api.DefineReportTemplateRequest>(Sweep.Baseline(template, out _));
        request.ReportOutputOptions = EmbeddedReport("A", "B::C");
        await Reject(reports.DefineReportTemplateAsync(request, options).ResponseAsync, "report_output_options.embedded_file.file_name");

        var datum = new Api.CollectionItemName { ItemName = "D", ItemType = Api.ItemType.Event };
        await Reject(gdt.GetDatumMeasurementsAsync(new() { Datum = datum }, options).ResponseAsync, "datum.item_type");
        await Reject(gdt.SetDatumMeasurementsAsync(SetDatum(datum), options).ResponseAsync, "datum.item_type");
        foreach (var blank in new[] { "", "  ", "\t\u2003" })
        {
            await Reject(utility.DeleteItemsAsync(new()
            {
                ItemList = { new Api.CollectionItemName { ItemName = "A" }, new Api.CollectionItemName { ItemName = blank } }
            }, options).ResponseAsync, "item_list.item_name", Api.RequestFieldConstraint.NotBlank);
            await Reject(utility.DeleteObjectsAsync(new()
            {
                ObjectNames = { new Api.CollectionObjectName { ObjectName = "A" }, new Api.CollectionObjectName { ObjectName = blank } }
            }, options).ResponseAsync, "object_names.object_name", Api.RequestFieldConstraint.NotBlank);
        }

        async Task Reject(Task call, string path, Api.RequestFieldConstraint constraint = Api.RequestFieldConstraint.SupportedChoice)
        {
            var exception = await Assert.ThrowsAsync<RpcException>(() => call).ConfigureAwait(true);
            Assert.Empty(worker.Commands);
            Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
            var trailer = Assert.Single(exception.Trailers, entry => entry.Key == GrpcOperationOutcomeMapper.ErrorTrailerName);
            var failure = Api.OperationError.Parser.ParseFrom(trailer.ValueBytes);
            Assert.Equal(Api.ExecutionDisposition.NotStarted, failure.ExecutionDisposition);
            Assert.Equal("request-validation-failed", failure.DiagnosticCode);
            Assert.Equal(new Api.RequestValidationDetails { FieldPath = path, Constraint = constraint }, failure.RequestValidation);
        }
    }

    private static Api.ReportOutputOptions EmbeddedReport(string collection, string file) => new()
    {
        OutputType = Api.ReportOutputType.SaReport,
        EmbeddedFile = new() { CollectionName = collection, FileName = file }
    };

    private static Api.SetDatumMeasurementsRequest SetDatum(Api.CollectionItemName datum) => new()
    {
        Datum = datum,
        PointNames = { new Api.PointName { CollectionName = "C", GroupName = "G", TargetName = "P" } },
        CloudNames = { new Api.CollectionObjectName { CollectionName = "C", ObjectName = "Cloud" } }
    };
}
