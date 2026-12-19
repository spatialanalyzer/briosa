# Compatibility evidence

The behavioral declaration is target-owned in `compatibility.json`. The
architecture contract defines admission; `matrix.json` records tested pairs and
does not turn untested future releases into tested releases.

`declaredCompatibility` records the exact client releases, contract-major/revision
range, exact targets, architecture, default server-version limits, prerelease
policy, exclusions, and legacy exceptions. Empty exclusions mean no additional
known build exclusions are declared; applications can still narrow selection.
For each release, use its own `clients[].requiredServerContract` entry.
The shared `requiredServerContract` of 4.0 is the lowest minimum across
the listed clients. The clients with typed item inputs require 4.1.
Only `testedPairs` entries carry execution evidence for exact package combinations.
Published pairs must match exactly one registry artifact in
`retained-clients.json`, either in `clients` or in `retiredClients`, by URL,
SHA-256, source, target, language, and version. Local package tests remain
explicitly unpublished.

`retained-clients.json` (schema 3) is the release gate's immutable package
inventory. Add each published contract-aware client version for both targets,
including the public registry URL, file name, SHA-256, and exact client source
revision that produced the package. Its required contract is recorded
separately. Never substitute a source project for a published package.

The fixture reports the tested client's major and minimum revision.
For instance, the first major 4 clients require 4.0. Clients that use
TCP fixture item fields require 4.1. For nonzero revisions the gate passes
`MinimumContractRevision` to the fixture. Keep earlier clients at their
own minimum. Their original fixture scripts accept only a major and record
zero for the revision.

The gate follows the support window decided in #250. It covers the clients of
the server's current contract major. A release that changes the major also
keeps the previous major's clients, as negative checks that must be rejected
before launch. The policy enforces the bound: each entry in `clients` must
require the current or the previous major. Clients of older majors move to
`retiredClients`, and the previous major's clients may follow once the new
major has shipped. The gate never runs a retired client, but its record stays
unchanged, so the matrix can still verify the evidence published for it. A
current-major client can't be retired, and a client release appears in only
one list.

Public-API fixtures have their own immutable revision pins, so a fixture can
test an installed package without mislabeling the package's source.
`fixtureSources` pins the current committed fixture for each language, and
source candidates always use it. A published client may pin its own
`fixtureSourceRevision` instead, which must be one of its language's current or
historical fixture revisions. A previous-major client keeps the fixture that
tested it, so a newer fixture never has to build against an older package.
`historicalFixtureSources` retains older committed fixture revisions, so
previously recorded evidence and these pins remain verifiable after a fixture
advances.

A fixture source may also list `optionalScenarios`: the optional conformance
scenarios its scripts request whenever the packaged runner and scenario contract
offer them. Each entry must be a distinct scenario ID that
`targets/<target>/conformance/client/v1/scenarios.json` offers for both targets.
Every accepted job that runs on that fixture must then show each listed scenario
passed exactly once, whichever client version it tests. A rejection job requests
no optional scenario, so it requires none. A fixture keeps its list when it moves to
`historicalFixtureSources`, so a client still pinned to it keeps the
requirement.

The data cannot lower one requirement. `eng/RetainedClientPolicy.psm1` sets a
floor: from client 0.5.0 on, every accepted job must pass `large-result`. The
policy rejects an inventory whose current fixture sources do not list it, or
that runs an accepted 0.5.0 or later client on a fixture that does not. The
workflow gate also checks each job's list against the floor before it counts
pass lines, so a list lost on the way to the job still fails.
`eng/Test-RetainedClientPolicy.ps1` also checks the jobs that the committed
inventory plans for a release and for a pull request. Update its expected
table with every change to `retained-clients.json`.

The initial 0.7.0 bootstrap remains historical evidence; the empty-inventory
exception is no longer active. All twelve published 0.2.0 and 0.3.0 products are recorded with their
actual registry artifacts. Each passed all 12 scenarios against released Server
0.6.1, 0.7.0, and 0.8.0 conformance bundles: 36 released-package pairs and 432
scenario runs. The 0.8.0 release gate supplied the six retained-client reports;
their server artifact hashes match the published conformance ZIPs. The matrix
also preserves 24 development-candidate pairs with their original identities.
No licensed-SA coverage is implied.

For the major-2 server, all twelve retained major-1 products must reject the
incompatible installation before launch. Six published 0.4.0 packages now cover
the three client languages and both exact targets. The release gate downloads
those registry artifacts by immutable URL and SHA-256 before exercising the
packaged server with a fake SDK. Earlier commit-pinned candidate results remain
historical development evidence, not evidence for the published package bytes.

The 2026-09-28 matrix entries use the frozen Server `0.9.0-dev.1` source
`89b59aa0ddd05ea868d94c4e4a4f89ee0fbcbccb` and its packaged conformance
artifacts. All twelve published `0.2.0`/`0.3.0` packages rejected that major-2
candidate before MP work, and all six then-unpublished `0.4.0` packages passed the
twelve fake-SDK scenarios per target. The earlier 2026-09-25 major-2 reports
remain byte-identical historical evidence for their own package hashes and
source checkpoint; the current matrix points to the new reports and hashes.

