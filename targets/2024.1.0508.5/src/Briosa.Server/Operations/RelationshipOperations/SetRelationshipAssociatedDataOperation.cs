using Briosa.Server.Operations.Values;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.RelationshipOperations;

internal static class SetRelationshipAssociatedDataOperation
{
    public static OperationDescriptor Descriptor { get; } = new(
        "relationship_operations.set_relationship_associated_data", "Set Relationship Associated Data",
        "briosa.RelationshipOperations", "SetRelationshipAssociatedData",
        "/briosa.RelationshipOperations/SetRelationshipAssociatedData",
        "state_mutation", Api.OperationExecutionScope.GlobalStateMutation, Api.ReplaySafety.Unsafe, []);

    public static IReadOnlyList<OperationOutputContract> OutputContracts { get; } = [];

    public static WorkerMpCommand CreateCommand(Api.SetRelationshipAssociatedDataRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var inputs = new List<WorkerMpInputArgument>
        {
            new("Relationship Name", WorkerMpValueKind.CollectionItemName,
                CollectionItemNameMapper.Required(
                    request.RelationshipName, "relationship_name", WorkerItemTypeValue.Relationship),
                "SetCollectionObjectNameArg2")
        };

        // #556: at least one list is needed. The four lists are not a oneof, so the
        // violation names the first of them, as it did when all four were required.
        if (request.IndividualPoints is null && request.PointGroups is null &&
            request.PointClouds is null && request.Objects is null)
        {
            throw RequestFieldViolation.Required("individual_points");
        }

        // #556: an absent list skips its setter. Probe 47 (licensed session 5, both targets)
        // sent one list with the other three setters skipped, and SA returned MP code 2 for
        // Individual Points, for Point Groups and for Point Clouds. A list that is present
        // without entries is still rejected: no record shows SA accepting an empty list.
        if (request.IndividualPoints is { } individualPoints)
        {
            inputs.Add(new("Individual Points", WorkerMpValueKind.PointNameList,
                PointNameMapper.RequiredList(individualPoints.Values, "individual_points.values"), "SetPointNameRefListArg"));
        }

        if (request.PointGroups is { } pointGroups)
        {
            inputs.Add(new("Point Groups", WorkerMpValueKind.CollectionObjectNameList,
                CollectionObjectNameMapper.RequiredList(pointGroups.Values, "point_groups.values"), "SetCollectionObjectNameRefListArg"));
        }

        if (request.PointClouds is { } pointClouds)
        {
            inputs.Add(new("Point Clouds", WorkerMpValueKind.CollectionObjectNameList,
                CollectionObjectNameMapper.RequiredList(pointClouds.Values, "point_clouds.values"), "SetCollectionObjectNameRefListArg"));
        }

        if (request.Objects is { } objects)
        {
            inputs.Add(new("Objects", WorkerMpValueKind.CollectionObjectNameList,
                CollectionObjectNameMapper.RequiredList(objects.Values, "objects.values"), "SetCollectionObjectNameRefListArg"));
        }

        inputs.Add(new("Ignore Empty Arguments?", WorkerMpValueKind.Logical,
            new WorkerBooleanValue(!request.HasIgnoreEmptyArguments || request.IgnoreEmptyArguments), "SetBoolArg"));
        return new(Descriptor.OperationId, Descriptor.MpStep, inputs, []);
    }

    public static Api.SetRelationshipAssociatedDataResult CreateResult(SuccessfulOperationExecution completed) =>
        new() { Execution = completed.Details };
}
