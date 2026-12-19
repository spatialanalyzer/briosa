# SA 2024.1.0508.5 compatibility and validation

## Product status

This product has shipped in Briosa server releases since 0.6.0. At Server
0.9.0 it implements the 996 operations selected by the
completed [SA 2024 review](https://briosa.dev/mp-command-catalog/2024.1.0508.5/review-notes).
The compiled protobuf services, handwritten operation registry, and runtime
capability discovery define availability. Six read-only operations and basic
lifecycle behavior passed [local licensed checks](../testing/evidence/local-functional-2026-09-17.md).
The remaining operations have no 2024 runtime validation from this port.
The two string-setter operations subsequently passed a bounded local 2024
SDK/SA probe; see the [observation](../testing/evidence/string-setters-2026-09-28.md).

The server, worker, Control Center, protocol, tests, interop metadata, and package
tools belong to this target. They have no project or source references to the
2026 product. The public protobuf package remains `briosa`; use the protocol
artifact for the exact SA target. A 2026 client contract is not interchangeable
with the 2024 contract where signatures differ.

## Review provenance

- Implementation baseline: `targets/2026.1.0529.7` at Briosa commit
  `7a04881063f7efb3dccd3fdc1cc0417929b52739`.
- Exact MP evidence: private `briosa-evidence` revision
  `07acae44ad6cbed11391b38391317c4974910af8`, under
  `2024.1.0508.5/mp-command-step-exports`. The review covers 1,283 group-qualified
  commands and 1,282 distinct labels. Private exports are not redistributed here.
- Completed disposition record: `briosa-docs` commit
  `4fd0ee3be7ae433c369b06ffca81d5eb730e1908`.
- The exact 2024 interop metadata is under
  [interop/SpatialAnalyzer/2024.1.0508.5](../../interop/SpatialAnalyzer/2024.1.0508.5).
  The manifest records the source hash, importer, and canonical API fingerprint.
  Its 151 COM methods match the reviewed 2026 interface surface; the assembly
  identity is `2024.1.508.5`. This is static interface evidence, not COM activation
  or runtime validation.
- Curated public binding facts for the implemented subset are in
  [evidence/sa/2024.1.0508.5](../../evidence/sa/2024.1.0508.5/README.md). They
  cite the published catalog and use the private exports only for labels with
  embedded quotes.

The port retains 993 existing implementations and adds `Run Crib Sheet`,
`Project Objects`, and `Stop Projection` as complete instrument operations.
The three additions remain at risk pending the named instrument fixtures.
Commands absent from the 2024 inventory are not exposed. In particular,
`Scan within perimeter`, `Edit Scan Perimeter Profile`, and `Scan CAD Faces`
remain SDK unavailable because their 2024 parameter-set-name binding is missing.
A generic string setter does not fill that evidence gap.

SA group hierarchy changes affect catalog navigation. Existing service and RPC
names remain stable for matching operations; they do not encode the SA menu tree.

## Exact-target API differences

The following are deliberate differences from the 2026 contract:

| Operation | 2024 behavior |
| --- | --- |
| Filter Clouds to Vector Groups - Resolve points | No proximity-points input. |
| Re-Compute Calculated Items | No filtered-cloud-data refresh input. |
| Get Cone Properties | No cut-length-from-apex output. |
| Set/Get Feature Check Reporting Options | No only-create-failed-vectors input/output. |
| Make Cylinder Fit Profile | No nominal-axis, nominal-orientation, align-with-nominal, reverse-axis, or first-to-last-point controls. |
| Do Relationship Fit | No randomized-start control. |
| Get General Relationship Statistics | `max_deviation` binds `Max Deviation`; no absolute-value guarantee is inferred. |
| Get Points to Objects Relationship Statistics | No average-deviation output. |
| Auto Filter Clouds to Nominal Geometry 2D/3D | No feature-specific-filter-settings input. |
| Set Geom Relationship Auto Vectors Nominal (AVN); Set Relationship Auto Vectors Fit (AVF) | No custom vector-group prefix controls. |
| Construct Objects From Surface Faces - Runtime Select | Seven explicit Boolean selectors: planes, cylinders, spheres, cones, lines, points, circles. No later object-type selector or point offset. |
| Construct Point Cloud from Existing Clouds | No voxel-to-cloud-RGB input. |
| Export ASCII Point Clouds | No cloud point labeling or scan direction vector options. |
| Get Instrument Targets and Mode/Profiles | The exact input label is `Instrument to set`, despite being a getter. |
| Make a System String | `User Name` is supported. Later license-user, Windows-user, and computer-name choices are absent. |
| Object/item domains | `Enhanced Cloud` is absent. Its wire numbers remain reserved; other choices keep their numbers. |
| Add New Instrument | Accepts the 185 exact 2024 literals, including `PMT Arm 4m 7 dof`. Seven later instrument choices and unknown names are rejected before SDK execution. |

The three vector-group exporter differences retain the reviewed three-argument
`SetColVectorGroupNameArg` mapping, which matches the exact interfaces in both
versions. The old collection/object setter representation does not remove the
four-argument `SetCollectionObjectNameArg2` method from the 2024 SDK; typed
collection/object inputs retain the reviewed adapter mapping.

## Defaults and result semantics

The retained contracts explicitly send Briosa's reviewed defaults for unchanged
inputs. These are application choices, not claims about SDK omission behavior.
The port does not carry the 2026 default-evidence files as 2024 observations.

- `DirectCadAccessRequest.surface_compatibility_mode` must be supplied, including
  an explicit `false` when intended.
- Both QDAS operations require the caller's `K0004: Date Time Stamp`; captured
  timestamps are not defaults.
- All seven surface-construction selectors require explicit presence.
- Briosa uses blue text (0, 0, 255), a white background (255, 255, 255) and
  red highlighting (255, 0, 0) for omitted Relationship Watch Window Template
  colors. Construct Ellipsoid uses magenta (255, 0, 255) for an omitted ellipse
  color. Briosa chose these defaults for both targets. The corresponding
  SpatialAnalyzer 2024 runtime defaults have not been measured.
- `Get Working Frame Properties` retains its operation-specific `Frame` fallback
  when a returned object-type literal is absent. The fallback has portable
  coverage. The full operation passed local 2024 smoke checks, which did not
  separately capture the raw type literal. Unknown nonempty literals still fail
  closed.
- Six item lists bound to the collection object name list setter send each
  entry's own item type: `DeleteFeatureChecks`, `EvaluateFeatureChecks`,
  `FeatureInspectionAutoFilter`, `GenerateFeatureCheckSummary`,
  `GenerateGeometryRelationshipSummary`, and `AutoMeasureBatchOfFeatures`. An
  entry whose type is omitted or `UNSPECIFIED` is sent as `Any`. The reserved
  `Enhanced Cloud` numbers fail with `SUPPORTED_CHOICE`. Fifteen GD&T item and
  object references send an explicit `Any` as `Any`, and only an omitted type
  takes the input's own type, such as `Feature Check`. On this release, a
  licensed run saw `GenerateGeometryRelationshipSummary` succeed with MP code
  `2` for a geometry relationship entry sent as `Any` and as `Relationship`
  ([session 5 record](../testing/evidence/probe-session-5-2024.1.0508.5-2026-12-11.md)).
  No typed entry has been run on the other five lists. No `Feature Check` entry
  or reference, typed or sent as `Any`, has been run on any of these
  operations. Probe 49's feature check steps need a `feature_check` fixture.
  They are the opt-in scenario for a `Feature Check` entry in the summary list;
  see the [probe session guide](../testing/licensed-probe-session.md).

MP result retrieval and the raw result code remain separate from transport
completion. Only retrieved MP code `2` establishes success. Non-success results
are retained in the structured `briosa-operation-error-bin` trailer, including
projection outcomes that may have changed only part of the requested state.
Deadlines, cancellation, and worker replacement never trigger automatic replay.

## Validation and release gates

Portable checks exercise the complete registered protocol/worker/result mappings,
2024 signature differences, exact choices, identity mismatch rejection, fake SDK
sequences, process failures, policy, diagnostics, and package/client lifecycle.
See the [target guide](../../README.md) for commands and
[licensed instrument scenarios](../operations/legacy-instruments.md) for the
unexecuted hardware-dependent checks.

The [initial port validation record](../testing/initial-port-validation.md)
summarizes portable results. The subsequent
[local functional record](../testing/evidence/local-functional-2026-09-17.md)
covers exact SDK identity, mismatch rejection, six read-only commands, clean
restart, and shutdown against licensed SA 2024. It does not establish coverage
for other operations, instruments, or failure recovery under load.

From Server 0.13.0 the package also ships `Briosa.Cli.exe`, the JSON command
line and local stdio MCP server; see the [CLI guide](../operations/briosa-cli.md).
On 2026-12-16, [probe 60](../testing/evidence/probe-session-8-2024.1.0508.5-2026-12-16.md#probe-60)
confirmed the opted-in relationship read through generated gRPC, the
packaged CLI and MCP on this release. The check used Server 0.14.0-dev.2
and a single plane fit. CLI and MCP lifecycle changes have portable
coverage with fake workers and applications. Their
[licensed checks](../testing/licensed-cli-lifecycle.md) remain pending.

On 2026-12-19 the [signed Server 0.14.0 package](https://github.com/spatialanalyzer/briosa/issues/619)
passed the [Silent sweep](../testing/silent-regression.md) on this release.
In a separate job, .NET and JavaScript 0.7.0 and Python 0.6.0 passed the
point checks. Python also checked the distance through the CLI and MCP.

A single licensed call on 2026-11-29 recorded what this release returns for
`Make a System String` with `String Content` = `SA Version` and the format
string omitted: `SA 2024.1.0508.5 ( x64 )` (24 characters, MP code `2`, output
retrieved, 8 ms SDK time, no stall; dialog visibility unknown because the
SpatialAnalyzer window was not inspected). The shape matches the SA `2026.1.0529.7`
output: `SA`, four dot-separated digit groups with the vendor's zero padding,
and the ` ( x64 )` suffix. See the
[SA Version observation](../testing/evidence/sa-version-system-string-2026-11-29.md).
This single-installation check used the same SDK and application release and
established the format for [#483](https://github.com/spatialanalyzer/briosa/issues/483).
In a separate [mixed-release check](../../../2026.1.0529.7/docs/testing/evidence/connected-sa-version-mixed-release-2026-11-30.md),
the 2026 server's probe recognized `2024.1.0508.5` while the activated SDK was
`2026.1.0529.7`. Attachment to the 2024 application was inferred from the
start order and returned release.

The 2024 readiness probe uses the same strict parser and keeps vendor zero
padding. It runs once per attachment after the activated-SDK claim matches and
admits MP work with a matching runtime version, or with a matching operator
attestation when a successful probe retrieves unrecognized text.

A licensed check of a packaged build of this target on a matching station on
2026-12-02 ([#483](https://github.com/spatialanalyzer/briosa/issues/483))
covered zero-attestation readiness and runtime precedence. With no attestation
configured, the packaged server verified the activated SDK and the connected
application as `2024.1.0508.5` at runtime, reported readiness for MP work, and
completed the six read-only smoke operations. With matching attestation
configured for both versions, it reported runtime verification for both once
the probe had finished. The packaged Control Center reached **Ready for
commands** with nothing saved in **Connection setup**. See the
[packaged matching-station record](../testing/evidence/connected-sa-version-packaged-match-2026-12-02.md).

The check used one installation and a locally built, unsigned package. The
check exercised neither a mismatch nor the fallback for unrecognized probe
text. The fallback has portable test coverage only. The
2024 probe stays **Provisional** until the vendor confirms the format and its
meaning.

Ordinary CI and release matrices explicitly include this target. The separate
`licensed-sa-2024.yml` workflow accepts manual dispatch from trusted `main` only,
uses the `licensed-sa-2024-1-0508-5` environment and exact-target runner label,
and consumes a hashed payload built on a hosted runner. Configuring this workflow
does not provision a licensed runner or constitute a passing runtime test.

Before a v1.0 promotion, broader licensed runtime validation, the protected CI
environment, and enterprise Artifactory integration verification remain
outstanding. First-party .NET, Python, and
JavaScript client products for 2024 follow the reviewed server/protocol contract;
this implementation does not claim those packages have shipped.

## Object and item references

See [single-name outputs](single-name-outputs.md) for the getter
bindings and their evidence limits, and [TCP fixture references](../operations/tcp-fixtures.md)
for the two encodings. The [item input map](../operations/typed-item-inputs.md)
lists the other 91 fields and describes this target’s evidence.