The released Server `0.9.0` (source `85ba108033fb5ddfcaf8a69434e037cea7deb57a`),
`0.9.1` (source `55d87626c96f4b8ff71990cf4b1229f33cfc41a6`), and `0.9.2`
(source `c72e02753fe7c6a0a9830282de9f9a5cff9e8c39`) release gates supplied the
2026-09-29, 2026-10-01, and 2026-10-04 reports: 54 released-package pairs, all
contract 2.0. All twelve published `0.2.0`/`0.3.0` packages rejected each
release before launch, and all six published `0.4.0` packages passed the twelve
fake-SDK scenarios per target against each release: 216 scenario runs. Every
report's server artifact hash matches the published conformance ZIP. The reports
are stored with the repository's LF line endings; their content is otherwise
unchanged from the CI artifacts. For major 2, the matrix declared contract 2.0
and the published `0.4.0` clients. The 0.6.1 legacy exception applies only to
contract requirement 1.0, so it is no longer declared; `legacyBaseline` still
verifies the historical pairs. No licensed-SA coverage is implied.

For the major-3 server, the twelve `0.2.0`/`0.3.0` products, which require
contract major 1, moved to `retiredClients`. The six published `0.4.0` packages
stay in `clients` as negative checks: each must be rejected before launch. Each
runs with the fixture that tested it in the `0.9.0`, `0.9.1`, and `0.9.2`
release gates (`e6df2cab`, `d67ba80f`, and `6ee825e4`). Those fixtures moved to
`historicalFixtureSources` when the major-3 fixtures replaced them in
`fixtureSources`. Six published `0.5.0` packages now cover the three client
languages and both exact targets. They require contract 3.0, were generated
from the `0.10.0-dev.1` protocol checkpoint, and were published from merged
source: briosa-dotnet `bc722444`, briosa-js `b94fce3f`, and briosa-py
`cae6e535`. The Server 0.10.0 gate used the fixtures from the major-3 client
pull requests (`38233690`, `feda30f3`, and `6a04ff93`), now kept as historical
fixture pins. The gate runs twelve jobs, six rejections and six published
accepts, and downloads every package by immutable URL and SHA-256. The earlier
source-candidate results remain development evidence, not evidence for the
published package bytes.

The released Server `0.10.0` (source `ee16784d9fdaf67ce7d7bb0b68609a98fe403e1c`)
release gate supplied the 2026-11-20 reports: 12 released-package pairs, all
contract 3.0. All six published `0.4.0` packages rejected the release before
launch, proving installation/startup rejection only, and all six published
`0.5.0` packages passed all fifteen fake-SDK scenarios per target: 90 scenario
runs. The twelve published `0.2.0`/`0.3.0` packages remain retired from the live
gate. Every report's server artifact hash matches the published conformance ZIP.
The reports are stored with the repository's LF line endings; their content is
otherwise unchanged from the CI artifacts. The matrix then declared contract 3.0
and the published `0.5.0` clients, bringing the recorded total to 144
evidence-backed pairs: 102 released-package pairs (36 major-1, 54 major-2, and
12 major-3; 738 accepted scenario runs) and 42 development-candidate pairs. No
licensed-SA coverage is implied.

