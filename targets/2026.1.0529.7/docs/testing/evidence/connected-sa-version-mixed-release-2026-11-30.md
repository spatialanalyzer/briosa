# Connected SA version on a mixed-release station — 2026-11-30

This record answers licensed Gate G2 of
[#476](https://github.com/spatialanalyzer/briosa/issues/476), tracked in
[#482](https://github.com/spatialanalyzer/briosa/issues/482): when the activated
SDK and the connected SpatialAnalyzer application are different releases, does
`Make a System String` with `String Content` = `SA Version` report the
application's release or the SDK's?

**Result: the string did not report the SDK's release.** With the
`2026.1.0529.7` SDK activated and applications of both releases running
(SpatialAnalyzer `2024.1.0508.5` opened first), the readiness probe of
[#479](https://github.com/spatialanalyzer/briosa/issues/479) recognized
`2024.1.0508.5`, reported a runtime-verified mismatch, and admitted no MP work.
The recognized release matched the application that started first. That the
SDK was attached to that application, and that the string therefore reported
the connected application's release, is an inference from the start order and
the returned release. The attachment was not observed independently; see
[Limits](#limits).

The record is value-free except for the two release numbers. No job data, path,
host name, process id, license detail, or identity reference is retained.

## Authorization and session

The maintainer authorized this check for #482 on 2026-11-30 and prepared the
workstation for each run. The check built the SA `2026.1.0529.7` server from
source revision `53e3ed2b50f89d0c4fd0dcff6a044a99c385eb6d` (the head of
[PR #492](https://github.com/spatialanalyzer/briosa/pull/492) at the time) and
drove it through the public gRPC API with a generic client. The operator
reports using the protobuf files of that revision; the client invocations were
not captured. It did not start, stop, or otherwise control
SpatialAnalyzer, did not change any COM registration, and ran one server, one
worker, and one SDK client at a time.

| Item | Value |
| --- | --- |
| Server build | Debug build of the source revision above. The operator reports starting it directly in the `Production` environment on the default loopback endpoint |
| Identity attestation | None. `Production` does not load developer user-secrets, and no identity setting was passed. Before the SDK started, `GetServerInfo` reported both identity claims with source `UNAVAILABLE`, match state `UNAVAILABLE`, and no version (the run 2 reply was saved; the run 1 reply was read and not saved) |
| Other settings | The operator reports setting `Briosa__Desktop__Mode=Disabled` and nothing else. Both server logs show the `standard` admission profile. The complete effective configuration was not captured |
| Registered SDK | The operator read the Windows registration before both runs: the SDK application class pointed at the `2026.1.0529.7` installation |
| Calls per run | `GetServerInfo`, `StartSpatialAnalyzerSdk`, `ConnectToSpatialAnalyzer` once, `GetServerInfo`, `StopSpatialAnalyzerSdk` |
| MP operations requested | None. The readiness probe in run 2 was the only MP step sent to SpatialAnalyzer |
| Process observations | Process listings taken by the operator before each run, after each Connect, and about two seconds after each Stop. They were not saved with the logs |

Times below are UTC on 2026-12-01 (2026-11-30 local time).

## Run 1: SA 2024 as the only application

SpatialAnalyzer `2024.1.0508.5` was the only SpatialAnalyzer instance.

| Step | Observation |
| --- | --- |
| `StartSpatialAnalyzerSdk` (03:03:50) | OK in 1,678 ms; SDK generation `1`, `DISCONNECTED`, diagnostic `worker-ready-without-sdk` |
| Activated SDK identity | `2026.1.0529.7`, `RUNTIME_VERIFICATION`, `EXACT_MATCH`. The SDK process ran from the `2026.1.0529.7` installation |
| `ConnectToSpatialAnalyzer` (03:03:58) | Rejected in 14 ms with gRPC `NOT_FOUND`, diagnostic `spatial-analyzer-application-not-found` |
| State after Connect | `DISCONNECTED`, execution readiness `UNVERIFIED`, connected-SA identity `UNAVAILABLE` |
| `StopSpatialAnalyzerSdk` (03:04:41) | OK; the process listing after it showed no worker or SDK process |

The server looks for a running application at the configured exact-target
installation before it attaches. A lone SA `2024.1.0508.5` is not such an
application, so the server made no `ConnectEx` call and sent no MP step. This
run therefore says nothing about the version string. It does show that a lone
application of another release is refused before attachment.

## Run 2: SA 2024 opened first, SA 2026 opened second

The same SpatialAnalyzer `2024.1.0508.5` instance stayed open. The maintainer
opened SpatialAnalyzer `2026.1.0529.7` as a second instance about five minutes
after the first, after run 1's Stop. The process listing before run 2 showed
those two applications and no Briosa server, worker, or SDK process.

| Step | Observation |
| --- | --- |
| `StartSpatialAnalyzerSdk` (03:49:43) | OK in 1,163 ms; SDK generation `1`, `DISCONNECTED` |
| Activated SDK identity | `2026.1.0529.7`, `RUNTIME_VERIFICATION`, `EXACT_MATCH` |
| Application check before attachment | Passed: one running application at the `2026.1.0529.7` installation (`external-spatial-analyzer-running`) |
| `ConnectEx` | Succeeded with status code `0`; connection state `CONNECTED` |
| Readiness probe | 35 ms between the two server log transitions that bracket it (probe started at 03:49:50.657, then the identity result). The interval includes the worker exchange and the server's identity checks, so it is an upper bound on the MP step |
| `ConnectToSpatialAnalyzer` (03:49:50) | Rejected in 87 ms with gRPC `FAILED_PRECONDITION`, diagnostic `runtime-identity-not-ready` |
| Connected SA version | `2024.1.0508.5`, state `VERIFIED_MISMATCH` |
| Connected SA identity | `2024.1.0508.5`, `RUNTIME_VERIFICATION`, `MISMATCH` |
| Activated SDK identity after Connect | Unchanged: `2026.1.0529.7`, `RUNTIME_VERIFICATION`, `EXACT_MATCH` |
| Execution readiness | `UNVERIFIED`; `readyForMp` was `false` (the reply omitted the field, which is its `false` default) |
| Worker | `READY` and still attached, holding the generation back from MP work |
| Event `1204` (`ConnectedSaVersionUnrecognized`) | Not logged: the text was recognized |
| `StopSpatialAnalyzerSdk` (03:50:03) | OK in 27 ms, graceful worker exit; the process listing after it showed no worker or SDK process |
| SpatialAnalyzer afterwards | Both instances still running in the process listing after Stop |
| Dialog visibility | Unknown: the SpatialAnalyzer windows were not inspected |

## Determination

- The activated SDK was `2026.1.0529.7` in both runs, verified from the SDK
  process. The probe in run 2 returned text that the strict parser recognized
  as `2024.1.0508.5`. The string therefore did not report the SDK's release.
  The recognized release matched the application that started first, and the
  SDK is inferred to have been attached to it. **Go** for #479 on the
  attribution question, on the basis of that inference.
- The mismatch was detected at runtime with no attestation configured, the
  Connect call failed with the existing `runtime-identity-not-ready`
  diagnostic, and the generation was not admitted for MP work. This is the
  "deliberately detectable mismatch" asked for in
  [#70](https://github.com/spatialanalyzer/briosa/issues/70).
- The station layout that reached the probe here was two applications: another
  release that started first, and the exact-target release that started
  second. The application check passed on the second one. The returned release
  indicates that the SDK was attached to the first, which agrees with the
  earlier observation that only the first eligible SpatialAnalyzer instance
  owns the SDK communication ports. The attachment itself was not observed.

## Limits

- One station, one mixed pair (`2026.1.0529.7` SDK with a `2024.1.0508.5`
  application), and one Connect that reached `ConnectEx` and the probe. The
  license edition and locale were not recorded. The reverse pair was not
  tried.
- Which application the SDK attached to was not observed independently. It is
  inferred from the start order and from the returned release. The
  alternative, that the SDK attached to the `2026.1.0529.7` application and
  that application returned `2024.1.0508.5`, was not ruled out by a separate
  observation.
- The raw probe text is discarded inside the worker by design, so only the
  recognized release is recorded here. The raw SA `2024.1.0508.5` text is in
  [its own observation record](../../../../2024.1.0508.5/docs/testing/evidence/sa-version-system-string-2026-11-29.md).
- No MP operation was requested after the mismatch, so this run does not
  exercise the refusal of an operation RPC against a live mismatched
  attachment. Portable tests cover that path.
- This was a development build on the maintainer's workstation. It is not
  protected licensed validation and not a packaged-build check; the packaged
  matching-station check is Gate G3 in #482.
- These are observations of two SpatialAnalyzer releases, not a vendor
  guarantee. The readiness probe stays **Provisional** until the vendor
  confirms the format and its meaning.
