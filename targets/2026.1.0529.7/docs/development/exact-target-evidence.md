# Exact-target MP and SDK evidence

This guide indexes the retained SpatialAnalyzer `2026.1.0529.7` reference
snapshots. They help review an operation; they do not select one, define
public defaults, register a capability, or prove live behavior. The
[operation and protocol model](../../../../docs/architecture/operation-and-protocol-model.md)
defines the supported vertical slice.

| Evidence | Retained data | Use |
| --- | --- | --- |
| [MP inventory](../../inventory/sa/2026.1.0529.7/inventory.json) | Curated installed-documentation and View SDK Code observations, argument-level findings, fingerprints | Locate exact MP steps and input/output evidence; resolve discrepancies against the installed target. |
| [Binding registry](../../bindings/sa/2026.1.0529.7/registry.json) and [review](../../bindings/sa/2026.1.0529.7/review.json) | Observed SDK methods reconciled with committed interop and semantic families | Find exact call names and marshaling families; verify each operation against current interop and SDK tests. |
| [Value catalog](../../values/sa/2026.1.0529.7/catalog.json) | Exact-target choices/samples and pinned ObjectiveSA comparison | Review a value family; test each public choice and omission behavior independently. |
| [Interop provenance](../../interop/SpatialAnalyzer/2026.1.0529.7/Briosa.SpatialAnalyzer.Interop.provenance.json) and [public API](../../interop/SpatialAnalyzer/2026.1.0529.7/Briosa.SpatialAnalyzer.Interop.PublicApi.txt) | Approved exact-target type-library surface | Check that a proposed call is actually exposed; keep vendor binaries and source out of this repository. |

The inventory reconciles 1,302 structured documentation records and 1,360
View SDK Code observations into 1,412 command identities. Its committed JSON
retains source fingerprints, coverage, and per-command findings. The installed
HTML and generated SDK samples are not committed. A `NOT_SUPPORTED` sample
does not authorize a generic or undocumented substitute. A setter/getter
direction mismatch remains unresolved evidence, not a corrected binding.

`ExactTargetEvidenceCrossCheckTests` compares every implemented operation's
step, argument labels, setter/getter method, and direction with the inventory's
`sdk_evidence[].mp_step` and `sdk_binding` names. Each accepted difference is
a reviewed entry with rationale and provenance in
`tests/Briosa.Server.Tests/EvidenceDeviations.json`. The check covers only the
implemented subset; it is not a completeness gate.

The binding snapshot contains 151 method entries. Its historical `usable`,
`protocol`, `worker`, `adapter`, `fake`, and `generator` fields came
from a retired catalog pipeline. They are not current implementation or
coverage claims. Current calls live in `ISpatialAnalyzerSdkCalls`, the
adapter/codecs, worker tests, and each handwritten operation's exact setter
and getter sequence. In particular, an inventory-only binding that is absent
from committed interop cannot be called merely because a sample names it.

Evidence precedence is installed exact-target documentation, View SDK Code,
and interop; controlled exact-target runtime observations; then pinned
prior-release ObjectiveSA. The comparison used ObjectiveSA version
`2024.1.5.1`, commit
`324c73b8e172868b4ccb4a0121e3bd1cbc520c5c`. It can corroborate a
complete MP-step and binding match, but cannot add a target choice, default,
or compatibility claim. Raw vendor material, ObjectiveSA source, paths,
credentials, and licensed data are not republished.

The pinned ObjectiveSA source-manifest SHA-256 in the default review is
`d6107f1e10d2c957198c3cb082368033117e7e2ed2907eafb9eadc40607d295b`.

## Defaults and unresolved semantics

