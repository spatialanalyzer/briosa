# Contract major 3

Status: released. Both exact-SA targets (`2026.1.0529.7` and `2024.1.0508.5`)
declared behavioral contract major 3, revision 0, for Server 0.10.0, and
revision 1 for
[Server 0.10.1](https://github.com/spatialanalyzer/briosa/releases/tag/v0.10.1);
see [revision 1](#revision-1). For
[Server 0.10.2](https://github.com/spatialanalyzer/briosa/releases/tag/v0.10.2),
published on 2026-11-28, and
[Server 0.11.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.11.0),
published on 2026-11-30, they declare major 3, revision 2. See
[revision 2](#revision-2) and the [Server 0.11.0 record](#server-0110).
Both targets declare [revision 3](#revision-3) starting with
[Server 0.12.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.12.0),
published on 2026-12-04, and continuing in
[Server 0.13.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.0),
published on 2026-12-08, and
[Server 0.13.1](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.1),
published on 2026-12-14. See the [Server 0.12.0 record](#server-0120),
the [Server 0.13.0 record](#server-0130) and the
[Server 0.13.1 record](#server-0131).
[Server 0.10.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.10.0)
was published on 2026-11-21 at 03:03 UTC (tag `v0.10.0` at
`ee16784d9fdaf67ce7d7bb0b68609a98fe403e1c`), with the first-party clients at
0.5.0 ([.NET](https://github.com/spatialanalyzer/briosa-dotnet/releases/tag/v0.5.0),
[JavaScript/TypeScript](https://github.com/spatialanalyzer/briosa-js/releases/tag/v0.5.0),
and [Python](https://github.com/spatialanalyzer/briosa-py/releases/tag/v0.5.0)).
Both signed server packages are published in the
[shared catalog](../../eng/publishing/catalog.json)
([briosa#390](https://github.com/spatialanalyzer/briosa/pull/390)) on
`https://briosa.dev/downloads`, and the release documentation and migration
guides are live on [briosa.dev](https://briosa.dev/)
([briosa-docs#134](https://github.com/spatialanalyzer/briosa-docs/pull/134)).

Wave 2b shipped as one planned behavioral release
([#244](https://github.com/spatialanalyzer/briosa/issues/244)). That decision
asked for each change to be classified against the accepted contract, 2.0,
before the version was assigned. This page is that record. It also holds the
frozen protocol checkpoint that the 0.5.0 clients built against, and the
release and validation record for Server 0.10.0.

## Classification

Several changes break callers of contract 2.0, so the release needed a new
contract major. Before 1.0, a new contract major moves the server's minor
version. Major 2 shipped as Server 0.9.0.

| Change | Pull request | Class | Where it is described |
| --- | --- | --- | --- |
| Named admission profiles and a narrower default; `Allow` and `Deny` removed | [#297](https://github.com/spatialanalyzer/briosa/pull/297) | Behavioral and operator breaking | [Admission profile migration](admission-profile-migration.md) |
| Ten request defaults flipped; request option guard | [#297](https://github.com/spatialanalyzer/briosa/pull/297) | Behavioral breaking | [Admission profile migration](admission-profile-migration.md) |
| `ReplaySafety.Unknown` denied; runtime-select replay marked unsafe | [#297](https://github.com/spatialanalyzer/briosa/pull/297) | Behavioral | [Admission profile migration](admission-profile-migration.md) |
| Duration-class execution budgets; separate readiness and startup bounds | [#298](https://github.com/spatialanalyzer/briosa/pull/298) | Behavioral, for operators | [Execution outcomes](../architecture/execution-outcomes-and-recovery.md) |
| `SDK_CALL_FAULTED` failure kind; interim mappings removed | [#301](https://github.com/spatialanalyzer/briosa/pull/301) | Additive enum value, behavioral breaking | [Client behavioral contract](../architecture/client-library-behavioral-contract.md) |
| Admission profile and per-operation classification in discovery | [#314](https://github.com/spatialanalyzer/briosa/pull/314) | Additive | [Admission profile migration](admission-profile-migration.md) |
| Cancelled queued work abandoned; accepted lifecycle exchanges detached | [#315](https://github.com/spatialanalyzer/briosa/pull/315) | Behavioral breaking | [Runtime boundary](../architecture/runtime-boundary-and-lifecycle.md) |
| D2 argument rules: omission, requiredness, and defaults | [#318](https://github.com/spatialanalyzer/briosa/pull/318), [#324](https://github.com/spatialanalyzer/briosa/pull/324), [#325](https://github.com/spatialanalyzer/briosa/pull/325) | Request-validation breaking | [Argument defaults migration](argument-defaults-migration.md) |
| SA process observation cost bounded; generation kept across a missed observation | [#319](https://github.com/spatialanalyzer/briosa/pull/319) | Compatible | [Runtime boundary](../architecture/runtime-boundary-and-lifecycle.md) |
| Six operations removed | [#320](https://github.com/spatialanalyzer/briosa/pull/320) | Protocol breaking, through the retirement ledger | [Operation retirement](operation-retirement.md) |
| SA interaction mode setting; `sa-modal-dialog-open` diagnostic | [#355](https://github.com/spatialanalyzer/briosa/pull/355) | Operator additive, behavioral | [Execution outcomes](../architecture/execution-outcomes-and-recovery.md) |
| Accepted launches detached; host shutdown sized from the lifecycle bounds | [#356](https://github.com/spatialanalyzer/briosa/pull/356) | Behavioral | [Runtime boundary](../architecture/runtime-boundary-and-lifecycle.md) |
| Two operations removed; fit seed optional | [#357](https://github.com/spatialanalyzer/briosa/pull/357) | Protocol breaking, through the retirement ledger; relaxing | [Operation retirement](operation-retirement.md), [argument defaults migration](argument-defaults-migration.md) |
| MP partial success (code 4) reported as a typed success | [#360](https://github.com/spatialanalyzer/briosa/pull/360) | Additive enum value, behavioral breaking | [Execution outcomes](../architecture/execution-outcomes-and-recovery.md#partial-success-mp-code-4) |
| Caller-cancellation kinds for lifecycle failures | [#363](https://github.com/spatialanalyzer/briosa/pull/363) | Additive enum values, behavioral | [Runtime boundary](../architecture/runtime-boundary-and-lifecycle.md) |
| Two cross-target wire conflicts kept target-specific ([#275](https://github.com/spatialanalyzer/briosa/issues/275)) | [#363](https://github.com/spatialanalyzer/briosa/pull/363) | No wire change; documented limitation for raw clients | Each target's `docs/operations/protocol-artifacts.md` |
| Major-1 retained clients retired from the live gate ([#250](https://github.com/spatialanalyzer/briosa/issues/250)) | [#363](https://github.com/spatialanalyzer/briosa/pull/363) | Release-gate policy | [Compatibility evidence](../../compatibility/README.md) |
| USMN accepts an empty `excluded_groups` list and skips its setter (licensed session 3, probe 33) | [#363](https://github.com/spatialanalyzer/briosa/pull/363) | Relaxing | [Argument defaults migration](argument-defaults-migration.md) |
| Vector-name-list runtime select removed; no operator could complete it in licensed session 3, so it is unverified | [#363](https://github.com/spatialanalyzer/briosa/pull/363) | Protocol breaking, through the retirement ledger | [Operation retirement](operation-retirement.md) |

## What major 3 leaves out

Major 3 is the Wave 2b release only. These stay with later waves or their
own decisions:

- capacity and request limits (F2, Wave 2c, [#245](https://github.com/spatialanalyzer/briosa/issues/245));
- local authentication ([#251](https://github.com/spatialanalyzer/briosa/issues/251));
- SDK ownership ([#252](https://github.com/spatialanalyzer/briosa/issues/252));
- cross-target structure ([#253](https://github.com/spatialanalyzer/briosa/issues/253));
- broader requiredness and default metadata, and deeper refactoring.

The presence-insensitive optional arguments in the F7 appendix of the
[argument defaults table](../../eng/classification/argument-defaults.md) stay
unchanged until licensed probes settle them.

Each later change is classified against the 3.x contract first, and only then
versioned. Raising an internal limit or adding an API can be compatible. A new
rejection of a request that 3.x accepts is breaking. Rejecting, before
dispatch, a request that could never have produced a correct result is a fix,
not a breaking change.

## Revision 1

Server 0.10.1 raises the declared revision of both targets from 0 to 1, once,
for the additive public fields of
[#397](https://github.com/spatialanalyzer/briosa/issues/397) and
[#400](https://github.com/spatialanalyzer/briosa/issues/400)
([maintainer decision](https://github.com/spatialanalyzer/briosa/issues/397#issuecomment-7088773261)).
Revision 1 is the first state that carries both: the lifecycle bounds and the
configured interaction mode in `GetServerInfo`, and the typed denial detail and
request options. The major stays 3. The rule above doesn't require a new
revision for an additive field; the maintainer chose one so that a client can
require these features. The published 0.5.0 clients require revision 0, so they accept
revision 1 and ignore the new fields. The 0.5.1 clients keep requiring
revision 0, in installation selection and in live discovery, so they still
work with Server 0.10.0.

| Change | Issue and pull request | Class | Where it is described |
| --- | --- | --- | --- |
| `GetServerInfo` reports the effective lifecycle bounds and the configured SpatialAnalyzer interaction mode | [#400](https://github.com/spatialanalyzer/briosa/issues/400), [#422](https://github.com/spatialanalyzer/briosa/pull/422) | Additive. Response fields only; the 0.5.0 clients ignore them | [Client behavioral contract](../architecture/client-library-behavioral-contract.md#startup-budget-from-published-lifecycle-bounds) |
| A denied call carries typed denial detail; a denied capability names its flag; discovery describes request options | [#397](https://github.com/spatialanalyzer/briosa/issues/397), [#424](https://github.com/spatialanalyzer/briosa/pull/424) | Additive. No request that Server 0.10.0 accepts is rejected, and the denied call's status, kind, disposition, guidance, and diagnostic code are unchanged | [Client behavioral contract](../architecture/client-library-behavioral-contract.md#compatibility-and-capabilities) |

The [compatibility matrix](../../compatibility/matrix.json) kept declaring
3.0 until the Server 0.10.1 release evidence was recorded
([#458](https://github.com/spatialanalyzer/briosa/pull/458)); it then recorded
3.1 until the Server 0.10.2 evidence replaced it (see [revision 2](#revision-2)).

## Revision 2

[Server 0.10.2](https://github.com/spatialanalyzer/briosa/releases/tag/v0.10.2),
published on 2026-11-28 (tag `v0.10.2` at
`5ca27a84ed7f80e7dd12cc0e6c0238e71090421e`), raises the declared revision of
both targets from 1 to 2, once, for the three additive Phase 1 enablers of the agent interface
([#440](https://github.com/spatialanalyzer/briosa/issues/440)). The maintainer
decided on one bump, made by the
[#443](https://github.com/spatialanalyzer/briosa/issues/443) pull request,
[#462](https://github.com/spatialanalyzer/briosa/pull/462) (merged as `5ca27a84`),
which merged last of the three, after [#460](https://github.com/spatialanalyzer/briosa/pull/460)
(merged as `2425a64e`) and [#459](https://github.com/spatialanalyzer/briosa/pull/459)
(merged as `b187cf9d`). Revision 2 is therefore the first state that carries all
three, and a client that sees revision 2 or later can rely on each of them. The
caller restriction is the reason the bump matters: a server before 0.10.2
silently ignores the `briosa-caller-restriction` header, so a caller that relies
on the header must require revision 2 first. The major stays 3. No request that
Server 0.10.0 accepts without the header is rejected. The published 0.5.0 and
0.5.1 clients, and the JavaScript 0.5.2 clients, require revision 0, in
installation selection and in live discovery, so they accept revision 2 and
ignore the new fields.

| Change | Issue and pull request | Class | Where it is described |
| --- | --- | --- | --- |
| A validation failure names the first invalid request field and the constraint it did not meet (`OperationError.request_validation`, field 12) | [#442](https://github.com/spatialanalyzer/briosa/issues/442), [#459](https://github.com/spatialanalyzer/briosa/pull/459) (merged) | Additive. No accepted request is rejected and no rejected request is accepted; only reporting changed. The status, text, kind, diagnostic code, disposition, and guidance are unchanged | [Client behavioral contract](../architecture/client-library-behavioral-contract.md#compatibility-and-capabilities), each target's `docs/operations/request-validation.md` |
| Discovery reports each capability's exact MP step (`OperationCapability.mp_step`), and the server package bundles `descriptor/briosa.protoset` | [#444](https://github.com/spatialanalyzer/briosa/issues/444), [#460](https://github.com/spatialanalyzer/briosa/pull/460) (merged) | Additive. A response field and a package file; the 0.5.x clients ignore both | Each target's `docs/operations/health-and-discovery.md` and `docs/operations/windows-package.md` |
| A per-call `briosa-caller-restriction` header narrows admission inside `OperationPolicy`; caller denials report `CALLER_PROFILE` or `CALLER_FLAG` with `caller_admission_profile` (field 5) or `caller_denied_flag` (field 6) | [#443](https://github.com/spatialanalyzer/briosa/issues/443), [#462](https://github.com/spatialanalyzer/briosa/pull/462) (merged) | Additive. A call without the header is decided, reported, and audited as before. Only a call that sends the new header can be rejected for it, and the 0.5.x clients never send it | [Client behavioral contract](../architecture/client-library-behavioral-contract.md#compatibility-and-capabilities), each target's `docs/operations/command-policy-and-auditing.md` |

The caller restriction adds step 8 to the admission precedence. It is a per-call
input outside the policy fingerprint, which keeps describing the server's
configuration. `OperationPolicy.SemanticsVersion` stays 1: its rule asks for a
new version when the evaluator decides the same fingerprint inputs differently,
and a call without the header is decided exactly as before. Discovery does not
read the header; making it do so is
[#463](https://github.com/spatialanalyzer/briosa/issues/463).

The [compatibility matrix](../../compatibility/matrix.json) kept recording 3.1
until the Server 0.10.2 release evidence was recorded
([#468](https://github.com/spatialanalyzer/briosa/pull/468)); it recorded 3.2 through Server 0.11.0.
The evidence is the 20 reports of the
[release run](https://github.com/spatialanalyzer/briosa/actions/runs/46093557613)
under `compatibility/evidence/2026-11-28/`, described in the
[compatibility record](../../compatibility/README.md).

### Server 0.11.0

[Server 0.11.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.11.0)
was published on 2026-11-30 at 19:19:38 UTC (tag `v0.11.0` at
`e0f64975ed676c9ed9bc5942fd04fc65103b8a73`). Both exact targets retain contract
major 3, revision 2. The release adds the read-only, attach-only JSON CLI and
local stdio MCP server to the SpatialAnalyzer 2026.1.0529.7 Windows package.
The server, worker, and public protocol for both targets match Server 0.10.2.

The [release run](https://github.com/spatialanalyzer/briosa/actions/runs/46336324995)
passed all 30 jobs on its first attempt. Its retained-client gate produced
[20 reports](../../compatibility/evidence/2026-11-30/) for the
[compatibility matrix](../../compatibility/matrix.json). The 14 accepted
client packages passed 224 fake-SDK scenario runs, and six published 0.4.0
client packages rejected Server 0.11.0 before launch. Before publication, the
signed-draft acceptance recorded 20 of 20 successful client-selection probes
with 0.11.0 installed and 20 of 20 after removing it.
[Signed-draft acceptance record](https://github.com/spatialanalyzer/briosa/issues/486#issuecomment-7267922409)

The release gate used a fake SDK. A separate licensed smoke check on
SpatialAnalyzer 2026.1.0529.7 passed 26 steps for the signed CLI and MCP
package, with one nonfatal warning about the interaction mode. The check
used the operator's confirmation of the connected SpatialAnalyzer version.
[Licensed smoke record](https://github.com/spatialanalyzer/briosa/issues/486#issuecomment-7278545450)

| SpatialAnalyzer target | Windows server ZIP SHA-256 | Protocol ZIP SHA-256 | Client conformance ZIP SHA-256 |
| --- | --- | --- | --- |
| 2026.1.0529.7 | `624d195785487d81798ad2016ceaf635351026222eb61fed5713e5af6dbe37fb` | `05e9709fc901d645ccd1cb52984a0ba424f1f20a47f63efaec472583fc9c8634` | `9cebe6a0899a6fd32842c95caec399b309ded4b5197653cf92bdcb254f9393f5` |
| 2024.1.0508.5 | `139b3bdbe2cc64b40d51892fadee1667197af539573e0d5d3dea36cba2db89d6` | `9d5b467c6b4b2d92fdfeca495bf862d3ef4541b178719eadedf5ff492202b880` | `c6b78a24db7b97e7b9d7fe234a47ee7432bf85fdd221496f68ce6ccb2ffbb839` |

## Revision 3

Server 0.12.0 raises the declared revision of both exact-SA targets
from 2 to 3. During readiness, the server uses the bounded `Make a System String`
probe with the `SA Version` choice to identify the connected SpatialAnalyzer
release and prove the execution channel. A runtime-verified mismatch blocks MP
readiness even if the operator attested an exact match. A matching operator
attestation remains a fallback when the probe succeeds but returns
unrecognized version text. [Epic #476](https://github.com/spatialanalyzer/briosa/issues/476)

Reading the release this way is **Provisional** until the vendor confirms the
string's format and meaning. Four local licensed evidence records support
this declaration. SpatialAnalyzer 2024.1.0508.5 returned `SA 2024.1.0508.5 ( x64 )`
for the step
([record](../../targets/2024.1.0508.5/docs/testing/evidence/sa-version-system-string-2026-11-29.md)).
On a station running both releases, the 2026.1.0529.7 server's probe recognized
`2024.1.0508.5` while the activated SDK was `2026.1.0529.7`, so the string did
not report the SDK's release; that the SDK was attached to the 2024.1.0508.5
application is inferred, not observed
([record](../../targets/2026.1.0529.7/docs/testing/evidence/connected-sa-version-mixed-release-2026-11-30.md)).
On a matching SpatialAnalyzer 2026.1.0529.7 station, a packaged 2026.1.0529.7
build verified both versions at runtime with no attestation, and reported
runtime verification for both when matching attestation was also configured
([record](../../targets/2026.1.0529.7/docs/testing/evidence/connected-sa-version-packaged-match-2026-12-01.md),
[#482](https://github.com/spatialanalyzer/briosa/issues/482)).
A packaged 2024.1.0508.5 build gave the same two results on a matching
SpatialAnalyzer 2024.1.0508.5 station
([record](../../targets/2024.1.0508.5/docs/testing/evidence/connected-sa-version-packaged-match-2026-12-02.md),
[#483](https://github.com/spatialanalyzer/briosa/issues/483)).

Both packaged checks used an unsigned local build on one installation, and
neither is protected licensed validation. Every probe in them returned a
recognized version on a matching pair. The one mismatch observed is the
mixed-release check above, with the 2026.1.0529.7 server. The fallback for
unrecognized text has portable test coverage only.

This is an additive behavioral revision. The major stays 3, and the public
protobuf fields, enum values, and diagnostic codes are unchanged. The published
0.5.x clients require major 3, minimum revision 0, and work unchanged. The
published 0.4.0 clients require major 2 and remain incompatible.

The [compatibility matrix](../../compatibility/matrix.json) kept recording 3.2
until the Server 0.12.0 release evidence was recorded; it now records 3.3. See
the Server 0.12.0, Server 0.13.0 and Server 0.13.1 release records below for
the published packages and retained-client results.

### Server 0.12.0

[Server 0.12.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.12.0)
was published on 2026-12-04 at 16:06:14 UTC (tag `v0.12.0` at
`4e443becb0a5db2d510d198d5b6a902e76a6699a`). Both exact targets declare
contract major 3, revision 3. On both targets, the readiness probe reads the
connected SpatialAnalyzer version at runtime, as described above. The
SpatialAnalyzer 2026.1.0529.7 Windows package also adds lifecycle status and
opt-in SDK and application lifecycle commands to the JSON CLI and local stdio
MCP server ([Epic #493](https://github.com/spatialanalyzer/briosa/issues/493)).
The public protobuf messages, fields, enum values, and RPCs match Server
0.11.0. Two comment blocks changed in each target's `discovery.proto`, so each
target's `descriptor/briosa.protoset` has a new SHA-256.

The [release run](https://github.com/spatialanalyzer/briosa/actions/runs/47269723151)
passed all 30 jobs on its first attempt, and no job was rerun. Its
retained-client gate produced
[20 reports](../../compatibility/evidence/2026-12-04/) for the
[compatibility matrix](../../compatibility/matrix.json). The 14 accepted
client packages passed 224 fake-SDK scenario runs, and six published 0.4.0
client packages rejected Server 0.12.0 before launch. Before publication, the
signed-draft acceptance recorded 20 of 20 successful client-selection probes
with Servers 0.9.2, 0.11.0, and 0.12.0 installed and 20 of 20 after removing
0.12.0. With a fake worker and no saved connected-SA version, each signed
server reported a runtime-verified match and became ready for MP work. With a
fake worker that returned the other target's release, Connect was refused with
`runtime-identity-not-ready`. The versions in those two checks came from the
fake worker. [Signed-draft acceptance record](https://github.com/spatialanalyzer/briosa/issues/513#issuecomment-7410868779)

The release gate and the signed-draft acceptance used a fake SDK. On
2026-12-04, a separate licensed smoke check ran the signed CLI and MCP server
against the signed Server 0.12.0 from the same Windows package for
SpatialAnalyzer 2026.1.0529.7, connected to a licensed SpatialAnalyzer
2026.1.0529.7. It passed 26 steps in one run, including six read-only MP calls
that completed with MP code 2. The signed server reported the activated SDK
and the connected SpatialAnalyzer as 2026.1.0529.7, each verified at runtime
and each an exact match. One nonfatal check did not pass because the server's
interaction mode was left unchanged rather than set to Silent. Later on
2026-12-04, a separate licensed lifecycle check on that signed 2026.1.0529.7
build passed status, Start, Connect, Stop, and one read-only query over the CLI
and MCP, and Launch and Close over the CLI, with the remaining lifecycle gaps
tested against fakes only
([licensed lifecycle record](../../targets/2026.1.0529.7/docs/testing/evidence/cli-lifecycle-licensed-2026-12-04.md),
[#497](https://github.com/spatialanalyzer/briosa/issues/497)). Nothing licensed
ran against the signed 2024.1.0508.5 package. Reading the connected version
stays **Provisional** until the vendor confirms the format and meaning of the
`SA Version` text.
[Licensed smoke record](https://github.com/spatialanalyzer/briosa/issues/513#issuecomment-7416841321)

| SpatialAnalyzer target | Windows server ZIP SHA-256 | Protocol ZIP SHA-256 | Client conformance ZIP SHA-256 | `descriptor/briosa.protoset` SHA-256 |
| --- | --- | --- | --- | --- |
| 2026.1.0529.7 | `5e08223575fe80a882708a8ad3e9c5c1a3ac54c3e67d8f1cd7b2ebdb9f420914` | `856644a56c573f8f37a12600cbd18d7faa58ed420a0683f279202eefbed94452` | `1e08aa6371d02ff87d8c955e4a43961184ab35f77eff7d51dcd96e4c1bd25314` | `087741893e8b309d28f48f54d84d800edc77ae1b02c9a9cdaee7cd7649a0ea6e` |
| 2024.1.0508.5 | `265ce93c4f9f07b446bf209714b8a3b20471ac9f9f38809e241ad21f1cd363ac` | `f30e8894d3f8b192ad9ed05b6884b97b79b4962b772a18d6b4d8a11e6b42e1bb` | `19ab3cb4e72f87218fa79cafde0cc68dcb2e7de1cd78026ab543c04643e72d5b` | `954e17bf5d9f608b8d9ec70c11c4af73cecb615becbae923ed88838a8f0512a5` |

### Server 0.13.0

[Server 0.13.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.0)
was published on 2026-12-08 at 01:20:31 UTC (tag `v0.13.0` at
`68c989637d67d1380ccfd9dfb9f2f20db96216d6`). Both exact targets retain contract
major 3, revision 3. The SpatialAnalyzer 2024.1.0508.5 Windows package ships
`Briosa.Cli.exe` (JSON CLI, local stdio MCP server, read-only lifecycle status,
and opt-in SDK and application lifecycle commands) for the first time
([#498](https://github.com/spatialanalyzer/briosa/issues/498),
[#531](https://github.com/spatialanalyzer/briosa/pull/531),
[#532](https://github.com/spatialanalyzer/briosa/pull/532)). On both targets,
the release adds consistent caller-cancellation reporting on CLI and MCP
lifecycle commands ([#523](https://github.com/spatialanalyzer/briosa/issues/523),
[#530](https://github.com/spatialanalyzer/briosa/pull/530),
[#531](https://github.com/spatialanalyzer/briosa/pull/531)), declares
`longPathAware` in the application manifest of the five Briosa executables per
package (`Briosa.Server.exe`, `Briosa.Worker.exe`, `Briosa.Cli.exe`,
`Briosa.ControlCenter.exe`, and `desktop/Briosa.ControlCenter.App.exe`;
Microsoft's bundled `createdump.exe` does not)
([#519](https://github.com/spatialanalyzer/briosa/issues/519),
[#527](https://github.com/spatialanalyzer/briosa/pull/527),
[#531](https://github.com/spatialanalyzer/briosa/pull/531)), and builds all 25
generated protocol descriptors on one thread at start-up in `Briosa.Server.exe`
and `Briosa.Cli.exe mcp`
([#537](https://github.com/spatialanalyzer/briosa/issues/537),
[#538](https://github.com/spatialanalyzer/briosa/pull/538)). On both targets,
the `.proto` files and `conformance/client/v1/` are byte-identical to Server
0.12.0, and each target's `descriptor/briosa.protoset` has the same SHA-256 as
in Server 0.12.0.

The [release run](https://github.com/spatialanalyzer/briosa/actions/runs/47940315253)
passed all 30 jobs on its first attempt, and no job was rerun. Its
retained-client gate produced
[20 reports](../../compatibility/evidence/2026-12-08/) for the
[compatibility matrix](../../compatibility/matrix.json). The 14 accepted
client packages passed 224 fake-SDK scenario runs, and six published 0.4.0
client packages rejected Server 0.13.0 before launch. Before publication, the
signed-draft acceptance verified all 18 draft assets, all 16 timestamped
first-party signatures per target (including `Briosa.Cli.exe` and
`Briosa.Cli.dll` in both packages), 875 `files.sha256` entries (876 files
total), and 26 notice components per target. It installed Server 0.13.0 beside
0.12.0 and 0.9.2 with
[Installer 0.4.1](https://github.com/spatialanalyzer/briosa-installer/releases/tag/v0.4.1),
verified repair after tampering (`Briosa.Cli.dll` on `2024.1.0508.5`,
`LICENSE.txt` on `2026.1.0529.7`) and removal, and recorded 20 of 20 successful
client-selection probes with 0.13.0 installed and 20 of 20 after removing it.
With a fake worker and no saved connected-SA version, each signed server
reported a runtime-verified match and became ready for MP work; with a fake
worker returning the other target's release, Connect was refused with
`runtime-identity-not-ready`. On both targets, `eng/Test-CliScenarios.ps1`
passed against the signed ZIP with a fake worker and fake application (36
passed scenario checks, 0 skips, and 10 of 10 packaged tests per target),
including the 260-character CLI `.deps.json` check (`LongPathsEnabled` = `1`),
and three mixed-version CLI/server spot checks passed (SA 2024 CLI 0.13.0 with
Server 0.12.0; SA 2026 CLI 0.13.0 with Server 0.12.0; SA 2026 CLI 0.12.0 with
Server 0.13.0). Across five alternating fresh-process samples per target on one
Windows machine, signed `Briosa.Server.exe` and `Briosa.Cli.exe mcp` median
start-up times were 2,046 ms and 1,138 ms for `2026.1.0529.7`, and 2,047 ms and
1,106 ms for `2024.1.0508.5`.
[Signed-draft acceptance record](https://github.com/spatialanalyzer/briosa/issues/539#issuecomment-7501123484)

The release gate and the signed-draft acceptance used a fake SDK. No licensed
SpatialAnalyzer check has been run against the signed Server 0.13.0 packages.
On SpatialAnalyzer `2024.1.0508.5`, `Briosa.Cli.exe` and its MCP server have
been tested only with fake servers, fake workers and a simulated
SpatialAnalyzer application
([#534](https://github.com/spatialanalyzer/briosa/issues/534)). On
SpatialAnalyzer `2026.1.0529.7`, the 2026-12-04 licensed CLI lifecycle runs
belong to signed Server 0.12.0 (recorded above). Reading the connected
SpatialAnalyzer version stays **Provisional** on both targets until the vendor
confirms the format and meaning of the `SA Version` text.

| SpatialAnalyzer target | Windows server ZIP SHA-256 | Protocol ZIP SHA-256 | Client conformance ZIP SHA-256 | `descriptor/briosa.protoset` SHA-256 |
| --- | --- | --- | --- | --- |
| 2026.1.0529.7 | `dd5127583648179d3145afa065894601fa59540f6edc4b9f8cf7a6a1c0790b9a` | `8c4e05d586b1f9a62f2746e7f29da1d0dd8f278cbcaf8898fff6b9c54be4a359` | `42af65f3ed5a5b21bb82a4d66ac7ff6b160c8e39990e4d8d8a367ecf4e596902` | `087741893e8b309d28f48f54d84d800edc77ae1b02c9a9cdaee7cd7649a0ea6e` |
| 2024.1.0508.5 | `9e925575f85394bc890f762c1bc2caa339e1e81bb8314e0e0e5ac2698f62cfdf` | `058929acfddedd7a2453d583b237b32ca62d65a79f5ebcc0c108fa9e223cb0de` | `b516530f1bd4d46d3a21f3e5cea250027e8b5810b357f6e262e9e8491a4965c4` | `954e17bf5d9f608b8d9ec70c11c4af73cecb615becbae923ed88838a8f0512a5` |

### Server 0.13.1

[Server 0.13.1](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.1)
was published on 2026-12-14 (tag `v0.13.1` at
`26f80ca4dee0f377ad52ff68c27f2a089bf878c2`) for SpatialAnalyzer 2024.1.0508.5
and 2026.1.0529.7. Both exact targets keep `major` 3 and `revision` 3 in
`compatibility.json`. The published 0.5.x clients work unchanged, and
published 0.4.0 clients still use Server 0.9.x. For a new installation,
choose .NET 0.5.2, Python 0.5.3 or JavaScript/TypeScript 0.5.3 for the same
SpatialAnalyzer release. The JavaScript/TypeScript issue with a missing reply
after a large response remains open
([#450](https://github.com/spatialanalyzer/briosa/issues/450)).

On both targets, the RPCs, messages, fields and enum values match Server
0.13.0, and `conformance/client/v1/` is byte-identical to Server 0.13.0.
Comments changed in `operation_outcomes.proto`, `relationship_operations.proto`
and `view_control.proto`, so each target's `descriptor/briosa.protoset` has a
new SHA-256. Bindings generated for Server 0.13.0 keep working.

The private protocol between the server and its worker moved from version 27
to version 28. Upgrade the server and worker together from the same package,
and update any override of `Briosa:Worker:ExecutablePath`.

The release changes these inputs and defaults.

- For `SetRelationshipAssociatedData`, supply one to four nonempty lists ([#556](https://github.com/spatialanalyzer/briosa/issues/556)).
  On SA 2026.1.0529.7, `ExtractGeometryFromPointClouds` accepts omitted
  bounding points
  ([#557](https://github.com/spatialanalyzer/briosa/issues/557)). The server
  skips the SDK setter for each omitted list. To omit these inputs,
  use .NET 0.5.2 or Python 0.5.2 or 0.5.3. JavaScript/TypeScript 0.5.3 still
  requires all of them. See the
  [relationship list guide](argument-defaults-migration.md#relationship-lists).
- Omitted general mesh sizes use 0.05 for the maximum triangle size and 0.25
  for the smallest hole diameter
  ([#552](https://github.com/spatialanalyzer/briosa/issues/552)). Server 0.13.0
  sent zero for either omitted size. `GenerateGeneralMesh` now rejects
  `json_file.embedded_file = true` before dispatch with `SUPPORTED_CHOICE`
  on `json_file.embedded_file`. Server 0.13.0 passed the path to
  SpatialAnalyzer as an external file even when the flag was true.
- Six operations now send the type chosen for each item in a list
  ([#550](https://github.com/spatialanalyzer/briosa/issues/550)).
  These are `FeatureInspectionAutoFilter`, `EvaluateFeatureChecks`,
  `GenerateFeatureCheckSummary`, `DeleteFeatureChecks`,
  `AutoMeasureBatchOfFeatures` and `GenerateGeometryRelationshipSummary`.
  Server 0.13.0 sent `ITEM_TYPE_ANY` for every entry. Check the types in
  existing requests. The affected GD&T references also preserve the
  supplied object type.
- Omitting `criteria` or `points_to_objects_map_name` in the affected
  relationship operations sends an empty string in place of the word
  `Empty` ([#553](https://github.com/spatialanalyzer/briosa/issues/553)).
  On SA 2026.1.0529.7, the same change applies to `measurement_mode` and
  `surface_face_list`. On that target, omitting
  `non_geom_rel_vg_default_prefix` now sends `Auto Vectors:` followed by one
  space. Supply `Auto Vectors:` explicitly to keep the old spelling.
- The default relationship watch window colors are blue text on white with
  red highlighting. The default ellipsoid color is magenta
  ([#560](https://github.com/spatialanalyzer/briosa/issues/560)). Server
  0.13.0 used red for all four defaults.
- Ambiguous joined names and blank delete names fail before dispatch
  ([#558](https://github.com/spatialanalyzer/briosa/issues/558)).
  For `GetDatumMeasurements` and `SetDatumMeasurements`, omitting
  `datum.item_type` selects `ITEM_TYPE_ANY`. Explicit zero
  (`ITEM_TYPE_UNSPECIFIED`) still fails. The `ItemType` name without its
  prefix must now also exist in `ObjectType`. For a plane, use
  `ITEM_TYPE_PLANE` (26). The number 17 for `OBJECT_TYPE_PLANE` means
  `ITEM_TYPE_ELLIPSE` in this field. `ITEM_TYPE_EVENT` now fails with
  `InvalidArgument` and `SUPPORTED_CHOICE` on `datum.item_type`.

It also changes these results and diagnostics.

- Single-object selection returns the selected object's own type
  ([#543](https://github.com/spatialanalyzer/briosa/issues/543)). ZXZ and ZYZ
  decomposition verifies that its three angles rebuild the input rotation
  ([#554](https://github.com/spatialanalyzer/briosa/issues/554)).
- For Highlight Objects and Highlight Relationships, send names and set the
  corresponding flag to `true` to highlight them. A false or omitted flag
  removes the named highlights. With no names and a false or omitted flag,
  the worker skips the list setter. That sequence cleared both visible
  highlights for each operation in each target's licensed check
  ([#555](https://github.com/spatialanalyzer/briosa/issues/555)).
- Invalid configuration ends server startup with exit status 2, and an
  endpoint bind failure ends it with 3
  ([#564](https://github.com/spatialanalyzer/briosa/issues/564)).
- A queued or later MP request refused with `sdk-recovery-required` did
  not start ([#563](https://github.com/spatialanalyzer/briosa/issues/563)).
  When recovery is available for that request's SDK generation, Server
  0.13.1 reports this code in cases where Server 0.13.0 could report
  `worker-not-ready` or `worker-execution-queue-closed`.
  Check the interrupted call's disposition separately. Its outcome can
  remain unknown. Never replay it automatically. CLI and MCP
  failures keep watchdog and readiness codes
  ([#565](https://github.com/spatialanalyzer/briosa/issues/565)), and CLI input
  errors keep positions in the original file
  ([#566](https://github.com/spatialanalyzer/briosa/issues/566)).
- Requests abandoned before the worker takes them release their queue slots
  and reserved bytes
  ([#562](https://github.com/spatialanalyzer/briosa/issues/562)). Output
  retrieval diagnostics name selected nested fields by full path, including
  `metrics.first_pass_minimum_error`
  ([#559](https://github.com/spatialanalyzer/briosa/issues/559)).
  The relationship read still reports `point_groups` for that list.
- Control Center keeps lifecycle actions tied to the reviewed server and SDK
  generation ([#567](https://github.com/spatialanalyzer/briosa/issues/567)),
  and a fallback version in Connection setup needs four numeric components
  ([#568](https://github.com/spatialanalyzer/briosa/issues/568)).

In the [release gate](https://github.com/spatialanalyzer/briosa/actions/runs/49251458364),
all 33 checks that run before signing passed, including the 26 jobs of the
retained-client gate. That gate produced
[26 reports](../../compatibility/evidence/2026-12-14/) for the
[compatibility matrix](../../compatibility/matrix.json). The 20 accepted
client packages passed 320 fake-SDK scenario runs, and six published 0.4.0
client packages rejected Server 0.13.1 before launch. A rejection proves
installation/startup rejection only. This is the first server release gate
to include .NET and Python 0.5.2 and JavaScript/TypeScript 0.5.3.

Licensed checks on 2026-12-13 covered both targets with a pre-release build
([SA 2024 record](../../targets/2024.1.0508.5/docs/testing/evidence/probe-session-6-2024.1.0508.5-2026-12-13.md),
[SA 2026 record](../../targets/2026.1.0529.7/docs/testing/evidence/probe-session-6-2026.1.0529.7-2026-12-13.md),
[#573](https://github.com/spatialanalyzer/briosa/issues/573)). These limits
remain.

- The checks verified the Euler calculation in a test program and the
  highlight sequence in the worker. Portable tests exercised the revised
  public RPCs with a simulated SDK. The revised Euler and highlight RPCs still
  need licensed confirmation on each target.
- On a fresh fit on each release, the worker retrieved the relationship
  type and individual points. The three remaining list getters refused.
  For this pattern, `GetRelationshipAssociatedData` reports `DataLoss`,
  `Completed` and `sdk-output-retrieval-failed`. If the worker also reports a
  per-call SDK getter fault, the call reports `sdk-output-getter-faulted`.
  A refused sibling keeps
  `sdk-output-retrieval-failed` in its own row. Neither case returns a
  partial result. A refusal does not mean the list was empty. Do not
  repeat the call to recover missing lists. If the worker exits before
  replying after dispatch, completion can be unknown. Follow the returned
  recovery and replay guidance.
- The checks did not establish whether SpatialAnalyzer preserves or clears
  the associations of an omitted relationship list.
- Left-handed frame copies use unsigned axis names
  ([#551](https://github.com/spatialanalyzer/briosa/issues/551)). The
  pre-release transform checks did not establish which coordinate reversed.
  In separate checks on [SA 2024.1.0508.5](../../targets/2024.1.0508.5/docs/testing/evidence/probe-session-7-2024.1.0508.5-2026-12-15.md)
  and [SA 2026.1.0529.7](../../targets/2026.1.0529.7/docs/testing/evidence/probe-session-7-2026.1.0529.7-2026-12-15.md),
  four points read through each published server showed only the requested
  reversal and an unchanged origin for each copy. This finding applies to
  the tested fixtures. Both radial checks stopped with an unknown outcome
  on the first shipped positive X trial. An axis error dialog appeared on
  each target. No unsigned radial trial ran. Both projection bindings
  remain unchanged. The [follow-up](https://github.com/spatialanalyzer/briosa/issues/614)
  concerns radial projection only.
- Frame-set import and export keep their existing layout choices. On SA
  2026.1.0529.7, an import stopped with unknown completion and was never
  repeated. On SA 2024.1.0508.5, that import was excluded.
- Reading the connected SpatialAnalyzer version stays **Provisional** on both
  targets until the vendor confirms the format and meaning of the
  `SA Version` text.

The SHA-256 values below identify the published ZIPs and the descriptor
inside each protocol ZIP.

| SpatialAnalyzer target | Windows server ZIP SHA-256 | Protocol ZIP SHA-256 | Client conformance ZIP SHA-256 | `descriptor/briosa.protoset` SHA-256 |
| --- | --- | --- | --- | --- |
| 2026.1.0529.7 | `5d232a3b9ca1145e0f96e93a96d20d85c6ab5efef959e799dedca2d51cb1c8ff` | `90fadc56b83c6ebfe73553cd829c132b6089bb04649bb82bbf9ae4e5f0d8b884` | `7420cffbdb01ade0ee9e91210dd9d71ce99ae5a0664e03c54355e7de090a2a9e` | `4fe8e929046e5e1bff968273819b1736b6c7ba74cd18ec5fd317f28ece98569b` |
| 2024.1.0508.5 | `28aa2924c2b3d8da098d7f574453fd5b42eae2cef2ae1de7fd43f15af37182f0` | `ba78af047939d6cbacd76cd01e3a6c439823908d4bf97a95b55586bd3d5b2a83` | `3e9ec82d8de3683ac2cbcd3deb7cb392c53f06c4fe4117c79edb25818c8e23a3` | `f61f27cff5e9e88c74044c544097f6d30e96bd130997ed74aeec53f47bf6ab8f` |

## Protocol checkpoint

The 0.5.0 clients built against a frozen checkpoint of the freeze change, as
[R17](r17-portable-validation.md) did for major 2. Each client pins the
checkpoint's source commit in its `protocol.lock.json`.

The checkpoint was cut after licensed probe session 3 (2026-11-09), whose two
changes it includes: the retired vector-name-list runtime select and the USMN
excluded-groups mapping. Each target's protocol ZIP was built three times as
version `0.10.0-dev.1` from the source commit below, and the builds are
byte-identical. Each passed the reproducibility, descriptor, manifest, and
checksum checks of `eng/Test-ProtocolArtifact.ps1`, and its provenance records
contract major 3, revision 0, and that source commit.

| Target | Protocol ZIP SHA-256 | Descriptor SHA-256 |
| --- | --- | --- |
| 2026.1.0529.7 | `0bf2b7f216a8d1040bd416b4566cf6c53a13f398ec81657dc91b674e0f45cae3` | `aa938e86fc62627d58994953398da3b7dc6a202f5f3c90e778bbddccda0261f8` |
| 2024.1.0508.5 | `5c18656b8148e50b428351a9f67b34d5fba5f43b25eb6ba7f0ad920390d12396` | `15f5e8370436412ed571a13f1a12249eaebcd46f8f63c6db87ee7445b4b0b359` |

Checkpoint version: `0.10.0-dev.1`. Source commit:
`2960705eb3152646513dca2b5d2043cd7cfffb75`.

The released [Server 0.10.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.10.0)
protocol is identical to this frozen checkpoint. In the published release
protocol archives from `ee16784d9fdaf67ce7d7bb0b68609a98fe403e1c`, each
archive's `descriptor/briosa.protoset` hashes to the checkpoint descriptor
SHA-256 above (`aa938e86fc62627d58994953398da3b7dc6a202f5f3c90e778bbddccda0261f8`
for `2026.1.0529.7` and
`15f5e8370436412ed571a13f1a12249eaebcd46f8f63c6db87ee7445b4b0b359` for
`2024.1.0508.5`), and each provenance file records contract major 3, revision 0,
and that release revision. The release protocol ZIP digests differ from the
checkpoint's (`8dfb579434997ee4d6b07500810575d16b32499ccff57b4b4c1f278afa2c16f8`
for `2026.1.0529.7` and
`cfec0dfad6f6d388ca0d924ff7cf5985b36c2e85c1abe608c791d184a6e8c372` for
`2024.1.0508.5`), as expected, because each archive manifest carries the release
version (`0.10.0`) and source revision.

## Release record

Server 0.10.0 was promoted after completing the release sequence below:

1. **0.5.0 clients published and pinned (done, 2026-11-13 and 2026-11-20).**
   All six 0.5.0 client packages (.NET, JavaScript/TypeScript, and Python, one
   per exact target) were published to NuGet, npm, and PyPI on 2026-11-13, with
   their GitHub `v0.5.0` releases published on 2026-11-20:
   [briosa-dotnet v0.5.0](https://github.com/spatialanalyzer/briosa-dotnet/releases/tag/v0.5.0)
   (`bc722444`),
   [briosa-js v0.5.0](https://github.com/spatialanalyzer/briosa-js/releases/tag/v0.5.0)
   (`b94fce3f`), and
   [briosa-py v0.5.0](https://github.com/spatialanalyzer/briosa-py/releases/tag/v0.5.0)
   (`cae6e535`).
   [briosa#381](https://github.com/spatialanalyzer/briosa/pull/381) (merged
   2026-11-20 as `ee16784d9fdaf67ce7d7bb0b68609a98fe403e1c`) pinned the six
   published registry packages in
   [`compatibility/retained-clients.json`](../../compatibility/retained-clients.json)
   for the Server 0.10.0 release gate.
2. **Examples and documentation updated and validated (done; finalized
   2026-11-21).** Both
   [briosa-examples#16](https://github.com/spatialanalyzer/briosa-examples/pull/16)
   and [briosa-docs#134](https://github.com/spatialanalyzer/briosa-docs/pull/134)
   were updated and validated as drafts against the frozen checkpoint and
   candidates before Server 0.10.0 was promoted, then finalized and merged
   against the published release assets (below).
3. **Release workflow build and signed-draft acceptance pass (done, 2026-11-20
   and 2026-11-21).**
   - **Release workflow (2026-11-20):**
     [Release run 44744696173](https://github.com/spatialanalyzer/briosa/actions/runs/44744696173)
     (attempt 2; attempt 1 failed in the `Build SA 2024.1.0508.5 products` job)
     built both targets from `ee16784d9fdaf67ce7d7bb0b68609a98fe403e1c`,
     verified reproducibility by building each archive twice, signed all 14
     first-party binaries per product with timestamped Windows signatures, and
     created the draft `v0.10.0` release. It ran both targets' server test
     suites, the protocol comparison against `v0.9.2` (breaking only through
     the nine reviewed removals), packaged client scenarios with a fake SDK,
     and the retained-client gate (six published 0.5.0 packages passed 15
     scenarios each; six published 0.4.0 packages rejected the server before
     launch; 0.2.0 and 0.3.0 remain retired per
     [briosa#250](https://github.com/spatialanalyzer/briosa/issues/250)). The
     run executed against no licensed SpatialAnalyzer.
   - **Acceptance pass on the signed draft packages (2026-11-20 and
     2026-11-21):** Before publication, the signed draft 0.10.0 packages were
     checked with the signed
     [Installer 0.4.1](https://github.com/spatialanalyzer/briosa-installer/releases/tag/v0.4.1)
     (`d5c50d13`) and the published 0.5.0 and 0.4.0 clients from a signed local
     catalog on a private store. The pass launched no SpatialAnalyzer, worker,
     or SDK:
     - *Install, verify, repair, and remove:* With the CLI, both targets'
       0.10.0 packages were installed beside 0.9.2, verified, repaired after a
       single-file modification (`verify` exited 6 and `repair` restored
       payload digests equal to install time; `2026.1.0529.7` on 2026-11-20 and
       `2024.1.0508.5` in a single-package CLI run on 2026-11-21 at 02:22 UTC),
       and removed, leaving `HKCU`/`HKLM` `Software\Briosa` byte-identical to
       the baseline snapshot. With the Installer GUI app, `0.10.0` for
       `2026.1.0529.7` was installed, verified, repaired, verified, and
       removed; `2024.1.0508.5` was exercised with the CLI only, not the GUI
       app.
     - *Side-by-side discovery and client selection:* With 0.9.2 and 0.10.0
       installed side by side for both targets via the CLI, each 0.9.2 receipt
       and manifest reported major 2, each 0.10.0 receipt and manifest reported
       major 3, and the 0.9.2 payloads stayed byte-identical. In all three
       languages, the 0.5.0 clients selected 0.10.0 for their own target and
       the 0.4.0 clients selected 0.9.2 for their own target, each rejecting
       the other major and the other target (`server-installation-incompatible`)
       both by explicit installation ID and in a store-only scan. Client probes
       were not re-run against a GUI-created install.
     - *Control Center:* Control Center opened for 0.10.0 on both targets and
       for 0.9.2 on `2026.1.0529.7` without starting a server; Control Center
       was not opened for 0.9.2 on `2024.1.0508.5`.
     - *Side-by-side addition and removal (planned upgrade/rollback):* Because
       contract majors 2 and 3 install side by side rather than upgrading in
       place, no in-place upgrade or separate installer rollback operation was
       run. Adding 0.10.0 beside 0.9.2 left 0.9.2 unchanged, and removing
       0.10.0 left 0.9.2 byte-identical and still selected by the 0.4.0 clients
       while the 0.5.0 clients found no compatible server.
   - **Publication (2026-11-21 at 03:03 UTC):**
     [Server 0.10.0](https://github.com/spatialanalyzer/briosa/releases/tag/v0.10.0)
     was published for both targets, creating tag `v0.10.0` at
     `ee16784d9fdaf67ce7d7bb0b68609a98fe403e1c`.

Post-publication steps, all completed on 2026-11-21:

- **Shared catalog and R2 publication (done, 2026-11-21):**
  [briosa#390](https://github.com/spatialanalyzer/briosa/pull/390) (merged as
  `810f60d5`) added both signed 0.10.0 packages to
  [`eng/publishing/catalog.json`](../../eng/publishing/catalog.json), and
  [publish-r2 run 44919687133](https://github.com/spatialanalyzer/briosa/actions/runs/44919687133)
  published them to R2. An independent read-only public check against
  `https://briosa.dev/downloads` confirmed that the public catalog equals
  `main`, its signature is valid, and both 0.10.0 packages equal the GitHub
  release assets
  ([closing comment on briosa#389](https://github.com/spatialanalyzer/briosa/issues/389#issuecomment-7065335981)).
- **Examples (done, 2026-11-21):**
  [briosa-examples#16](https://github.com/spatialanalyzer/briosa-examples/pull/16)
  (merged as `f5d9397b`) pinned the published 0.10.0 protocol archive and
  passed 51 fake-server scenarios (no SpatialAnalyzer).
- **Documentation (done, 2026-11-21):**
  [briosa-docs#134](https://github.com/spatialanalyzer/briosa-docs/pull/134)
  (merged as `20714d2`) updated `briosa.dev` for Server 0.10.0 and the 0.5.0
  clients, and deployed via
  [run 44924192930](https://github.com/spatialanalyzer/briosa-docs/actions/runs/44924192930).
- **Compatibility matrix and README (done, 2026-11-21):**
  [briosa#392](https://github.com/spatialanalyzer/briosa/pull/392) (merged as
  `4d846d2`) recorded the 12 released-package pairs from
  [run 44744696173](https://github.com/spatialanalyzer/briosa/actions/runs/44744696173)
  attempt 2 in [`compatibility/matrix.json`](../../compatibility/matrix.json)
  (six 0.5.0 clients passed 15 fake-SDK scenarios each; six 0.4.0 clients
  rejected the server before launch) and updated [`README.md`](../../README.md).
- **Installer candidate check (done, 2026-11-21):** The acceptance pass used
  signed
  [Installer 0.4.1](https://github.com/spatialanalyzer/briosa-installer/releases/tag/v0.4.1).
  [briosa-installer#44](https://github.com/spatialanalyzer/briosa-installer/pull/44)
  (merged as `d4a8719c`) then added both 0.10.0 packages to the installer's own
  candidate check, beside the 0.8.0 and 0.9.2 packages, and moved its
  catalog-tool pin to `ee16784d9fdaf67ce7d7bb0b68609a98fe403e1c`. Its CI
  installed and verified the six packages side by side in one store, repaired
  one package of each major, and removed them; it launched no server or SDK.
- **Governance (done, 2026-11-21):**
  [governance#6](https://github.com/spatialanalyzer/governance/pull/6) (merged
  as `da642bbe`) recorded the decided retained-client window for the release
  gate ([briosa#250](https://github.com/spatialanalyzer/briosa/issues/250))
  and left release cadence, the product support window, and long-term support
  open.

### Licensed evidence and coverage limits

The release workflow ran against no licensed SpatialAnalyzer, and the
acceptance pass launched no SpatialAnalyzer, worker, or SDK. Three licensed
probe sessions on development builds across both targets
([briosa#306](https://github.com/spatialanalyzer/briosa/pull/306),
[briosa#349](https://github.com/spatialanalyzer/briosa/pull/349), and
[briosa#370](https://github.com/spatialanalyzer/briosa/pull/370)) provide the
licensed evidence for the nine operation removals, the inputs now left out when
absent, and the `Silent` interaction mode; those sessions also observed one
typed partial-success fit result on each target. The admission and lifecycle
changes are covered by portable tests only.

## Client requirements

The six first-party products are briosa-dotnet, briosa-js, and briosa-py, one
package per exact-SA target each. They adopt major 3 together as 0.5.0. The
shared requirements are in the
[client behavioral contract](../architecture/client-library-behavioral-contract.md)
and the migration pages above.

One operation-specific rule changes only the clients:
`set_robot_machine_parameter` takes `parameter_name` as a required argument
with no default, like `parameter_value`. The client sends an explicit value
unchanged and doesn't check it for emptiness. The server passes the name to
SpatialAnalyzer as given.

The behavioral contract also sets four rules for major 3. Each client checks
[every MP success](../architecture/client-library-behavioral-contract.md#partial-success),
requires [every input the server requires](../architecture/client-library-behavioral-contract.md#reviewed-fixed-defaults),
returns [one denied-operations listing](../architecture/client-library-behavioral-contract.md#compatibility-and-capabilities),
and uses [one transport failure code format](../architecture/client-library-behavioral-contract.md#typed-failures-and-transport-isolation).

Each client change also proves every changed facade default, omission, and
requiredness rule with focused tests, because the shared conformance scenarios
don't exercise those mappings.
