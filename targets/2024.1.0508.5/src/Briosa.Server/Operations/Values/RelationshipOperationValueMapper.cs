using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.Server.Operations.Values;

internal static class RelationshipOperationValueMapper
{
    public static WorkerCollectionItemNameListValue RequiredRelationships(
        IReadOnlyList<Api.CollectionItemName> values, string field) =>
        CollectionItemNameMapper.RequiredList(values, field, WorkerItemTypeValue.Relationship, itemNameRequired: true);

    public static WorkerAutoFilterProximitySettingsValue RequiredProximity(
        Api.FilterProximitySettings? value, string field)
    {
        if (value is null)
            throw RequestFieldViolation.Required(field);

        // Every member is required. A present 0 or false is sent as given.
        T Member<T>(bool present, T member, string name) =>
            present ? member : throw RequestFieldViolation.Required(RequestFieldViolation.Path(field, name));
        int Mode(bool present, Api.OffsetDirectionType mode, string name) =>
            OffsetMode(Member(present, mode, name), RequestFieldViolation.Path(field, name));

        return new(
            Member(value.HasSurfaceInclusionProximity, value.SurfaceInclusionProximity, "surface_inclusion_proximity"),
            Member(value.HasEdgeExclusionProximity, value.EdgeExclusionProximity, "edge_exclusion_proximity"),
            Member(value.HasPlanarInclusionProximity, value.PlanarInclusionProximity, "planar_inclusion_proximity"),
            Member(value.HasPlanarExclusionProximity, value.PlanarExclusionProximity, "planar_exclusion_proximity"),
            Member(value.HasRadialInclusionProximity, value.RadialInclusionProximity, "radial_inclusion_proximity"),
            Member(value.HasGeometryExtractionTolerance, value.GeometryExtractionTolerance, "geometry_extraction_tolerance"),
            Mode(value.HasSurfaceProximityMode, value.SurfaceProximityMode, "surface_proximity_mode"),
            Mode(value.HasPlanarProximityMode, value.PlanarProximityMode, "planar_proximity_mode"),
            Mode(value.HasRadialProximityMode, value.RadialProximityMode, "radial_proximity_mode"),
            Member(value.HasProjectToPlane, value.ProjectToPlane, "project_to_plane"),
            Member(value.HasAssertPlaneBoundaries, value.AssertPlaneBoundaries, "assert_plane_boundaries"));
    }

    public static WorkerMpValue RequiredOffsetDirection(Api.OffsetDirectionType? value, string field)
    {
        if (value is null)
            throw RequestFieldViolation.Required(field);
        if (value == Api.OffsetDirectionType.Unspecified || !Enum.IsDefined(value.Value))
            throw RequestFieldViolation.SupportedChoice(field);
        return WorkerChoiceFactory.FromOrdinal(WorkerMpValueKind.OffsetDirectionType, (int)value.Value - 1);
    }

    public static WorkerFitDegreeOfFreedomOptionsValue RequiredMotion(Api.FitDofOptions? value, string field)
    {
        if (value is null)
            throw RequestFieldViolation.Required(field);

        return new(value.AllowX, value.AllowY, value.AllowZ,
            value.AllowRx, value.AllowRy, value.AllowRz, value.RotateAboutCentroid);
    }

    public static WorkerTextValue Solver(Api.SolverMode? value, string fieldName)
    {
        var mode = value ?? Api.SolverMode.GaussNewton;
        return new(mode switch
        {
            Api.SolverMode.GaussNewton => "Gauss-Newton",
            Api.SolverMode.LevenbergMarquardt => "Levenberg-Marquardt",
            Api.SolverMode.GaussNewtonWithGradientSearch => "Gauss-Newton /w Gradient Search",
            Api.SolverMode.DirectSearch => "Direct Search",
            _ => throw RequestFieldViolation.SupportedChoice(fieldName)
        });
    }

    private static int OffsetMode(Api.OffsetDirectionType value, string field)
    {
        if (value == Api.OffsetDirectionType.Unspecified || !Enum.IsDefined(value))
            throw RequestFieldViolation.SupportedChoice(field);
        return (int)value - 1;
    }
}