[Issue #82](https://github.com/spatialanalyzer/briosa/issues/82) reviewed
314 inactive convenience-default candidates. None became a Briosa default:
each affected public input remained required, omission was rejected, and the
SDK setter received only an explicit request value. This does not claim that
SpatialAnalyzer itself has no defaults. Of those candidates, 282 had only
exact-target samples, 16 conflicted with ObjectiveSA, and 16 came only from
ObjectiveSA; 276 affected mutating inputs and 38 read-only inputs. Each new
handwritten operation must still review its own presence and default behavior.

The reviewed proposal SHA-256 is
`1cb9d4e52b9371cdfbb3610edcb08f619824462a7eff4eb7ad3e3d2ed2c48556`
at Briosa commit `0d7ee3808dba1389e754d8955e3e7b46a853a233`.
The source queue SHA-256 is
`95cf36522c05952feeb882ed6e91c8803df5d08892ddc94b977afcbeaa666b00`;
the value-catalog and binding-registry review hashes are
`db4bcf2d5255b41e834247effd5ee8ff04ba16ed5aa19b518fdd99ae3dca7834`
and
`41f9beb505eaca647134c263c8d65af92ff13c0de5b4a637f794e87660891aaf`.
These identify the historical review; they are not current file checksums.

Exact-target observations that constrain special cases remain in the
[Variables validation record](variables-runtime-validation.md) and
[licensed lifecycle record](../licensed-local-lifecycle-validation.md).
The [string-setter observation](../testing/evidence/string-setters-2026-09-28.md)
records live `SetStringArg` success for the wildcard item-type and GD&T
options arguments where the sample's specialized setters are unavailable.
For example, `Get Working Frame Properties` alone may supply its documented
`Frame` type when its getter omits an embedded type; unknown literals still
fail closed. For SDK `ref object` lists, use `VariantWrapper`: a live
2026 probe rejected bare `object[]` for both string-reference list calls.
Collection-object-named SDK calls can carry either the 26-choice object domain
or the 42-choice item domain; choose per exact argument.

Six item lists bound to the collection object name list setter send each
entry's own item type: `DeleteFeatureChecks`, `EvaluateFeatureChecks`,
`FeatureInspectionAutoFilter`, `GenerateFeatureCheckSummary`,
`GenerateGeometryRelationshipSummary`, and `AutoMeasureBatchOfFeatures`. An
entry whose type is omitted or `UNSPECIFIED` is sent as `Any`. Fifteen GD&T
item and object references send an explicit `Any` as `Any`, and only an
omitted type takes the input's own type, such as `Feature Check`. On this
release, a licensed run saw `GenerateGeometryRelationshipSummary` succeed with
MP code `2` for a geometry relationship entry sent as `Any` and as
`Relationship`
([session 5 record](../testing/evidence/probe-session-5-2026.1.0529.7-2026-12-11.md)).
No typed entry has been run on the other five lists. No `Feature Check` entry
or reference, typed or sent as `Any`, has been run on any of these operations.
Probe 49's feature check steps need a `feature_check` fixture. They are the
opt-in scenario for a `Feature Check` entry in the summary list; see the
[probe session guide](../testing/licensed-probe-session.md).

SA 2026.1.0529.7 was observed listening on TCP 901, 902, and 903, with SDK
traffic observed on 902. These are observations, not a vendor-guaranteed
protocol behavior. After the first eligible SA instance closes, an already
open second instance did not inherit its SDK ports; a newly opened instance
was required. See the [runtime boundary](../../../../docs/architecture/runtime-boundary-and-lifecycle.md).

Live licensed observations of `Make a System String` with
`String Content` = `SA Version` and `Format String (Optional)` omitted returned
`SA 2026.1.0529.7 ( x64 )` on SA `2026.1.0529.7` (2026-11-29, MP result code
`2`, 24 ASCII characters) and `SA 2024.1.0508.5 ( x64 )` on SA `2024.1.0508.5`
(recorded on 2026-11-29 in
[the 2024 observation record](../../../2024.1.0508.5/docs/testing/evidence/sa-version-system-string-2026-11-29.md)),
both keeping vendor zero padding (`0529` and `0508`). These are observations
from one installation per release with matching SDK/SA pairs and no vendor
statement: variation across license editions, locales, or build variants is
unknown. A licensed mixed-release check on 2026-11-30 (Gate G2 in `#482`)
activated the `2026.1.0529.7` SDK with applications of both releases running,
SA `2024.1.0508.5` opened first: the readiness probe recognized
`2024.1.0508.5` and reported a runtime-verified mismatch, so the string did
not report the activated SDK's release
([mixed-release record](../testing/evidence/connected-sa-version-mixed-release-2026-11-30.md)).
That the SDK was attached to the `2024.1.0508.5` application is inferred from
the start order and the returned release, not observed. This is one
observation of one mixed pair on one station. A licensed check of a packaged
build on a matching station on 2026-12-01 (Gate G3 in `#482`) found that, with
no operator attestation, the server verified both versions as `2026.1.0529.7`
at runtime, became ready for MP work, and ran read-only operations. With
matching attestation configured for both versions, the server reported runtime
verification for both once the probe had finished. The packaged Control Center
reached **Ready for commands** with nothing saved in **Connection setup**
([packaged matching-station record](../testing/evidence/connected-sa-version-packaged-match-2026-12-01.md)).
That package was an unsigned local build from `main`, not a published
release. Future sessions of either kind start from the
[session template](../testing/evidence/connected-sa-version-session-template.md).
The
readiness probe remains **Provisional** and strictly accepts only
ordinal ASCII `SA <4-part-version> ( x64 )` up to 128 characters, discarding
the raw text inside the worker; an SA release without the `SA Version` choice
fails the probe's MP step as a probe failure rather than a mismatch.

The inventory, binding, and value importers and their freshness gates were
retired in [#132](https://github.com/spatialanalyzer/briosa/issues/132).
Git history retains the producing code. Refreshing evidence is a separate
reviewed task and must not block ordinary builds.

## Object and item references

See [single-name outputs](single-name-outputs.md) for the getter
bindings and their evidence limits, and [TCP fixture references](../operations/tcp-fixtures.md)
for the two encodings. The [item input map](../operations/typed-item-inputs.md)
lists the other 91 fields and describes this target’s evidence.
The retired importer [classified object and item references](https://github.com/spatialanalyzer/briosa/blob/0d7ee3808dba1389e754d8955e3e7b46a853a233/eng/New-ValueFamilyEvidence.ps1#L392-L405)
by words in the argument label and documented type. Review each binding
against the exact step, argument and SDK signature. Keep conflicts and
missing corroboration [open](https://github.com/spatialanalyzer/briosa/issues/628)
until they can be resolved.
