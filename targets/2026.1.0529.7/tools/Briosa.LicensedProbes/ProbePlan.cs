using System.Globalization;
using System.Text;
using Briosa.Server.Operations;
using Briosa.Server.Security;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Google.Protobuf;
using Microsoft.Extensions.Configuration;
using Api = global::Briosa;
using RadialProjection = Briosa.Server.Operations.ConstructionOperations.ConstructPointsAtProjectionOnSurfacesRadialFromWcfAxisOperation;

namespace Briosa.LicensedProbes;

/// <summary>
/// A validated, ordered, immutable list of steps for one phase: the probes the operator
/// selected, or else every probe that is not opt-in, less any probes the operator
/// excluded. Guard and fixture setup steps are never excluded.
/// </summary>
internal sealed class ProbePlan
{
    public const string ExclusionReason = "reason not recorded by harness";

    private ProbePlan(
        ProbePhase phase,
        IReadOnlyList<ProbeStep> catalogSteps,
        IReadOnlySet<string> excludedStepIds,
        IReadOnlyList<int> excludedProbes,
        bool placeholderFixtures,
        InteractionModeSettings interactionMode,
        bool interactionModeRestoreOnly,
        IReadOnlyList<int> selectedProbes,
        IReadOnlySet<string>? fixtureMissingStepIds = null)
    {
        Phase = phase;
        CatalogSteps = catalogSteps;
        ExcludedStepIds = excludedStepIds;
        ExcludedProbes = excludedProbes;
        FixtureMissingStepIds = fixtureMissingStepIds ?? new HashSet<string>(StringComparer.Ordinal);
        Steps = [.. catalogSteps.Where(step => !excludedStepIds.Contains(step.Id) && !FixtureMissingStepIds.Contains(step.Id))];
        PlaceholderFixtures = placeholderFixtures;
        InteractionMode = interactionMode;
        InteractionModeRestoreOnly = interactionModeRestoreOnly;
        SelectedProbes = selectedProbes;
    }

    public ProbePhase Phase { get; }

    public InteractionModeSettings InteractionMode { get; }

    /// <summary>The recovery plan: only the probe 25 restore step.</summary>
    public bool InteractionModeRestoreOnly { get; }

    /// <summary>A step that runs changes SA's persisted interaction mode (probes 25 to 29).</summary>
    public bool SetsInteractionMode =>
        Steps.Any(static step => ReferenceEquals(step.Operation, ProbeOperations.SetInteractionMode));

    /// <summary>The steps that run, in order. Excluded steps are never sent.</summary>
    public IReadOnlyList<ProbeStep> Steps { get; }

    /// <summary>Every step the plan was built from (the selected or default probes) in order, including excluded ones.</summary>
    public IReadOnlyList<ProbeStep> CatalogSteps { get; }

    public IReadOnlySet<string> ExcludedStepIds { get; }

    /// <summary>
    /// Steps whose manual fixture the supplied manifest omits (#402). They are recorded as
    /// fixture-missing and never sent; a missing fixture is never a pass.
    /// </summary>
    public IReadOnlySet<string> FixtureMissingStepIds { get; }

    /// <summary>The manifest keys whose absence removed steps from this plan, in catalog order.</summary>
    public IReadOnlyList<string> MissingFixtures =>
        [.. CatalogSteps.Where(IsFixtureMissing).Select(static step => step.RequiredFixture!).Distinct(StringComparer.Ordinal)];

    /// <summary>Probe numbers the operator excluded, ascending.</summary>
    public IReadOnlyList<int> ExcludedProbes { get; }

    /// <summary>Probe numbers the operator selected with --probe, ascending; empty for the default plan.</summary>
    public IReadOnlyList<int> SelectedProbes { get; }

    /// <summary>The planned stall step that ends this plan (#313), or null.</summary>
    public ProbeStep? StallStep => Steps.Count > 0 && Steps[^1].ExpectedStall is not null ? Steps[^1] : null;

    /// <summary>
    /// The server setting Briosa:SpatialAnalyzer:InteractionMode the public phase needs:
    /// Silent for probe 29, otherwise Unchanged, so that only the plan's own steps set the mode.
    /// </summary>
    public string ServerInteractionModeSetting => ServerSetting(Steps) is { } mode
        ? InteractionModeSettings.ModeName(mode)
        : UnchangedSetting;

    /// <summary>The server sets SA Interaction Mode to Silent at Connect (probe 29).</summary>
    public bool ServerSetsSilent => ServerSetting(Steps) == Api.SaInteractionMode.Silent;

    // The setting's default: the server never sets the mode.
    public const string UnchangedSetting = "Unchanged";

    /// <summary>The server argument for <see cref="ServerInteractionModeSetting"/>; none in the worker phase, which has no server.</summary>
    public IReadOnlyList<string> ServerSettingArguments => Phase == ProbePhase.PublicApi
        ? [$"--{SpatialAnalyzerConnectionOptions.InteractionModeKey}={ServerInteractionModeSetting}"]
        : [];

    public bool PlaceholderFixtures { get; }

    public bool IsExcluded(ProbeStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return ExcludedStepIds.Contains(step.Id);
    }

    public bool IsFixtureMissing(ProbeStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return FixtureMissingStepIds.Contains(step.Id);
    }

    /// <summary>The statement every output carries when probes were excluded.</summary>
    public static string ExclusionStatement(IReadOnlyList<int> excludedProbes)
    {
        ArgumentNullException.ThrowIfNull(excludedProbes);
        var probes = string.Join(", ", excludedProbes.Select(static probe => "#" + probe.ToString(CultureInfo.InvariantCulture)));
        return $"Excluded by operator: {probes} — {ExclusionReason}";
    }