For Server 0.10.1, each target's `compatibility.json` records `major` 3 and
`revision` 1 ([#397](https://github.com/spatialanalyzer/briosa/issues/397)),
and the published `0.5.0` and `0.5.1` clients, whose `requiredContract` is 3.0,
work with it. Its release gate tested the published packages with the fixtures
from the merged .NET, JavaScript, and Python 0.5.1 pull requests (`f03d2c8c`,
`4e5ab1ce`, and `f101fcdf`). Their scripts request `large-result` when the
packaged runner and scenario contract offer it, and the fixtures report the
exact UTF-8 byte length and SHA-256 of the value received. The six `0.5.1`
packages were published from those same commits, the `v0.5.1` tags of
briosa-dotnet, briosa-js, and briosa-py, so they ran on those fixtures without a
pin of their own. The six 0.4.0 packages kept their explicit fixture pins and
ran only to verify pre-launch rejection.

The released Server `0.10.1` (source `d947d95ca6e7ff1ecece94cdcb218724f151a807`)
release gate supplied the 2026-11-27 reports from
[run 46039672611](https://github.com/spatialanalyzer/briosa/actions/runs/46039672611),
in which no job was rerun: 18 released-package pairs. All six published `0.4.0`
packages rejected the release before launch, proving installation/startup
rejection only. On each target, the six published `0.5.0` and `0.5.1` packages
passed all 15 required fake-SDK scenarios and `large-result`, for 192 scenario
runs across both targets.
The twelve published `0.2.0`/`0.3.0` packages remain retired from the live gate.
Every report's server artifact hash matches the published conformance ZIP, and
the server manifest inside both ZIPs records compatibility 3.1. The reports are
stored with the repository's LF line endings; their content is otherwise
unchanged from the CI artifacts. The matrix then recorded 3.1 in `contract` and
declared the published `0.5.0` and `0.5.1` clients, bringing the recorded
total to 162 evidence-backed pairs: 120 released-package pairs (36 with Server
0.6.1 to 0.8.0, 54 with Server 0.9.x, and 30 with Server 0.10.x; 930 accepted
scenario runs) and 42 development-candidate pairs. No licensed-SA coverage is
implied.

The two published JavaScript `0.5.2` packages, one per exact target, then joined
the gate beside `0.5.1`. Client 0.5.2 has the same API as 0.5.1 and the same
`requiredContract`, and raises the HTTP/2 receive window for the known issue in
[#450](https://github.com/spatialanalyzer/briosa/issues/450). The packages were
published from the briosa-js `v0.5.2` tag `a4c3af89`, which became the current
JavaScript fixture source. Since `4e5ab1ce`, the fixture's `eng/`, `tools/`,
`conformance.lock.json` and `tests/fixtures/` files are unchanged and the
package manifests changed only their version. `4e5ab1ce` moved to
`historicalFixtureSources` with its `large-result` list, so the 2026-11-27
JavaScript reports stay verifiable. Like the `0.5.1` packages before them, the
`0.5.2` packages run on the current fixture without a pin of their own, and so
do the JavaScript `0.5.0` and `0.5.1` packages. The
`large-result` floor applies from client 0.5.0 on, so an accepted `0.5.2` job
fails unless the packaged runner reports `large-result` as passed exactly once.
The gate runs twenty jobs: six rejections and fourteen published accepts. The
Server 0.10.1 release gate did not run client 0.5.2, so the matrix records no
`0.5.2` pair for Server 0.10.1.

For Server 0.10.2, each target's `compatibility.json` records `major` 3 and
`revision` 2, for the request validation detail
([#442](https://github.com/spatialanalyzer/briosa/issues/442)), `mp_step` in
discovery and the bundled descriptor set
([#444](https://github.com/spatialanalyzer/briosa/issues/444)), and the caller
restriction header ([#443](https://github.com/spatialanalyzer/briosa/issues/443)).
The published `0.5.0` and `0.5.1` clients and the JavaScript `0.5.2` clients,
whose `requiredContract` is 3.0, work with it, and the `0.4.0` packages still
verify pre-launch rejection. Its release gate ran the twenty jobs described
above, unchanged: the accepted jobs used the fixtures `f03d2c8c`, `a4c3af89`,
and `f101fcdf`, and the `0.4.0` jobs kept their explicit pins (`e6df2cab`,
`d67ba80f`, and `6ee825e4`).

The released Server `0.10.2` (source `5ca27a84ed7f80e7dd12cc0e6c0238e71090421e`)
release gate supplied the 2026-11-28 reports from
[run 46093557613](https://github.com/spatialanalyzer/briosa/actions/runs/46093557613),
in which no job was rerun: 20 released-package pairs. It is the first release
gate that ran the JavaScript `0.5.2` packages. All six published `0.4.0`
packages rejected the release before launch, proving installation/startup
rejection only. On each target, the six published `0.5.0` and `0.5.1` packages
and the JavaScript `0.5.2` package passed all 15 required fake-SDK scenarios and
`large-result`, for 224 scenario runs across both targets.
The twelve published `0.2.0`/`0.3.0` packages remain retired from the live gate.
Every report's server artifact hash matches the published conformance ZIP, and
the server manifest inside both ZIPs records compatibility 3.2. The reports are
stored with the repository's LF line endings; their content is otherwise
unchanged from the CI artifacts. The matrix then recorded 3.2 in `contract` and
declared the published `0.5.0` and `0.5.1` clients and the JavaScript `0.5.2`
client. That brought the recorded total to 182 evidence-backed pairs: 140
released-package pairs (36 with Server 0.6.1 to 0.8.0, 54 with Server 0.9.x, and
50 with Server 0.10.x; 1,154 accepted scenario runs) and 42
development-candidate pairs. No licensed-SA coverage is implied.

Server `0.11.0` was published on 2026-11-30 from
`e0f64975ed676c9ed9bc5942fd04fc65103b8a73`. The retained-client gate in
[release run 46336324995](https://github.com/spatialanalyzer/briosa/actions/runs/46336324995)
passed all twenty jobs on the first attempt. On each target, the published
`0.5.0` and `0.5.1` packages for .NET, JavaScript/TypeScript, and Python and the
JavaScript/TypeScript `0.5.2` package passed all 15 required fake-SDK scenarios
and `large-result`, for 224 scenario runs across both targets. The six
published `0.4.0` packages rejected Server 0.11.0 before launch.

The [2026-11-30 reports](evidence/2026-11-30/) match the CI artifacts after
conversion to LF line endings. Their server hashes match the published
conformance ZIPs. After Server 0.11.0, the matrix contained 202
evidence-backed pairs, including 160 released-package pairs with 1,378
accepted scenario runs and 42 development-candidate pairs. The twenty new reports cover fake-SDK conformance
and pre-launch rejection.

The signed-draft installer acceptance also checked side-by-side selection
on both targets. All 20 probes passed with Server 0.11.0 installed, and all
20 passed after removing it. The compatible 0.5.x clients selected 0.11.0,
then fell back to 0.10.2 after removal. The 0.4.0 clients selected 0.9.2 at
both stages. [Signed-draft acceptance record](https://github.com/spatialanalyzer/briosa/issues/486#issuecomment-7267922409)

For Server 0.12.0, each target's `compatibility.json` records `major` 3 and
`revision` 3 for runtime identification of the connected SpatialAnalyzer
release during readiness. [Revision 3](../docs/development/contract-major-3.md#revision-3)

Server 0.12.0 works with the published 0.5.0 and 0.5.1 clients for .NET,
JavaScript/TypeScript and Python, and with JavaScript/TypeScript 0.5.2, for the
same SpatialAnalyzer target. Published 0.4.0 clients still use Server 0.9.x.

Server `0.12.0` was published on 2026-12-04 from
`4e443becb0a5db2d510d198d5b6a902e76a6699a`. The retained-client gate in
[release run 47269723151](https://github.com/spatialanalyzer/briosa/actions/runs/47269723151)
passed all twenty jobs on the first attempt, and no job was rerun. On each
target, the published `0.5.0` and `0.5.1` packages for .NET,
JavaScript/TypeScript, and Python and the JavaScript/TypeScript `0.5.2` package
passed all 15 required fake-SDK scenarios and `large-result`, for 224 scenario
runs across both targets. The six published `0.4.0` packages rejected Server
0.12.0 before launch. The accepted jobs used the same fixtures as Server 0.11.0
(`f03d2c8c`, `a4c3af89`, and `f101fcdf`), and the `0.4.0` jobs kept their
explicit pins (`e6df2cab`, `d67ba80f`, and `6ee825e4`).

The [2026-12-04 reports](evidence/2026-12-04/) match the CI artifacts after
conversion to LF line endings. Their server hashes match the published
conformance ZIPs. The provenance files published with both Windows server
ZIPs, which copy each package's server manifest, record compatibility 3.3. After
Server 0.12.0, the matrix recorded 3.3 in `contract` and contained 222
evidence-backed pairs, including 180 released-package pairs with 1,602 accepted
scenario runs and 42 development-candidate pairs. The twenty new reports cover
fake-SDK conformance and pre-launch rejection. No licensed-SA coverage is
implied.

The signed-draft installer acceptance also checked side-by-side selection on
both targets, with Server 0.9.2, 0.11.0, and 0.12.0 installed. All 20 probes
passed with all three installed, and all 20 passed after removing 0.12.0. The
compatible 0.5.x clients selected 0.12.0, then fell back to 0.11.0 after
removal. The 0.4.0 clients selected 0.9.2 at both stages. [Signed-draft acceptance record](https://github.com/spatialanalyzer/briosa/issues/513#issuecomment-7410868779)

Server `0.13.0` was published on 2026-12-08 from
`68c989637d67d1380ccfd9dfb9f2f20db96216d6`. Both exact targets keep `major` 3
and `revision` 3 in `compatibility.json`, with the public protocol and each
target's `descriptor/briosa.protoset` unchanged from Server 0.12.0. Server
0.13.0 works with the published 0.5.0 and 0.5.1 clients for .NET,
JavaScript/TypeScript and Python, and with JavaScript/TypeScript 0.5.2, for the
same SpatialAnalyzer target. Published 0.4.0 clients still use Server 0.9.x.
[Server 0.13.0 record](../docs/development/contract-major-3.md#server-0130)

The retained-client gate in
[release run 47940315253](https://github.com/spatialanalyzer/briosa/actions/runs/47940315253)
passed all twenty jobs on the first attempt, and no job was rerun. On each
target, the published `0.5.0` and `0.5.1` packages for .NET,
JavaScript/TypeScript, and Python and the JavaScript/TypeScript `0.5.2` package
passed all 15 required fake-SDK scenarios and `large-result`, for 224 scenario
runs across both targets. The six published `0.4.0` packages rejected Server
0.13.0 before launch. The accepted jobs used the same fixtures as Server 0.12.0
(`f03d2c8c`, `a4c3af89`, and `f101fcdf`), and the `0.4.0` jobs kept their
explicit pins (`e6df2cab`, `d67ba80f`, and `6ee825e4`).

The [2026-12-08 reports](evidence/2026-12-08/) match the CI artifacts after
conversion to LF line endings. Their server hashes match the published
conformance ZIPs. The provenance files published with both Windows server
ZIPs, which copy each package's server manifest, record compatibility 3.3. After
Server 0.13.0, the matrix continued to record 3.3 in `contract` and contained
242 evidence-backed pairs, including 200 released-package pairs with 1,826
accepted scenario runs and 42 development-candidate pairs. The twenty new
reports cover fake-SDK conformance and pre-launch rejection. No licensed-SA
coverage is implied.

The signed-draft installer acceptance also checked side-by-side selection on
both targets, with Server 0.9.2, 0.12.0, and 0.13.0 installed. All 20 probes
passed with all three installed, and all 20 passed after removing 0.13.0. The
compatible 0.5.x clients selected 0.13.0, then fell back to 0.12.0 after
removal. The 0.4.0 clients selected 0.9.2 at both stages. [Signed-draft acceptance record](https://github.com/spatialanalyzer/briosa/issues/539#issuecomment-7501123484)

The [JavaScript 0.5.3 packages](https://github.com/spatialanalyzer/briosa-js/actions/runs/49175781042)
from `092f7334` joined the server check on both targets after Server 0.13.0
was published. Each npm tarball
matches the corresponding release build byte for byte. The JavaScript
`0.5.x` jobs used the fixture at `092f7334` for Server 0.13.1. The conformance scripts and
scenarios are unchanged. The fixture install picks up the
[updated dependency lock](https://github.com/spatialanalyzer/briosa-js/issues/69).
Each job must pass `large-result` exactly once. The earlier fixture at
`a4c3af89` remains in `historicalFixtureSources` with its scenario list so
earlier reports stay verifiable.

The [.NET 0.5.2 packages](https://github.com/spatialanalyzer/briosa-dotnet/actions/runs/49136629850)
from `aa206056` and the
[Python 0.5.2 packages](https://github.com/spatialanalyzer/briosa-py/actions/runs/49128818882)
from `c6d4a7ee` joined the server check on both targets after Server 0.13.0
was published. Each PyPI wheel
matches the corresponding release build byte for byte. Each NuGet package
matches its release build in every archive entry and adds only the registry
signature. All four packages keep the 3.0 minimum in `requiredContract`. The
.NET and Python `0.5.x` jobs for Server 0.13.1 used the fixtures at `aa206056` and
`c6d4a7ee`. Their conformance scripts, tools and lock files are unchanged
from `f03d2c8c` and `f101fcdf`. Each job must pass `large-result` exactly
once. The earlier fixtures at `f03d2c8c` and `f101fcdf` remain in
`historicalFixtureSources` with their scenario lists so earlier reports stay
verifiable. The check then had 26 jobs, with 6 rejections and 20 accepted
published packages. No release gate before Server 0.13.1 ran these four
packages or the two JavaScript `0.5.3` packages, so the matrix records no
pair for them with an earlier server.

Server `0.13.1` was published on 2026-12-14 from
`26f80ca4dee0f377ad52ff68c27f2a089bf878c2`. Both exact targets keep `major` 3
and `revision` 3 in `compatibility.json`. The public RPCs, messages, fields
and enum values match Server 0.13.0. Each target's
`descriptor/briosa.protoset` has a new SHA-256 because comments changed in
three `.proto` files. Server 0.13.1 works with the published 0.5.0, 0.5.1 and
0.5.2 clients for .NET, JavaScript/TypeScript and Python, and with
JavaScript/TypeScript and Python 0.5.3 for the same SpatialAnalyzer target.
The same server also supports .NET and JavaScript/TypeScript 0.6.0.
Published 0.4.0 clients still use Server 0.9.x.
[Server 0.13.1 record](../docs/development/contract-major-3.md#server-0131)

In the [release gate](https://github.com/spatialanalyzer/briosa/actions/runs/49251458364),
all 33 checks that run before signing passed, including the 26 jobs of the
retained-client gate. It is the first release gate that ran the .NET and
Python `0.5.2` packages and the JavaScript/TypeScript `0.5.3` packages. On
each target, ten published packages passed all 15 required fake-SDK scenarios
and `large-result`, for 320 scenario runs across both targets. The ten are
the .NET and Python `0.5.0`, `0.5.1` and `0.5.2` packages and the
JavaScript/TypeScript `0.5.0`, `0.5.1`, `0.5.2` and `0.5.3` packages. The six
published `0.4.0` packages rejected Server 0.13.1 before launch, proving
installation/startup rejection only. The release workflow ran the
accepted jobs on the fixtures (`aa206056`, `092f7334`, and
`c6d4a7ee`) and kept the explicit pins of the `0.4.0` jobs (`e6df2cab`,
`d67ba80f`, and `6ee825e4`).

The [2026-12-14 reports](evidence/2026-12-14/) record those 26 results. After
Server 0.13.1, the matrix continued to record 3.3 in `contract` and contained 268
evidence-backed pairs, including 226 released-package pairs with 2,146
accepted scenario runs and 42 development-candidate pairs. The 26 new reports
cover fake-SDK conformance and pre-launch rejection. No licensed-SA coverage
is implied.

The [Python 0.5.3 wheels](https://github.com/spatialanalyzer/briosa-py/actions/runs/49303965745)
for [SA 2024.1.0508.5](https://pypi.org/project/briosa-2024-1-0508-5/0.5.3/) and
[SA 2026.1.0529.7](https://pypi.org/project/briosa-2026-1-0529-7/0.5.3/)
match the publishing artifacts byte for byte. The PyPI attestations identify
`0c7a1c29`. Both wheels require contract 3.0 or a later revision of major 3.
Each passed all 16 scenarios against the matching Server 0.13.0 and 0.13.1
simulators in [separate checks](https://github.com/spatialanalyzer/briosa/issues/609#issuecomment-7703932052).
Those 64 results are separate from the 26 jobs in the Server 0.13.1 workflow.
The [matrix](matrix.json) includes the 26 release reports. Its only
Python 0.5.3 pairs are the refusals of [Server 0.14.0](#server-0140-release-checks).

The Python 0.5.3 update brought the plan to 28 jobs. The Python `0.5.x`
jobs use the fixture at `0c7a1c29`. Its conformance scripts, tools and lock
files match `c6d4a7ee`, which remains in `historicalFixtureSources` for
earlier reports.

The [.NET 0.6.0 packages](https://github.com/spatialanalyzer/briosa-dotnet/actions/runs/49400339617)
from `c9235668` and the
[JavaScript/TypeScript 0.6.0 packages](https://github.com/spatialanalyzer/briosa-js/actions/runs/49405480644)
from `9a261b24` retain the 3.0 minimum. Both clients support Server 0.10.0
through 0.13.1 for the same SpatialAnalyzer release. See the
[upgrade guidance](../docs/versioning.md) before changing client versions.

The final major 3 inventory planned 32 jobs, 16 per target. Each of the
26 compatible packages had to pass `large-result` exactly once. The six
`0.4.0` packages had to reject that server before launch. The .NET and
JavaScript/TypeScript `0.5.x` and `0.6.0` jobs used the 0.6.0 fixtures.
Both earlier fixture revisions, `aa206056` and `092f7334`, remain in `historicalFixtureSources`
with their scenario lists.

In a [separate check of the new fixtures](https://github.com/spatialanalyzer/briosa/issues/612#issuecomment-7715432346),
the three .NET and four JavaScript/TypeScript `0.5.x` packages on each
target passed all 16 scenarios against the matching Server 0.13.1 simulator.
In [separate checks of the four published 0.6.0 packages](https://github.com/spatialanalyzer/briosa/issues/612#issuecomment-7720235501),
each package passed 16 scenarios against Server 0.13.0 and 16 against
Server 0.13.1 for its target, including one `large-result` pass per run.
Each rejected Server 0.9.2 before launch.

The 224 passes with earlier clients, 128 passes with the new clients and
four expected rejections add no tested pairs. The 26 release reports for
Server 0.13.1 remain unchanged. The matrix then listed the .NET and
JavaScript/TypeScript 0.6.0 clients in `declaredCompatibility` without a
`testedPairs` entry. Their only pairs are the refusals of
[Server 0.14.0](#server-0140-release-checks).

## Development checks for Server 0.14.0

The inventory for the Server 0.14.0 release used 32 registry packages
for both pull requests and releases, 16 per exact target. The
[current inventory](#current-inventory-after-server-0140) is larger. On each target,
[.NET 0.7.0](https://github.com/spatialanalyzer/briosa-dotnet/actions/runs/49605738794),
[JavaScript and TypeScript 0.7.0](https://github.com/spatialanalyzer/briosa-js/actions/runs/49605740972)
and [Python 0.6.0](https://github.com/spatialanalyzer/briosa-py/actions/runs/49605739884)
require contract 4.0. Each job installs the package by URL and SHA-256 and
uses the fixture from the commit that built it. It runs all 15 required
scenarios and `large-result` once each.

Each of the 26 published major 3 packages must reject the installation
before launch. Its fixture remains pinned to the last release of that
language on major 3, .NET and JavaScript 0.6.0 or Python 0.5.3. These
three fixture revisions keep their scenario lists in
`historicalFixtureSources`. The six 0.4.0 packages now belong to
`retiredClients` because they require major 2.

On each target, .NET and JavaScript/TypeScript `0.7.0` and Python `0.6.0`
passed a clean installation and all 16 scenarios with the matching Server
`0.14.0-dev.2` simulator. Each rejected Server 0.13.1 before launch.
These development checks used a simulated SDK. Only the
[release checks](#server-0140-release-checks) supplied the `testedPairs`
entries for Server 0.14.0.

The release gate requires a compatible published package for every
language on both targets. The policy test checks that the release stays
blocked when a source build is the only compatible client for one language
and target. See the [upgrade guide](../docs/development/contract-major-4.md)
for the changes in Server 0.14.0.

## Server 0.14.0 release checks

Server `0.14.0` was published on 2026-12-19 from
`b1b99a7835192b8275a18aebd2aacc720b54e45a`. Both exact targets record
`major` 4 and `revision` 1 in `compatibility.json`.

The [release run](https://github.com/spatialanalyzer/briosa/actions/runs/50468042107)
checked all 32 registry packages. On each target the published .NET and
JavaScript/TypeScript `0.7.0` and Python `0.6.0` packages passed all 15
required fake-SDK scenarios and `large-result`, for 96 scenario runs
across both targets. These jobs used the fixtures `f86d5e60`, `cddb2dbb`
and `82d3746d`.

The other 13 packages on each target refused Server 0.14.0 before launch.
They are .NET `0.5.0`, `0.5.1`, `0.5.2` and `0.6.0`, JavaScript/TypeScript
`0.5.0` through `0.5.3` and `0.6.0`, and Python `0.5.0` through `0.5.3`.
Each refusal verifies installation selection only. These jobs kept the
fixtures `c9235668`, `9a261b24` and `0c7a1c29`.

The [2026-12-19 reports](evidence/2026-12-19/) record those 32 results.
Their server hashes match the published conformance ZIPs. The repository
stores the reports with LF line endings. The matrix now records
compatibility 4.1 in `contract` and contains 300 evidence-backed pairs,
including 258 released-package pairs with 2,242 accepted scenario runs and
42 development-candidate pairs.

These reports do not cover the .NET and JavaScript/TypeScript `0.8.0` and
Python `0.7.0` clients. No licensed-SA coverage
is implied by these reports. [Issue 619](https://github.com/spatialanalyzer/briosa/issues/619)
records the separate licensed checks.

## Current inventory after Server 0.14.0

The [current inventory](retained-clients.json) has 38 registry packages,
19 per exact target. Pull requests and releases use the same packages. The
table shows the jobs for each target.

| Jobs | Clients | Compatibility required | Expected result |
| --- | --- | --- | --- |
| 13 | .NET `0.5.0` through `0.5.2` and `0.6.0`. JavaScript/TypeScript `0.5.0` through `0.5.3` and `0.6.0`. Python `0.5.0` through `0.5.3` | 3.0 or a later 3.x revision | Refuse the server before launch |
| 3 | .NET and JavaScript/TypeScript `0.7.0`. Python `0.6.0` | 4.0 or a later 4.x revision | Pass every required scenario |
| 3 | .NET and JavaScript/TypeScript `0.8.0`. Python `0.7.0` | 4.1 or a later 4.x revision | Pass every required scenario |

Each accepted job must pass the 15 required fake-SDK scenarios and
`large-result` once each. This applies to 12 jobs across both targets.

The newest packages come from three client builds.

| Client | Source and fixture |
| --- | --- |
| [.NET 0.8.0](https://github.com/spatialanalyzer/briosa-dotnet/actions/runs/50540403398) | `3426e6da` |
| [JavaScript/TypeScript 0.8.0](https://github.com/spatialanalyzer/briosa-js/actions/runs/50540407424) | `c4817784` |
| [Python 0.7.0](https://github.com/spatialanalyzer/briosa-py/actions/runs/50540411730) | `e3ea43f4` |

`fixtureSources` names these three revisions. The .NET and
JavaScript/TypeScript `0.7.0` and Python `0.6.0` entries pin their earlier
fixtures `f86d5e60`, `cddb2dbb` and `82d3746d` in `fixtureSourceRevision`.
Those revisions are in `historicalFixtureSources` and still list
`large-result`.

In the [matrix](matrix.json), `declaredCompatibility` records a minimum of
4.0 for .NET and JavaScript/TypeScript `0.7.0` and Python `0.6.0`. It
records 4.1 for .NET and JavaScript/TypeScript `0.8.0` and Python `0.7.0`.
These entries add no tested pairs. The matrix still contains the 300 pairs
recorded across server releases, including the 32 from the
[Server 0.14.0 release run](https://github.com/spatialanalyzer/briosa/actions/runs/50468042107).

## Reading the evidence

Each new tested pair records `expectedCompatibility`. An accepted pair passed
the fake-SDK scenarios listed in its report; a rejected pair proves
installation/startup rejection only. Its success flag must never be described as operation compatibility.

The earlier 0.2.0 NuGet payloads were compared with their successful release
builds while allowing the registry signature; npm and PyPI artifacts matched
those release builds byte for byte. The 0.3.0 downloads likewise match their successful publishing artifacts
(byte-identical npm/wheels; NuGet archive payloads identical except for the
registry signature). The checks install these actual registry downloads into
isolated consumers. See the [package comparison](evidence/2026-09-24/client-0.3.0-registry-comparison.json).

The reusable release gate installs the verified NuGet, npm, or wheel artifact in
an isolated consumer and exercises the packaged server with a fake SDK. The
client-owned fixture reports identities, artifact hashes, exact source
revisions, scenario IDs, and whether its source was clean. Evidence is retained
as a CI artifact. These checks never activate SpatialAnalyzer or its real SDK;
licensed coverage is recorded separately.

The installed artifact's identity is `client.package`, including its version.
The enclosing `client.version` in existing reports identifies the fixture's
checkout version and can differ when that fixture tests a retained package.
Single-scenario reports may encode `scenarios` as a scalar; readers normalize it
to an array before checking the scenario identity and count.

Record example data (replace every placeholder with release evidence):

```json
{
  "language": "dotnet",
  "repository": "spatialanalyzer/briosa-dotnet",
  "target": "2026.1.0529.7",
  "version": "0.2.0",
  "sourceRevision": "<40 lowercase hex characters>",
  "url": "https://api.nuget.org/v3-flatcontainer/<package>/<version>/<package>.<version>.nupkg",
  "fileName": "<package>.<version>.nupkg",
  "sha256": "<64 lowercase hex characters>",
  "requiredContract": { "major": 1, "minimumRevision": 0 }
}
```

## Soak runs

The `Client conformance soak` workflow (`.github/workflows/conformance-soak.yml`)
repeats one retained-client job on hosted runners until an intermittent failure
shows itself, with every diagnostic on (#450). It is dispatched by hand and runs
nothing else. It builds the client conformance package for one target from the
dispatched commit and uploads it as the workflow's input package,
`compatibility-server-<target>`, for the iterations to download. It then calls
this directory's retained-client workflow in soak mode. That takes the job from
the same plan as the gate (the same pinned package, fixture revision and checks)
and runs it once per iteration, each iteration on its own runner. Each run also
takes heap dumps of the .NET processes at a fixture timeout
(`BRIOSA_CONFORMANCE_DUMP_ON_TIMEOUT=1`). The conformance runner always records
the fixture's process tree at a timeout and turns on the server's Debug unary
call records. It traces no client, for any language: a gRPC library's trace and a
fixture's own output share one stream and cannot be separated reliably. The
server records show which calls arrived and were answered, and the process tree
shows which process was idle or busy.

A soak run is not compatibility evidence. It uploads none of the per-client
`compatibility-<language>-<target>-<version>` evidence the gate uploads. When it
repeats one scenario it builds a soak package, whose runner runs only that
scenario and ends every run with an error naming it, so the client's own test
script never writes a compatibility report for a run that skipped the other
scenarios; the iteration passes only with exactly one validated pass of that
scenario and that error. It publishes, signs and releases nothing, and it uses
no secrets and no environment. The release workflow policy check
(`eng/Verify-ReleaseWorkflowPolicy.ps1`) reads both workflows as parsed YAML. It
fails, with the file and line, on any construct outside the plain block style
they are written in, such as a quoted key, a flow collection or an anchor. It
also fails if the soak could run from anything but a dispatch or call anything
but the retained-client workflow, or if either could reach secrets, an
environment, a write permission or an OIDC token.

Inputs:

| Input | Default | Meaning |
| --- | --- | --- |
| `language` | `js` | `js`, `dotnet` or `py` |
| `target` | `2024.1.0508.5` | the exact SpatialAnalyzer target |
| `client-version` | `0.7.0` | The default selects an accepted client for every language on both targets. Use `0.8.0` for the item reference clients in JavaScript and .NET. Use `0.6.0` for the object reference client in Python. |
| `iterations` | `20` | a whole number from 1 to 50 |
| `scenario` | empty | one scenario the job runs, such as `capability-denied`; empty runs every scenario of the job |

The selected version must have an accepted job in `retained-clients.json`
for that language and target. The workflow checks these inputs before it
builds the package and plans the job exactly as the gate will.

To dispatch it from the command line:

```powershell
gh workflow run conformance-soak.yml --repo spatialanalyzer/briosa --ref main `
  -f language=js -f target=2024.1.0508.5 -f client-version=0.7.0 `
  -f iterations=20 -f scenario=capability-denied
```

Each iteration records the job's status after every check, the digest
vocabulary check included, and the scenarios that failed in it. The
`Summarise the soak` job lists each iteration's status and failed scenarios,
marking those that timed out. The run fails unless there is one successful
result for every requested iteration: a missing, unreadable or unsuccessful
result fails it, and results that could not be downloaded are reported as such.
A failing iteration keeps its diagnostics as the artifact
`conformance-diagnostics-<language>-<target>-<version>-iteration-<n>`: for each
failed scenario, the failure, the fixture's stderr and stdout, the server log
digest and log files, the process tree at a timeout (`timeout-processes.txt`)
and any heap dumps.