    public IReadOnlyList<string> FullyQualifiedMethods =>
        [.. Steps.Select(static step => step.Operation.FullyQualifiedMethod).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The usual public plan includes device operations. The isolated public
    /// checks need only the standard profile and any override their steps require.
    /// </summary>
    public const string ServerAdmissionProfile = "device";

    /// <summary>
    /// The server command-line arguments that admit what the public phase sends:
    /// the selected profile plus one per-operation <c>allow</c>
    /// override for each probed operation that profile does not admit with the
    /// probe's own request (for example an operator-guided selector, or a request
    /// that opts into a dialog). No setting can admit an exclusive workflow or a
    /// request that leaves device work running, so a plan that needs one is refused.
    /// </summary>
    public IReadOnlyList<string> ServerAdmissionArguments => CreateServerAdmissionArguments(
        [.. Steps.Select(static step => (step.Operation.FullyQualifiedMethod, (IMessage?)step.Request))],
        Steps.Any(static step => step.Probe is ProbeCatalog.SingleObjectSelectProbe or ProbeCatalog.FramePointProbe or
            ProbeCatalog.AssociatedDataPartialReadProbe)
            ? OperationAdmissionProfile.Standard.Name
            : ServerAdmissionProfile);

    public static ProbePlan Create(ProbePhase phase, FixtureManifest manifest) => Create(phase, manifest, []);

    public static ProbePlan Create(ProbePhase phase, FixtureManifest manifest, IReadOnlyCollection<int> excludedProbes) =>
        Create(phase, manifest, excludedProbes, InteractionModeSettings.Placeholder);

    /// <summary>
    /// Builds the phase plan: the selected probes, or with no selection every probe that
    /// is not opt-in, less the excluded probes. A selection or exclusion that is not in
    /// this phase, splits a step serving several probes, drops a prerequisite of a
    /// remaining step, or leaves no probe is refused with <see cref="ProbeUsageException"/>,
    /// and so is a selection combined with an exclusion.
    /// </summary>
    public static ProbePlan Create(
        ProbePhase phase,
        FixtureManifest manifest,
        IReadOnlyCollection<int> excludedProbes,
        InteractionModeSettings interactionMode,
        IReadOnlyCollection<int>? selectedProbes = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(excludedProbes);
        ArgumentNullException.ThrowIfNull(interactionMode);
        manifest.Validate();
        var selected = (selectedProbes ?? []).Distinct().Order().ToList();
        if (selected.Count > 0 && excludedProbes.Count > 0)
        {
            throw new ProbeUsageException("--probe and --exclude-probe cannot be combined; name only the probes to run.");
        }

        var axisCheck = selected.Any(static number => number is 58 or 59);
        if (axisCheck && selected.Count != 1)
        {
            throw new ProbeUsageException("Run each axis check alone on a fresh scratch job.");
        }

        var partialRead = selected.Contains(60);
        if (partialRead && selected.Count != 1)
        {
            throw new ProbeUsageException("Run the public associated data read alone (--probe 60) on a fresh scratch job.");
        }

        var unsignedRadialCheck = selected.Contains(61);
        if (unsignedRadialCheck && selected.Count != 1)
        {
            throw new ProbeUsageException($"Run the unsigned radial check alone (--probe {ProbeCatalog.UnsignedRadialProbe}) on a fresh scratch job.");
        }

        var available = selected switch
        {
            [58 or 59] => ProbeCatalog.CreateAxisCheck(phase),
            [60] when phase == ProbePhase.PublicApi => ProbeCatalog.CreateAssociatedDataPartialRead(),
            [61] => ProbeCatalog.CreateUnsignedRadialCheck(phase),
            _ => ProbeCatalog.Create(phase, manifest, interactionMode)
        };
        var catalog = SelectSteps(phase, available, selected);
        Validate(phase, catalog);

        // The stall leaves no step to restore another mode afterwards, and #313 asks for SA in Manual.
        if (catalog.Any(static step => step.ExpectedStall is not null) && interactionMode.Restore != Api.SaInteractionMode.Manual)
        {
            throw new ProbeUsageException(
                $"A stall probe runs with SA in Manual and ends its run, so nothing could restore another mode; use {ProbeOptions.RestoreModeOption} manual.");
        }

        var probes = excludedProbes.Distinct().Order().ToList();
        var excluded = SelectExcludedSteps(phase, catalog, probes);

        // A step whose manual fixture the manifest omits is never sent (#402). The placeholder
        // manifest supplies every key, so a dry run without a manifest shows every step.
        var missing = catalog
            .Where(step => step.RequiredFixture is { } key && !excluded.Contains(step.Id) && !manifest.Supplies(key))
            .Select(static step => step.Id)
            .ToHashSet(StringComparer.Ordinal);
        var plan = new ProbePlan(phase, catalog, excluded, probes, manifest.IsPlaceholder, interactionMode, interactionModeRestoreOnly: false, selected,
            missing);

        // The remaining plan must satisfy every invariant the full plan does.
        Validate(phase, plan.Steps);
        if (phase == ProbePhase.PublicApi)
        {
            // Fails closed when a public probe needs an exclusive workflow.
            _ = plan.ServerAdmissionArguments;
        }

        return plan;
    }

    /// <summary>
    /// The recovery plan after a session stopped between probe 25's Silent and restore
    /// steps: it only restores SA Interaction Mode, on a clean SA, in either phase.
    /// </summary>
    public static ProbePlan CreateInteractionModeRestore(ProbePhase phase, InteractionModeSettings interactionMode)
    {
        ArgumentNullException.ThrowIfNull(interactionMode);
        var steps = ProbeCatalog.CreateInteractionModeRestore(phase, interactionMode);
        Validate(phase, steps);
        var plan = new ProbePlan(phase, steps, new HashSet<string>(StringComparer.Ordinal), [], placeholderFixtures: false,
            interactionMode, interactionModeRestoreOnly: true, selectedProbes: []);
        if (phase == ProbePhase.PublicApi)
        {
            _ = plan.ServerAdmissionArguments;
        }

        return plan;
    }

    /// <summary>
    /// A plan over explicit steps with no exclusions, validated like a catalog plan.
    /// Portable tests use it for step options that no current catalog step sets, such
    /// as a before-dispatch checkpoint or a step's own client deadline.
    /// </summary>
    internal static ProbePlan FromSteps(ProbePhase phase, IReadOnlyList<ProbeStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        Validate(phase, steps);
        return new ProbePlan(phase, steps, new HashSet<string>(StringComparer.Ordinal), [], placeholderFixtures: true,
            InteractionModeSettings.Placeholder, interactionModeRestoreOnly: false, selectedProbes: []);
    }

    /// <summary>
    /// The catalog steps a plan is built from. With no selection, every probe that is not
    /// opt-in (<see cref="ProbeCatalog.OptInProbeNumbers"/>); with one, only the selected
    /// probes. Guard and fixture setup steps are always kept, except a setup step that
    /// prepares named probes only (<see cref="ProbeStep.PreparesProbes"/>): it is kept when
    /// one of those probes is in the plan.
    /// </summary>
    internal static IReadOnlyList<ProbeStep> SelectSteps(ProbePhase phase, IReadOnlyList<ProbeStep> catalog, IReadOnlyList<int> selectedProbes)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(selectedProbes);
        if (selectedProbes.Count == 0)
        {
            static bool InDefaultPlan(string probe) => !ProbeCatalog.OptInProbeNumbers.Contains(probe, StringComparer.Ordinal);
            return [.. catalog.Where(static step => IsProbeOrCheck(step)
                ? ExpandProbe(step.Probe).All(InDefaultPlan)
                : PreparesPlannedProbe(step, InDefaultPlan))];
        }

        var selected = selectedProbes.Select(static probe => probe.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
        foreach (var probe in selected)
        {
            if (!catalog.Any(step => IsProbeOrCheck(step) && ExpandProbe(step.Probe).Contains(probe, StringComparer.Ordinal)))
            {
                throw new ProbeUsageException(
                    $"Probe #{probe} has no steps in the {PhaseName(phase)} phase; --probe accepts only probes of the selected phase.");
            }
        }

        var kept = new List<ProbeStep>();
        foreach (var step in catalog)
        {
            if (!IsProbeOrCheck(step))
            {
                if (PreparesPlannedProbe(step, selected.Contains))
                {
                    kept.Add(step);
                }

                continue;
            }

            var served = ExpandProbe(step.Probe).ToList();
            var hits = served.Count(selected.Contains);
            if (hits == 0)
            {
                continue;
            }

            if (hits != served.Count)
            {
                throw new ProbeUsageException(
                    $"Step '{step.Id}' serves probes {string.Join(" and ", served.Select(static p => $"#{p}"))} together; select all of them or none.");
            }

            kept.Add(step);
        }

        var keptIds = kept.Select(static step => step.Id).ToHashSet(StringComparer.Ordinal);
        var byId = catalog.ToDictionary(static step => step.Id, StringComparer.Ordinal);
        foreach (var step in kept)
        {
            foreach (var prerequisite in step.Prerequisites.Where(prerequisite => !keptIds.Contains(prerequisite)))
            {
                var owner = ExpandProbe(byId[prerequisite].Probe).ToList();
                throw new ProbeUsageException(
                    $"Step '{step.Id}' needs '{prerequisite}' of probe {string.Join(" and ", owner.Select(static p => $"#{p}"))}; " +
                    $"also select it (--probe {string.Join(" --probe ", owner)}).");
            }
        }

        // The opt-in rules that validation enforces, as the operator's usage errors.
        var stalls = kept.Where(static step => step.ExpectedStall is not null).Select(static step => $"#{step.Probe}").ToList();
        if (stalls.Count > 1)
        {
            throw new ProbeUsageException(
                $"Probes {string.Join(" and ", stalls)} each end their run in a planned stall; select one of them per run.");
        }

        var setting = kept.FirstOrDefault(static step => step.ServerInteractionMode is not null);
        if (setting is { ServerInteractionMode: { } mode } &&
            kept.Any(step => IsProbeOrCheck(step) && step.ServerInteractionMode != mode))
        {
            throw new ProbeUsageException(
                $"Probe #{setting.Probe} needs the server setting {SpatialAnalyzerConnectionOptions.InteractionModeKey}={InteractionModeSettings.ModeName(mode)}; " +
                $"run it alone (--probe {setting.Probe}).");
        }

        var probes = kept.Where(IsProbeOrCheck).SelectMany(static step => ExpandProbe(step.Probe)).Distinct(StringComparer.Ordinal).ToList();
        if (probes.Contains(ProbeCatalog.AssociatedDataReadProbe, StringComparer.Ordinal) && probes.Count > 1)
        {
            throw new ProbeUsageException("Run the associated-data getter check alone (--probe 56) on a fresh fixture.");
        }

        if (probes.Contains(ProbeCatalog.SingleObjectSelectProbe, StringComparer.Ordinal) && probes.Count > 1)
        {
            throw new ProbeUsageException(
                $"Run the single-object runtime select check alone (--probe {ProbeCatalog.SingleObjectSelectProbe}) on a fresh scratch job.");
        }

        if (probes.Contains(ProbeCatalog.RunsAloneProbe, StringComparer.Ordinal) && probes.Count > 1)
        {
            throw new ProbeUsageException(
                $"Probe #{ProbeCatalog.RunsAloneProbe} can end its run in a result-mapping failure, which stops the run; " +
                $"run it alone (--probe {ProbeCatalog.RunsAloneProbe}).");
        }

        return kept;
    }

    /// <summary>The identifiers of the probe, variant, and check steps an exclusion removes.</summary>
    internal static IReadOnlySet<string> SelectExcludedSteps(
        ProbePhase phase, IReadOnlyList<ProbeStep> catalog, IReadOnlyList<int> excludedProbes)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(excludedProbes);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        if (excludedProbes.Count == 0)
        {
            return removed;
        }

        var excluded = excludedProbes.Select(static probe => probe.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
        foreach (var probe in excluded)
        {
            if (!catalog.Any(step => IsProbeOrCheck(step) && ExpandProbe(step.Probe).Contains(probe, StringComparer.Ordinal)))
            {
                throw new ProbeUsageException(
                    $"Probe #{probe} has no steps in the {PhaseName(phase)} phase; --exclude-probe accepts only probes of the selected phase.");
            }
        }

        foreach (var step in catalog)
        {
            // Guard and fixture setup steps are never excluded.
            if (!IsProbeOrCheck(step))
            {
                continue;
            }

            var served = ExpandProbe(step.Probe).ToList();
            var hits = served.Count(excluded.Contains);
            if (hits == 0)
            {
                continue;
            }

            if (hits != served.Count)
            {
                throw new ProbeUsageException(
                    $"Step '{step.Id}' serves probes {string.Join(" and ", served.Select(static p => $"#{p}"))} together; exclude all of them or none.");
            }

            removed.Add(step.Id);
        }

        var byId = catalog.ToDictionary(static step => step.Id, StringComparer.Ordinal);
        foreach (var step in catalog.Where(step => !removed.Contains(step.Id)))
        {
            foreach (var prerequisite in step.Prerequisites.Where(removed.Contains))
            {
                var owner = string.Join(" and ", ExpandProbe(byId[prerequisite].Probe).Select(static p => $"#{p}"));
                var dependent = string.Join(" and ", ExpandProbe(step.Probe).Select(static p => $"#{p}"));
                throw new ProbeUsageException(
                    $"Excluding probe {owner} would remove '{prerequisite}', a prerequisite of remaining step '{step.Id}'" +
                    (dependent.Length > 0
                        ? $"; also exclude probe {dependent} (--exclude-probe {string.Join(" --exclude-probe ", ExpandProbe(step.Probe))}) or do not exclude {owner}."
                        : "; that exclusion is not allowed."));
            }
        }

        if (!catalog.Any(step => IsProbeOrCheck(step) && !removed.Contains(step.Id)))
        {
            throw new ProbeUsageException($"The exclusions leave no probe in the {PhaseName(phase)} phase.");
        }

        return removed;
    }

    private static bool IsProbeOrCheck(ProbeStep step) => step.Kind is ProbeStepKind.Probe or ProbeStepKind.Check;

    // A guard or setup step stays in every plan, except a setup step that prepares named
    // probes only: it stays when the plan holds one of them.
    private static bool PreparesPlannedProbe(ProbeStep step, Func<string, bool> planned) =>
        step.PreparesProbes.Count == 0 || step.PreparesProbes.Any(planned);

    internal static IReadOnlyList<string> CreateServerAdmissionArguments(
        IReadOnlyList<(string Method, IMessage? Request)> requests,
        string profileName = ServerAdmissionProfile)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var operations = SpatialAnalyzerApi.Operations.ToDictionary(
            static operation => operation.FullyQualifiedMethod, StringComparer.Ordinal);
        var profile = OperationPolicy.Create(PolicyConfiguration(profileName, []), SpatialAnalyzerApi.Operations);
        var overrides = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (method, request) in requests)
        {
            if (!operations.TryGetValue(method, out var operation))
            {
                throw new InvalidOperationException($"Probe RPC '{method}' is not a registered operation.");
            }

            // Decide the probe's own request, as the server will.
            var decision = profile.EvaluateRequest(operation.OperationId, request);
            if (decision.Kind == OperationPolicyDecisionKind.Allowed)
            {
                continue;
            }

            if (decision.DiagnosticCode is not ("operation-policy-denied" or "operation-option-denied") ||
                !decision.PolicyRule.EndsWith($"profile.{profileName}", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Probe operation '{operation.OperationId}' cannot be admitted ({decision.DiagnosticCode}).");
            }

            overrides[$"{OperationPolicy.OverridesKey}:{operation.OperationId.Replace('.', ':')}"] =
                OperationPolicy.AllowValue;
        }

        // Prove the arguments admit every probed request before anyone uses them.
        var admitted = OperationPolicy.Create(PolicyConfiguration(profileName, overrides), SpatialAnalyzerApi.Operations);
        if (requests.Any(step => admitted.EvaluateRequest(
                operations[step.Method].OperationId, step.Request).Kind != OperationPolicyDecisionKind.Allowed))
        {
            throw new InvalidOperationException("The probe admission settings do not admit every probed request.");
        }

        return
        [
            $"--{OperationPolicy.ProfileKey}={profileName}",
            .. overrides
                .Select(static setting => $"--{setting.Key}={setting.Value}")
                .Order(StringComparer.Ordinal)
        ];
    }

    private static IConfiguration PolicyConfiguration(
        string profileName, IEnumerable<KeyValuePair<string, string?>> overrides) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(
                overrides.Prepend(new(OperationPolicy.ProfileKey, profileName)))
            .Build();

    /// <summary>Enforces the session safety invariants before anything can connect.</summary>
    public static void Validate(ProbePhase phase, IReadOnlyList<ProbeStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        Require(steps.Count > 0, "A probe plan must contain steps.");
        Require(steps.Select(static step => step.Id).Distinct(StringComparer.Ordinal).Count() == steps.Count,
            "Probe step identifiers must be unique.");

        if (steps.Any(static step => step.Probe is ProbeCatalog.FramePointProbe or ProbeCatalog.RadialProbe))
        {
            ProbeCatalog.ValidateAxisCheck(phase, steps);
        }

        if (steps.Any(static step => step.Probe == ProbeCatalog.AssociatedDataPartialReadProbe))
        {
            ProbeCatalog.ValidateAssociatedDataPartialRead(phase, steps);
        }

        if (steps.Any(static step => step.Probe == ProbeCatalog.UnsignedRadialProbe))
        {
            ProbeCatalog.ValidateUnsignedRadialCheck(phase, steps);
        }

        // A stall step ends its run on purpose (#313): it is the plan's only stall and its
        // last step, so nothing can ever be sent after a stall.
        Require(steps.Count(static step => step.ExpectedStall is not null) <= 1 && steps.Take(steps.Count - 1).All(static step => step.ExpectedStall is null),
            "A stall step must be the plan's only stall step and its last step.");

        // Probe 29 needs the server setting Silent, which would change every other probe's
        // conditions, so its run holds no other probe. The server sets Silent at Connect.
        var setting = ServerSetting(steps);
        if (setting is not null)
        {
            Require(phase == ProbePhase.PublicApi, "A step needs a server setting, and the worker phase has no server.");
            Require(steps.Where(IsProbeOrCheck).All(step => step.ServerInteractionMode == setting),
                "A plan whose server needs another interaction mode setting holds no other probe.");
        }

        var created = new HashSet<string>(StringComparer.Ordinal);
        var earlier = new HashSet<string>(StringComparer.Ordinal);
        var byId = steps.ToDictionary(static step => step.Id, StringComparer.Ordinal);
        var silent = setting == Api.SaInteractionMode.Silent;
        var jsonFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dataFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exportedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lastHighlight = new Dictionary<string, ProbeStep>(StringComparer.Ordinal);
        var prefixSet = false;
        var activeCollectionChanged = false;
        foreach (var step in steps)
        {
            Require(step.Phase == phase, $"Step '{step.Id}' belongs to another phase.");
            Require(step.Acceptable != ProbeOutcomes.None || step.ExpectedStall is not null, $"Step '{step.Id}' accepts no outcome.");
            Require(step.ClientTimeout is null || (step.ClientTimeout > TimeSpan.Zero && step.ClientTimeout <= MaximumClientTimeout),
                $"Step '{step.Id}' has a client deadline outside the reviewed range.");

            // A stall step accepts nothing but its stall, touches no fixture, and has the
            // operator check SA before and after it under its own declared deadline.
            if (step.ExpectedStall is not null)
            {
                Require(step.Kind == ProbeStepKind.Probe && step.Acceptable == ProbeOutcomes.None && step.Requirement is null &&
                    step.CreatesFixture is null && step.DestructiveTarget is null && step.ServerInteractionMode is null,
                    $"Step '{step.Id}' is a stall step; it accepts only its stall and creates or destroys nothing.");
                Require(step.Checkpoints == (OperatorCheckpoint.Before | OperatorCheckpoint.After) && step.ClientTimeout is not null,
                    $"Step '{step.Id}' is a stall step; it needs checkpoints before and after it and its own client deadline.");
            }

            // SA keeps its interaction mode across restarts and has no getter, so a step
            // that sets it is a control whose failure stops the session.
            if (step.Request is Api.SetInteractionModeRequest mode)
            {
                Require(step.Kind == ProbeStepKind.Probe && step.Variant.Kind == VariantKind.Shipped &&
                    step.Acceptable == ProbeOutcomes.Succeeded && step.Checkpoints.HasFlag(OperatorCheckpoint.After),
                    $"Step '{step.Id}' changes SA Interaction Mode; it must be a shipped control the operator checks afterwards.");
                silent = mode.SaInteractionMode == Api.SaInteractionMode.Silent;
            }

            // A step's control or before-count must run earlier in the same session.
            Require(step.Prerequisites.All(earlier.Contains),
                $"Step '{step.Id}' has a prerequisite that does not run before it.");

            // A manual-fixture step depends only on steps that need no manual fixture or the
            // same one, so a missing fixture removes whole blocks and never a prerequisite.
            Require(step.RequiredFixture is null || FixtureKeysKnown.Contains(step.RequiredFixture),
                $"Step '{step.Id}' needs an unknown fixture.");
            Require(step.Kind is ProbeStepKind.Probe or ProbeStepKind.Check || step.RequiredFixture is null,
                $"Step '{step.Id}' is a guard or setup step and cannot depend on a manual fixture.");
            Require(step.Prerequisites.All(prerequisite => byId[prerequisite].RequiredFixture is null ||
                    string.Equals(byId[prerequisite].RequiredFixture, step.RequiredFixture, StringComparison.Ordinal)),
                $"Step '{step.Id}' depends on a step that needs a different manual fixture.");

            // Only determinate outcomes can be accepted; completion-unknown kinds have no flag.
            Require((step.Acceptable & ~ProbeOutcomes.AnyDeterminateSdkOutcome) == ProbeOutcomes.None,
                $"Step '{step.Id}' accepts an outcome outside the determinate set.");

            // Building the command runs the shipped mapper and applies the variant;
            // an invalid request or variant fails here, never against SpatialAnalyzer.
            var command = step.Command;
            Require(command.StepName.Length > 0, $"Step '{step.Id}' has no MP step.");

            if (phase == ProbePhase.PublicApi)
            {
                Require(step.Variant.Kind == VariantKind.Shipped,
                    $"Step '{step.Id}' varies the shipped sequence; only the worker phase may do that.");
            }
            else
            {
                Require(!step.Operation.IsDestructive && step.DestructiveTarget is null,
                    $"Step '{step.Id}' is destructive; the worker phase never runs destructive operations.");
                Require(!step.RequiresOperator, $"Step '{step.Id}' needs an operator; the worker phase cannot run an interactive MP step.");
            }

            if (step.Kind != ProbeStepKind.Probe)
            {
                Require(step.Variant.Kind == VariantKind.Shipped, $"Step '{step.Id}' varies a non-probe sequence.");
            }

            // A variant is the question itself: every determinate SDK outcome is an
            // answer. An outcome whose completion is unknown is never an answer, except
            // the stall a stall step plans to end in.
            if (step.Variant.Kind != VariantKind.Shipped)
            {
                Require(step.ExpectedStall is not null || step.Acceptable == ProbeOutcomes.AnyDeterminateSdkOutcome,
                    $"Step '{step.Id}' must record every determinate outcome of its variant.");
            }

            // Probe 49: one entry of the one reviewed list, typed Relationship or Feature Check.
            if (step.Variant.Kind == VariantKind.ReplaceListEntryItemType)
            {
                Require(RetypeApproved(command.OperationId, step.Variant),
                    $"Step '{step.Id}' retypes a list entry outside the reviewed operation, label, or item types.");
            }

            // Probe 47: several setters skipped in one step, only among the four list setters of
            // Set Relationship Associated Data.
            if (step.Variant.AlsoOmitted.Count > 0)
            {
                Require(SeveralOmittedApproved(command.OperationId, step.Variant),
                    $"Step '{step.Id}' skips several setters outside the list setters of Set Relationship Associated Data.");
            }

            // Probe 47: a point name list with no items, only as Set Relationship Associated
            // Data's Individual Points. Probe 33's collection object name list is unchanged.
            if (step.Variant.Kind == VariantKind.EmptyListArgument &&
                step.ShippedCommand.InputArguments.Any(argument => argument.Kind == WorkerMpValueKind.PointNameList &&
                    string.Equals(argument.Name, step.Variant.ArgumentLabel, StringComparison.Ordinal)))
            {
                Require(string.Equals(command.OperationId, AssociatedDataOperation, StringComparison.Ordinal) &&
                    string.Equals(step.Variant.ArgumentLabel, ProbeCatalog.IndividualPointsLabel, StringComparison.Ordinal),
                    $"Step '{step.Id}' empties a point name list other than the Individual Points of Set Relationship Associated Data.");
            }

            // Probe 53: an item name list with no items, only as the list of Highlight Relationships.
            if (step.Variant.Kind == VariantKind.EmptyListArgument &&
                step.ShippedCommand.InputArguments.Any(argument => argument.Kind == WorkerMpValueKind.CollectionItemNameList &&
                    string.Equals(argument.Name, step.Variant.ArgumentLabel, StringComparison.Ordinal)))
            {
                Require(string.Equals(command.OperationId, HighlightRelationshipsOperation, StringComparison.Ordinal) &&
                    string.Equals(step.Variant.ArgumentLabel, ProbeCatalog.HighlightRelationshipsListLabel, StringComparison.Ordinal),
                    $"Step '{step.Id}' empties an item name list other than the list of Highlight Relationships.");
            }

            // Probe 40: a JSON file in the harness's own directory, named by the step's mesh request.
            if (step.JsonFile is { } jsonFile)
            {
                Require(phase == ProbePhase.PublicApi && step.Kind == ProbeStepKind.Probe &&
                    step.Request is Api.GenerateGeneralMeshRequest { JsonFile: { EmbeddedFile: false } named } &&
                    string.Equals(named.Path, jsonFile.Path, StringComparison.Ordinal) &&
                    string.Equals(Path.GetDirectoryName(jsonFile.Path), jsonFile.Area.DirectoryPath, StringComparison.Ordinal),
                    $"Step '{step.Id}' has a JSON file its public mesh request does not name, or one outside the harness's directory.");
                Require(jsonFiles.Add(jsonFile.Path), $"Step '{step.Id}' names a JSON file another step names.");
            }

            // Probe 51: the same axis named in the other family (unsigned where the shipped
            // sequence sends the signed name, signed where it sends the unsigned one), only on the
            // two reviewed operations and labels, and only after the shipped sequence of the same
            // operation, with the same axis, ran in the same plan as its control. Applying the
            // variant above already refused a shipped axis that is not of the other family.
            if (step.Variant.SentAxisNameFamily is { } sentFamily)
            {
                Require(AxisNameVariationApproved(command.OperationId, step.Variant),
                    $"Step '{step.Id}' sends another axis name outside the reviewed operations and labels.");
                var shippedAxis = CommandVariant.AxisNameOf(step.ShippedCommand, step.Variant.ArgumentLabel!);
                Require(shippedAxis is { } shipped && shipped.Family != sentFamily &&
                    step.Prerequisites.Any(prerequisite => byId[prerequisite].Variant.Kind == VariantKind.Shipped &&
                        string.Equals(byId[prerequisite].ShippedCommand.OperationId, command.OperationId, StringComparison.Ordinal) &&
                        CommandVariant.AxisNameOf(byId[prerequisite].ShippedCommand, step.Variant.ArgumentLabel!) == shippedAxis),
                    $"Step '{step.Id}' sends another axis name without the shipped sequence of the same operation and axis as an earlier control.");
            }

            // Probe 53: no getter reads what a highlight step changed. The operator answers after it.
            if (HighlightListLabels.TryGetValue(command.OperationId, out var highlightList))
            {
                var sentList = command.InputArguments.FirstOrDefault(argument => string.Equals(argument.Name, highlightList, StringComparison.Ordinal));
                var sendsNoItems = sentList?.Value is WorkerCollectionObjectNameListValue { Values.Count: 0 } or WorkerCollectionItemNameListValue { Values.Count: 0 };

                // No step sends a list of no items with the flag true, as a variation or as the
                // shipped sequence of a request: no licensed session has seen that sequence.
                Require(!sendsNoItems || command.InputArguments.Count(static argument => argument.Value is WorkerBooleanValue { Value: false }) == 1,
                    $"Step '{step.Id}' sends a highlight list with no items and the flag true, a sequence no licensed session has seen.");

                // The one reviewed variation is the list setter called with no items (and so the
                // flag false): the sequence the request that clears all highlights sent before #555.
                if (step.Variant.Kind != VariantKind.Shipped)
                {
                    Require(step.Variant.Kind == VariantKind.EmptyListArgument &&
                        string.Equals(step.Variant.ArgumentLabel, highlightList, StringComparison.Ordinal) &&
                        step.Checkpoints.HasFlag(OperatorCheckpoint.After),
                        $"Step '{step.Id}' varies a highlight sequence other than by calling its list setter with no items, or has no operator answer after it.");
                }

                // The probe 53 step that skips the list setter, the shipped sequence of the request
                // that clears all highlights since #555. Before it, two shipped controls of the
                // same operation each named one item in a call of its own: after the first the
                // operator must report exactly that item, after the second both. The second is the
                // last call of the operation before this step, so the last list any call named
                // holds one item only, and a skipped list setter that reuses that list is told
                // from one that clears everything.
                if (ProbeCatalog.AsksHighlightCount(step) && sentList is null)
                {
                    var second = lastHighlight.GetValueOrDefault(command.OperationId);
                    var first = second?.Prerequisites.Select(prerequisite => byId[prerequisite]).FirstOrDefault(control =>
                        string.Equals(control.Command.OperationId, command.OperationId, StringComparison.Ordinal) &&
                        string.Equals(control.RequiredOperatorDetail, OperatorObservationText.HighlightsFirstOnly, StringComparison.Ordinal));
                    Require(step.Checkpoints.HasFlag(OperatorCheckpoint.After) && second is not null && first is not null &&
                        step.Prerequisites.Contains(second.Id, StringComparer.Ordinal) &&
                        string.Equals(second.RequiredOperatorDetail, OperatorObservationText.HighlightsBoth, StringComparison.Ordinal) &&
                        HighlightsOneItem(first) && HighlightsOneItem(second) &&
                        ProbeCatalog.HighlightedNames(second.Request).Count == 1 && ProbeCatalog.HighlightedNames(first.Request).Count == 1 &&
                        !string.Equals(ProbeCatalog.HighlightedNames(second.Request)[0], ProbeCatalog.HighlightedNames(first.Request)[0], StringComparison.Ordinal),
                        $"Step '{step.Id}' skips a highlight list setter without an operator answer after it, or the two highlights before it were not made by two calls that each named one item and that the operator confirmed, the last of them right before it.");
                }

                lastHighlight[command.OperationId] = step;
            }

            // Probe 53: the operator's count is the only measurement of a highlight step's effect,
            // so every such step has a checkpoint after it.
            Require(!ProbeCatalog.AsksHighlightCount(step) || step.Checkpoints.HasFlag(OperatorCheckpoint.After),
                $"Step '{step.Id}' changes highlights that only the operator can report, and has no checkpoint after it.");

            // Probe 53: a required operator answer belongs to a shipped control with a checkpoint
            // after it, and is a word of the closed vocabulary.
            if (step.RequiredOperatorDetail is { } requiredDetail)
            {
                Require(step.Checkpoints.HasFlag(OperatorCheckpoint.After) && step.Variant.Kind == VariantKind.Shipped &&
                    step.Acceptable == ProbeOutcomes.Succeeded && step.Kind == ProbeStepKind.Probe &&
                    OperatorObservationText.Details.Contains(requiredDetail, StringComparer.Ordinal),
                    $"Step '{step.Id}' requires an operator answer but is not a shipped control with a checkpoint after it, or the answer is not in the vocabulary.");
            }

            // Session 6: a step sent only after other steps succeeded names them as prerequisites too.
            Require(step.OnlyAfterSuccessOf.All(id => step.Prerequisites.Contains(id, StringComparer.Ordinal)) &&
                (step.OnlyAfterSuccessOf.Count == 0 || IsProbeOrCheck(step)),
                $"Step '{step.Id}' is sent only after a step that is not one of its prerequisites, or is a guard or setup step.");
            Require(step.OnlyAfterObservation.All(needed => step.Prerequisites.Contains(needed.StepId, StringComparer.Ordinal)) &&
                (step.OnlyAfterObservation.Count == 0 || IsProbeOrCheck(step)),
                $"Step '{step.Id}' is sent only after an observation of a step that is not one of its prerequisites, or is a guard or setup step.");

            // Probes 54 and 55: a frame is read by index only from a frame set whose count an
            // earlier step of the plan reads, only after that count was three, and only at an
            // index that names a frame whether the first index is zero or one.
            if (step.Request is Api.GetTransformForIthFrameInFrameSetRequest frameRead)
            {
                Require(ProbeCatalog.FrameReadIndices.Contains(frameRead.FrameSetIndex) &&
                    step.OnlyAfterObservation.Any(needed => string.Equals(needed.Key, "frame_count", StringComparison.Ordinal) &&
                        string.Equals(needed.Value, Observations.Count(ProbeCatalog.HarnessFrameCount), StringComparison.Ordinal) &&
                        step.OnlyAfterSuccessOf.Contains(needed.StepId, StringComparer.Ordinal) &&
                        byId[needed.StepId].Request is Api.GetNumberOfFramesInFrameSetRequest counted &&
                        string.Equals(counted.FrameSetContainer?.ObjectName, frameRead.FrameSet?.ObjectName, StringComparison.Ordinal)),
                    $"Step '{step.Id}' reads a frame by index without an earlier count of three frames in the same frame set, or at an index that may not name a frame.");
            }

            // Probes 54 and 55: a frame-set file in the harness's own directory, named by the step's
            // export or import request. An export names a file that does not exist; an import names
            // a file the harness writes, or the file an earlier export step of the plan names.
            var frameSetFile = FrameSetFilePath(step.Request);
            Require((frameSetFile is null) == (step.DataFile is null),
                $"Step '{step.Id}' exports or imports a frame set without a harness file, or has a harness file its request cannot name.");
            if (step.DataFile is { } dataFile)
            {
                Require(phase == ProbePhase.PublicApi && step.Kind == ProbeStepKind.Probe &&
                    string.Equals(frameSetFile, dataFile.Path, StringComparison.Ordinal) &&
                    string.Equals(Path.GetDirectoryName(dataFile.Path), dataFile.Area.DirectoryPath, StringComparison.Ordinal),
                    $"Step '{step.Id}' has a frame-set file its public request does not name, or one outside the harness's directory.");
                var export = step.Request is Api.ExportAsciiFrameSetRequest;
                Require(export == (dataFile.Role == ProbeDataFileRole.AbsentBefore),
                    $"Step '{step.Id}' exports to a file that may exist, or imports a file that does not.");
                if (dataFile.Role == ProbeDataFileRole.ProducedEarlier)
                {
                    // The import reads the file in the layout that wrote it: what another layout
                    // makes of that text is nothing the harness can verify.
                    Require(exportedFiles.TryGetValue(dataFile.Path, out var exporter) &&
                        step.OnlyAfterSuccessOf.Contains(exporter, StringComparer.Ordinal) &&
                        byId[exporter].Request is Api.ExportAsciiFrameSetRequest exported &&
                        step.Request is Api.ImportAsciiPredefinedFrameSetFormatsRequest imported && exported.FileFormat == imported.FileFormat,
                        $"Step '{step.Id}' imports a file that no earlier export step names, is not held back until that export succeeded, or reads it with another layout.");
                }
                else
                {
                    Require(dataFiles.Add(dataFile.Path), $"Step '{step.Id}' names a frame-set file another step writes.");
                    if (export)
                    {
                        exportedFiles[dataFile.Path] = step.Id;
                    }
                }
            }

            // Probe 45 reads SpatialAnalyzer's own auto-vectors prefix: nothing before it may set one.
            if (string.Equals(command.OperationId, AutoVectorsPrefixOperation, StringComparison.Ordinal))
            {
                prefixSet = true;
            }

            Require(!prefixSet || !ExpandProbe(step.Probe).Contains("45", StringComparer.Ordinal),
                $"Step '{step.Id}' reads the default auto-vectors prefix after a step that sets it.");

            // Probe 43 reads the last instrument of the active collection: nothing before it may
            // change the active collection (probe 38 makes the harness collection active).
            if (string.Equals(command.OperationId, ActiveCollectionOperation, StringComparison.Ordinal))
            {
                activeCollectionChanged = true;
            }

            Require(!activeCollectionChanged || !ExpandProbe(step.Probe).Contains("43", StringComparer.Ordinal),
                $"Step '{step.Id}' reads the active collection after a step that changes it.");

            if (step.Operation.IsDestructive || step.DestructiveTarget is not null)
            {
                Require(step.Operation.IsDestructive && step.DestructiveTarget is not null && step.Kind == ProbeStepKind.Probe,
                    $"Step '{step.Id}' must name the disposable target it may destroy.");
                Require(created.Contains(step.DestructiveTarget!),
                    $"Step '{step.Id}' targets an object no earlier step creates.");
                Require(TargetsOnly(step), $"Step '{step.Id}' could affect an object other than its disposable target.");
            }

            Require(step.PreparesProbes.Count == 0 || step.Kind == ProbeStepKind.Setup,
                $"Step '{step.Id}' names probes it prepares, which only a setup step may do.");

            if (step.CreatesFixture is not null)
            {
                Require(step.Kind == ProbeStepKind.Setup, $"Step '{step.Id}' creates a fixture outside setup.");
                Require(created.Add(step.CreatesFixture), $"Fixture '{step.CreatesFixture}' is created twice.");
            }

            earlier.Add(step.Id);
        }

        ValidateRadialProjections(phase, steps);

        // A plan never ends with SA left in Silent: a later step must restore another mode.
        Require(!silent, "A plan that sets SA Interaction Mode to Silent must restore another mode in a later step.");
    }

    // The signed X trial ended with an unknown outcome on both releases, so a signed radial name
    // is never sent again. It exists only in the historical plans of probes 51 and 59, which no
    // licensed run accepts, and only as half of a pair that names one axis both ways. Every other
    // radial step is one of probe 61's, whose whole plan is checked above. A radial step is one
    // by its operation or by the step text it sends.
    private static void ValidateRadialProjections(ProbePhase phase, IReadOnlyList<ProbeStep> steps)
    {
        var historical = new List<(string Probe, AxisNameFamily Family, int Axis)>();
        foreach (var step in steps)
        {
            var command = step.Command;
            if (!string.Equals(command.OperationId, RadialProjectionOperation, StringComparison.Ordinal) &&
                !string.Equals(command.StepName, RadialProjection.Descriptor.MpStep, StringComparison.Ordinal))
            {
                continue;
            }

            if (CommandVariant.AxisNameOf(command, ProbeCatalog.RadialProjectionAxisLabel) is not { } sent)
            {
                throw new InvalidOperationException($"Step '{step.Id}' sends a radial projection without a reviewed axis name.");
            }

            if (step.Probe == ProbeCatalog.UnsignedRadialProbe && sent.Family == AxisNameFamily.Unsigned)
            {
                continue;
            }

            if (phase != ProbePhase.Worker || step.Probe is not ("51" or ProbeCatalog.RadialProbe))
            {
                throw new InvalidOperationException($"Step '{step.Id}' sends a radial projection outside the reviewed plans of probes 51, 59 and 61.");
            }

            historical.Add((step.Probe, sent.Family, sent.Axis));
        }

        if (historical.GroupBy(static sent => (sent.Probe, sent.Axis)).Any(static pair =>
            pair.Count() != 2 || pair.Select(static sent => sent.Family).Distinct().Count() != 2))
        {
            throw new InvalidOperationException("Each radial axis of probes 51 and 59 is one pair: its signed name and its unsigned name.");
        }
    }

    // The one interaction-mode setting the steps need from the server, or null when none
    // needs one. Steps that need different settings cannot share a server.
    private static Api.SaInteractionMode? ServerSetting(IReadOnlyList<ProbeStep> steps)
    {
        var settings = steps.Select(static step => step.ServerInteractionMode).OfType<Api.SaInteractionMode>().Distinct().ToList();
        if (settings.Count > 1)
        {
            throw new InvalidOperationException("The plan's steps need different server interaction mode settings.");
        }

        return settings.Count == 0 ? null : settings[0];
    }

    private static readonly HashSet<string> FixtureKeysKnown = new(StringComparer.Ordinal)
    {
        FixtureKeys.ResultSizePointGroup, FixtureKeys.ResultSizeCloud, FixtureKeys.CalloutView,
        FixtureKeys.TcpFixture, FixtureKeys.RobotMachine, FixtureKeys.ProjectionSurface, FixtureKeys.RobotLink,
        FixtureKeys.PictureCallout, FixtureKeys.FeatureCheck
    };

    // The 2026 operation that sets the auto-vectors prefix; probe 45 must run before any step sends it.
    internal const string AutoVectorsPrefixOperation = "relationship_operations.set_relationship_auto_vectors_group_default_prefix";

    // The operation that changes the active collection; probe 43 must run before any step sends it.
    internal const string ActiveCollectionOperation = "construction_operations.set_or_construct_default_collection";

    // Probe 49: the only list whose entry type a step may replace, and the two types it may use.
    internal const string RetypeOperation = "relationship_operations.generate_geometry_relationship_summary";

    private static bool RetypeApproved(string operationId, CommandVariant variant) =>
        string.Equals(operationId, RetypeOperation, StringComparison.Ordinal) &&
        string.Equals(variant.ArgumentLabel, ProbeCatalog.SummaryListLabel, StringComparison.Ordinal) &&
        variant.ItemType is WorkerItemTypeValue.Relationship or WorkerItemTypeValue.FeatureCheck;

    // Probe 47: the only operation whose setters one step may skip several of, and the only
    // operation whose point name list a step may send with no items.
    internal const string AssociatedDataOperation = "relationship_operations.set_relationship_associated_data";

    private static bool SeveralOmittedApproved(string operationId, CommandVariant variant) =>
        string.Equals(operationId, AssociatedDataOperation, StringComparison.Ordinal) &&
        variant.OmittedLabels.All(label => ProbeCatalog.AssociatedDataLists.Any(list => string.Equals(list.Label, label, StringComparison.Ordinal)));

    // Probe 51: the two operations whose shipped axis choice a step may send as the name of the
    // same axis in the other family, each with its axis label.
    internal const string FrameCopyOperation = "construction_operations.construct_frame_copy_and_make_left_handed";

    internal const string RadialProjectionOperation = "construction_operations.construct_points_at_projection_on_surfaces_radial_from_wcf_axis";

    private static bool AxisNameVariationApproved(string operationId, CommandVariant variant) =>
        (string.Equals(operationId, FrameCopyOperation, StringComparison.Ordinal) &&
            string.Equals(variant.ArgumentLabel, ProbeCatalog.FrameCopyAxisLabel, StringComparison.Ordinal)) ||
        (string.Equals(operationId, RadialProjectionOperation, StringComparison.Ordinal) &&
            string.Equals(variant.ArgumentLabel, ProbeCatalog.RadialProjectionAxisLabel, StringComparison.Ordinal));

    // Probe 53: the two list highlight operations, each with its list label. No shipped getter
    // reads what they change.
    internal const string HighlightObjectsOperation = "view_control.highlight_objects";

    internal const string HighlightRelationshipsOperation = "view_control.highlight_relationships";

    private static readonly Dictionary<string, string> HighlightListLabels = new(StringComparer.Ordinal)
    {
        [HighlightObjectsOperation] = ProbeCatalog.HighlightObjectsListLabel,
        [HighlightRelationshipsOperation] = ProbeCatalog.HighlightRelationshipsListLabel
    };

    private static bool HighlightsOneItem(ProbeStep step) =>
        step.Command.InputArguments is
        [
            {
                SdkBinding: "SetCollectionObjectNameRefListArg",
                Value: WorkerCollectionObjectNameListValue { Values.Count: 1 } or WorkerCollectionItemNameListValue { Values.Count: 1 }
            },
            { Kind: WorkerMpValueKind.Logical, SdkBinding: "SetBoolArg", Value: WorkerBooleanValue { Value: true } }
        ];

    // Probes 54 and 55: the path a frame-set export or import request names; null for any other request.
    private static string? FrameSetFilePath(IMessage request) => request switch
    {
        Api.ExportAsciiFrameSetRequest export => export.AsciiFilePath is { EmbeddedFile: false } file ? file.Path : string.Empty,
        Api.ImportAsciiPredefinedFrameSetFormatsRequest import => import.AsciiFilePath is { EmbeddedFile: false } file ? file.Path : string.Empty,
        _ => null
    };

    /// <summary>The statement every output carries when manual fixtures are missing (#402).</summary>
    public static string FixtureMissingStatement(IReadOnlyList<string> missingFixtures)
    {
        ArgumentNullException.ThrowIfNull(missingFixtures);
        return $"Fixtures missing from the manifest: {string.Join(", ", missingFixtures)} — their steps were not run, which is never a pass";
    }

    /// <summary>The longest client deadline a step may declare.</summary>
    public static TimeSpan MaximumClientTimeout { get; } = TimeSpan.FromHours(1);

    // The only reviewed destructive operation deletes cloud points around points (probe 24,
    // the #307 control R0); its request may name exactly one cloud, the harness-created
    // disposable target, and only points in the harness collection. (Delete Cloud Points by
    // X Y Z Range, the operation of the retired probes 15 and 16, was removed for #307.)
    private static bool TargetsOnly(ProbeStep step) =>
        step.Request is Api.DeleteCloudPointsByRadialDistanceFromPointsRequest delete &&
        delete.CloudNames.Count == 1 &&
        string.Equals(delete.CloudNames[0].CollectionName, FixtureNames.Collection, StringComparison.Ordinal) &&
        string.Equals("cloud:" + delete.CloudNames[0].ObjectName, step.DestructiveTarget, StringComparison.Ordinal) &&
        delete.Points.All(static point => string.Equals(point.CollectionName, FixtureNames.Collection, StringComparison.Ordinal));

    /// <summary>Renders the planned SDK sequences without connecting to anything.</summary>
    public string RenderDryRun()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture,
            $"Briosa licensed probe plan ({ProbeTarget.Issue}) for SpatialAnalyzer {ProbeTarget.SpatialAnalyzerTarget}\n");
        text.Append(CultureInfo.InvariantCulture, $"Phase: {PhaseName(Phase)}. DRY RUN: nothing was started or connected.\n");
        text.Append(PlaceholderFixtures
            ? "Fixture manifest: built-in placeholder. Manual fixture values are never printed.\n"
            : "Fixture manifest: supplied and validated. Manual fixture values are never printed.\n");
        text.Append(CultureInfo.InvariantCulture, $"Steps: {Steps.Count}. Probes: {string.Join(", ", ProbesCovered())}.\n");
        if (SelectedProbes.Count > 0)
        {
            text.Append(SelectionStatement(SelectedProbes)).Append(".\n");
            if (Phase == ProbePhase.Worker && SelectedProbes.Any(static number => number is 51 or 59))
                text.Append("Historical dry run only. Never replay the interrupted signed radial trial.\n")
                    .Append("In the radial steps, \"shipped\" is the signed axis name the server sent when this plan was written. The server now sends the unsigned name.\n");
        }

        if (MissingFixtures.Count > 0)
        {
            text.Append(FixtureMissingStatement(MissingFixtures)).Append(".\n");
        }

        if (Steps.Any(static step => step.MeasuresResponseSize))
        {
            text.Append(CultureInfo.InvariantCulture,
                $"Result sizes (probe 34): this build's worker response budget is {WorkerResponseBudget.Bytes} bytes; ")
                .Append(CultureInfo.InvariantCulture,
                    $"the published clients receive at most {ResponseSize.PublishedClientReceiveLimitBytes} bytes. ")
                .Append(Phase == ProbePhase.Worker
                    ? "Each list step records the private frame it received.\n"
                    : "Each list step records the protobuf message it received.\n");
        }

        if (ExcludedProbes.Count > 0)
        {
            text.Append(ExclusionStatement(ExcludedProbes)).Append(".\n");
            text.Append(CultureInfo.InvariantCulture,
                $"Excluded steps (never sent): {string.Join(", ", CatalogSteps.Where(IsExcluded).Select(static step => step.Id))}. ")
                .Append("Guard and fixture setup steps are never excluded.\n");
        }

        if (InteractionModeRestoreOnly)
        {
            text.Append("Recovery plan: only restores SA Interaction Mode after a session stopped inside probe 25 or 29.\n");
        }

        if (SetsInteractionMode)
        {
            // Harness constants and the operator's restore mode; no manifest value.
            var modeSteps = Steps.Where(static step => step.Request is Api.SetInteractionModeRequest).ToList();
            var probes = modeSteps.Select(static step => step.Probe).Distinct(StringComparer.Ordinal).ToList();
            var silentStep = modeSteps.Any(static step => step.Request is Api.SetInteractionModeRequest
            {
                SaInteractionMode: Api.SaInteractionMode.Silent
            });
            var subject = (modeSteps.Any(static step => step.Id.EndsWith("-baseline", StringComparison.Ordinal)),
                    modeSteps.Any(static step => step.Id.EndsWith("-restore", StringComparison.Ordinal))) switch
            {
                (true, true) => "the baseline and restore steps send",
                (true, false) => "the baseline step sends",
                (false, true) => "the restore step sends",
                _ => "its steps send"
            };
            text.Append(CultureInfo.InvariantCulture, $"Interaction mode ({(probes.Count == 1 ? "probe" : "probes")} {string.Join(", ", probes)}): ")
                .Append(ServerSetsSilent ? "the server's setting sets Silent after Connect, " : string.Empty)
                .Append(CultureInfo.InvariantCulture, $"{subject} SA mode {InteractionModeSettings.ModeName(InteractionMode.Restore)} ")
                .Append(InteractionMode.Supplied
                    ? "(from --restore-sa-interaction-mode)"
                    : "(placeholder; a licensed run requires --restore-sa-interaction-mode)")
                .Append(silentStep ? ", the Silent step sends Silent," : ",")
                .Append(" and every step sends MP mode Halt on Failure or Partial Success ")
                .Append("and MP dialog mode Allow Application Interaction. SA keeps these across restarts.\n");
        }

        if (StallStep is { } stall)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"Planned stall: the last step, {stall.Id}, should stall on a SpatialAnalyzer dialog until its watchdog ends it. ")
                .Append("Leave that dialog open until the step returns. Nothing is sent after it; recover as the runbook says for a stall run.\n");
        }

        if (Steps.Any(static step => step.Checkpoints != OperatorCheckpoint.None))
        {
            text.Append("Operator checkpoints: a licensed run pauses at each one until the operator writes its response file.\n");
        }

        if (Steps.Any(static step => step.Probe is ProbeCatalog.FramePointProbe or ProbeCatalog.RadialProbe or
            ProbeCatalog.AssociatedDataPartialReadProbe or ProbeCatalog.UnsignedRadialProbe))
        {
            text.Append(CultureInfo.InvariantCulture,
                $"Run alone on a fresh disposable job. Never dismiss a dialog. In the output directory, create " +
                $"{FileOperatorConsole.DirectoryName}\\{FileOperatorConsole.LicenseAbortFileName} for a license prompt or " +
                $"{FileOperatorConsole.DirectoryName}\\{FileOperatorConsole.OperatorStopFileName} for other unexpected prompts, dialogs or hangs. " +
                $"Once a stop is detected, nothing more is sent. After either signal the harness waits at most " +
                $"{OperatorStopSignal.MaximumPendingWait.TotalSeconds:0} s for a pending step, then records unknown completion if still pending. " +
                $"Never replay a stopped step.\n");
        }

        if (Steps.Any(ProbeCatalog.IsSessionSix))
        {
            text.Append(CultureInfo.InvariantCulture,
                $"Operator stop (session 6): leave SpatialAnalyzer untouched. For a license prompt, create {FileOperatorConsole.DirectoryName}\\{FileOperatorConsole.LicenseAbortFileName} " +
                $"or answer license-prompt-abort at a checkpoint. For other unexpected prompts, dialogs or hangs, create {FileOperatorConsole.DirectoryName}\\{FileOperatorConsole.OperatorStopFileName}. " +
                $"Use one method only. Signal files go in the output directory. Once detected, nothing more is sent, started or terminated. " +
                $"A step in flight is waited for at most {OperatorStopSignal.MaximumPendingWait.TotalSeconds:0} s and never sent again.\n");
        }

        if (Steps.Any(static step => step.DataFile is not null))
        {
            text.Append("Frame-set files: a licensed run makes one folder of its own under the temporary folder and prints that folder's exact name when it ends. ")
                .Append("Only that one folder is the run's to delete afterwards, never by a wildcard.\n");
        }

        if (Phase == ProbePhase.PublicApi)
        {
            text.Append("Server admission: start Briosa.Server.exe with\n");
            foreach (var argument in ServerAdmissionArguments)
            {
                text.Append("  ").Append(argument).Append('\n');
            }

            text.Append("Server interaction mode setting (#313): also start it with\n");
            foreach (var argument in ServerSettingArguments)
            {
                text.Append("  ").Append(argument).Append('\n');
            }
        }

        text.Append('\n');
        var index = 0;
        foreach (var step in CatalogSteps)
        {
            if (IsExcluded(step))
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"[---] {step.Id} ({KindName(step.Kind)}, probe {step.Probe}) {step.Purpose}\n");
                text.Append("      Excluded by operator; never sent.\n");
                continue;
            }

            if (IsFixtureMissing(step))
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"[---] {step.Id} ({KindName(step.Kind)}, probe {step.Probe}) {step.Purpose}\n");
                text.Append(CultureInfo.InvariantCulture, $"      FIXTURE MISSING: the manifest has no {step.RequiredFixture}; never sent, recorded as not run.\n");
                continue;
            }

            text.Append(CultureInfo.InvariantCulture,
                $"[{++index:D3}] {step.Id} ({KindName(step.Kind)}, probe {step.Probe}) {step.Purpose}\n");
            text.Append(CultureInfo.InvariantCulture, $"      RPC {step.Operation.FullyQualifiedMethod}");
            text.Append(Phase == ProbePhase.Worker ? " sequence sent directly to the worker\n" : "\n");
            foreach (var line in DescribeSequence(step))
            {
                text.Append("      ").Append(line).Append('\n');
            }

            text.Append(CultureInfo.InvariantCulture, $"      accept: {AcceptanceText(step)}\n");
            if (step.ExpectedStall is { } expected)
            {
                text.Append(CultureInfo.InvariantCulture, $"      STALL: {StallText(expected)}. Leave the dialog open until the step returns\n");
            }

            if (step.ServerInteractionMode is { } setting)
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"      server setting: {SpatialAnalyzerConnectionOptions.InteractionModeKey}={InteractionModeSettings.ModeName(setting)}\n");
            }

            if (step.DestructiveTarget is not null)
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"      DESTRUCTIVE: only the harness-created {step.DestructiveTarget}; refused unless created this session\n");
            }

            if (step.RequiresOperator)
            {
                text.Append("      OPERATOR: SpatialAnalyzer prompts the operator during this step\n");
            }

            if (step.RequiredFixture is { } fixture)
            {
                text.Append(CultureInfo.InvariantCulture, $"      manual fixture: {fixture}\n");
            }

            if (step.MeasuresResponseSize)
            {
                text.Append("      RESULT SIZE: records the element count and the received response size, never a value\n");
            }

            if (step.JsonFile is { } jsonFile)
            {
                text.Append(jsonFile.HarnessWritesBefore
                        ? "      JSON FILE: the harness writes the file, right before the step, in a directory it creates for this run; "
                        : "      JSON FILE: the file does not exist; its directory is one the harness creates for this run; ")
                    .Append("records whether it exists afterwards and whether it was created or changed, never the path or content\n");
            }

            if (step.DataFile is { } dataFile)
            {
                text.Append(dataFile.Role switch
                    {
                        ProbeDataFileRole.AbsentBefore => "      FRAME-SET FILE: the file does not exist; its directory is one the harness creates for this run; ",
                        ProbeDataFileRole.HarnessWritten => "      FRAME-SET FILE: the harness writes the file, right before the step, in a directory it creates for this run; ",
                        _ => "      FRAME-SET FILE: the file an earlier export step of this run names; sent only when that step was seen to write it " +
                            "and it is still that file (same presence, size and SHA-256, compared in memory); a file that changed stops the run; "
                    })
                    .Append("records whether it exists afterwards, whether it was created or changed, and its count of lines with content")
                    .Append(dataFile.Role == ProbeDataFileRole.AbsentBefore ? ", whether the step wrote it" : string.Empty)
                    .Append(dataFile.ChecksFields ? ", whether its fields are the known frames'" : string.Empty)
                    .Append(dataFile.ComparesWithControl ? ", and whether it equals the control export" : string.Empty)
                    .Append(CultureInfo.InvariantCulture, $"; a file over {ProbeDataFile.MaximumCountedBytes} bytes is not read, hashed or imported; never the path, content or hash\n");
            }

            if (step.OnlyAfterSuccessOf.Count > 0)
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"      sent only after success of: {string.Join(", ", step.OnlyAfterSuccessOf)}; otherwise never sent and recorded as prerequisite-not-met\n");
            }

            foreach (var needed in step.OnlyAfterObservation)
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"      sent only after {needed.StepId} recorded {needed.Key} = {needed.Value}; otherwise never sent and recorded as prerequisite-not-met\n");
            }

            if (step.Derives is not null)
            {
                text.Append("      DERIVED: flags worked out in memory from this step's and earlier steps' observations join its record\n");
            }

            if (step.RequiredOperatorDetail is { } requiredDetail)
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"      OPERATOR ANSWER REQUIRED after the result: {requiredDetail}; any other answer stops the run\n");
            }

            if (step.ChecksScratchJob)
            {
                text.Append("      CHECKPOINT before dispatch: confirm the active scratch job, a responsive application and no prompt or dialog\n")
                    .Append("      CHECKPOINT after the result: confirm the active scratch job and responsiveness again before continuing\n");
            }
            else if (step.Checkpoints.HasFlag(OperatorCheckpoint.Before))
            {
                text.Append(step.Probe == ProbeCatalog.SingleObjectSelectProbe
                    ? "      CHECKPOINT before dispatch: confirm the plane in the correct scratch job is visible, SA is clear and you are ready to select it\n"
                    : "      CHECKPOINT before dispatch: the operator confirms that no SpatialAnalyzer dialog is open\n");
            }

            if (!step.ChecksScratchJob && step.Checkpoints.HasFlag(OperatorCheckpoint.After))
            {
                text.Append(ProbeCatalog.IsSessionSix(step)
                    ? "      CHECKPOINT after the result: the operator answers; a dialog or prompt is never dismissed, it is signalled with the operator's stop file\n"
                    : "      CHECKPOINT after the result: the operator records and dismisses any dialog\n");
            }

            if (step.ClientTimeout is { } deadline)
            {
                text.Append(CultureInfo.InvariantCulture, $"      client deadline: {deadline.TotalSeconds:0} s\n");
            }

            if (step.Requirement is not null)
            {
                text.Append(CultureInfo.InvariantCulture, $"      requires: {step.Requirement.Description}\n");
            }

            if (step.Prerequisites.Count > 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"      prerequisites (run earlier): {string.Join(", ", step.Prerequisites)}\n");
            }

            foreach (var hypothesis in step.Hypotheses)
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"      hypothesis: {hypothesis.ObservationKey} = {hypothesis.ExpectedValue} means {hypothesis.Label}\n");
            }
        }

        return text.ToString();
    }

    /// <summary>The sequence lines shown in dry-run output and evidence. Labels only, never values.</summary>
    public static IReadOnlyList<string> DescribeSequence(ProbeStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        var shipped = step.ShippedCommand;
        var command = step.Command;
        var lines = new List<string>();
        lines.Add(step.Variant.Kind == VariantKind.ReplaceStepText
            ? $"SetStep \"{command.StepName}\" (shipped text: {Flag(string.Equals(command.StepName, shipped.StepName, StringComparison.Ordinal))})"
            : $"SetStep \"{command.StepName}\"");
        foreach (var argument in shipped.InputArguments)
        {
            var treatment = step.Variant.TreatmentOf(argument.Name);
            lines.Add(treatment switch
            {
                "omitted" => $"{Binding(argument)} \"{argument.Name}\" OMITTED (setter not called)",
                "blank" => $"{Binding(argument)} \"{argument.Name}\" = BLANK",
                "empty" => $"{Binding(argument)} \"{argument.Name}\" = EMPTY LIST",
                "recased" => $"{Binding(argument)} \"{step.Variant.Replacement}\" = value (recased from \"{argument.Name}\")",
                "retyped" => string.Create(CultureInfo.InvariantCulture,
                    $"{Binding(argument)} \"{argument.Name}\" = value, entry {step.Variant.EntryIndex + 1} typed {step.Variant.Replacement} (shipped: Any)"),
                "unsigned" => $"{Binding(argument)} \"{argument.Name}\" = value, unsigned axis name (shipped: the same axis with a plus sign)",
                "signed" => $"{Binding(argument)} \"{argument.Name}\" = value, signed axis name with a plus sign (shipped: the unsigned name of the same axis)",
                _ => $"{Binding(argument)} \"{argument.Name}\" = value"
            });
        }

        lines.Add("ExecuteStep; GetMPStepResult (MP code 2 is success)");
        foreach (var output in command.OutputArguments)
        {
            lines.Add($"{output.SdkBinding ?? "getter"} \"{output.Name}\" (after MP code 2 or 4)");
        }

        return lines;
    }

    public IReadOnlyList<string> ProbesCovered() =>
        [.. Steps.Where(static step => step.Kind is ProbeStepKind.Probe or ProbeStepKind.Check)
            .SelectMany(static step => ExpandProbe(step.Probe))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static probe => int.Parse(probe, CultureInfo.InvariantCulture))];

    internal static IEnumerable<string> ExpandProbe(string probe)
    {
        var parts = probe.Split('-');
        if (parts.Length == 2 &&
            int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first) &&
            int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var last) && last >= first)
        {
            return Enumerable.Range(first, last - first + 1).Select(static number => number.ToString(CultureInfo.InvariantCulture));
        }

        return int.TryParse(probe, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? [probe] : [];
    }

    public static string PhaseName(ProbePhase phase) => phase == ProbePhase.PublicApi ? "public-api" : "worker";

    public static string KindName(ProbeStepKind kind) => kind switch
    {
        ProbeStepKind.Guard => "guard",
        ProbeStepKind.Setup => "setup",
        ProbeStepKind.Check => "check",
        _ => "probe"
    };

    /// <summary>The statement every output carries when the operator selected probes.</summary>
    public static string SelectionStatement(IReadOnlyList<int> selectedProbes)
    {
        ArgumentNullException.ThrowIfNull(selectedProbes);
        var probes = string.Join(", ", selectedProbes.Select(static probe => "#" + probe.ToString(CultureInfo.InvariantCulture)));
        return $"Selected by operator (--probe): {probes}; no other probe is part of this plan";
    }

    /// <summary>What a step accepts: its determinate outcomes, or only its planned stall.</summary>
    public static string AcceptanceText(ProbeStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.ExpectedStall is null ? AcceptableName(step.Acceptable) : "only its planned stall";
    }

    /// <summary>The expected stall in words: harness constants only.</summary>
    public static string StallText(StallExpectation stall)
    {
        ArgumentNullException.ThrowIfNull(stall);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"completion unknown through {stall.Transport} with diagnostic {stall.DiagnosticCode}");
        if (stall.FailureKind is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $", failure kind {stall.FailureKind}");
        }

        if (stall.RecoveryGuidance is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $", recovery guidance {stall.RecoveryGuidance}");
        }

        return text.ToString();
    }

    public static string AcceptableName(ProbeOutcomes outcomes) =>
        outcomes == ProbeOutcomes.AnyDeterminateSdkOutcome
            ? "any determinate SDK outcome (Succeeded, MpFailed, ArgumentRejected, or OutputRetrievalFailed)"
            : string.Join(" or ", Enum.GetValues<ProbeOutcomes>()
                .Where(flag => flag is not ProbeOutcomes.None and not ProbeOutcomes.AnyDeterminateSdkOutcome && outcomes.HasFlag(flag))
                .Select(static flag => flag.ToString()));

    private static string Binding(WorkerMpInputArgument argument) => argument.SdkBinding ?? "setter";

    private static string Flag(bool value) => value ? "yes" : "no";
}
