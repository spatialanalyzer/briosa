# Connected SA version licensed session — TEMPLATE

**This is a template, not evidence.** Copy it to
`connected-sa-version-<kind>-<yyyy-mm-dd>.md`, where `<kind>` is
`packaged-match` or `mixed-release`, fill in every field from the saved
replies, the server logs and the session notes, and delete this paragraph. The
two filled records are
[the 2026-11-30 mixed-release record](connected-sa-version-mixed-release-2026-11-30.md)
and
[the 2026-12-01 packaged matching-station record](connected-sa-version-packaged-match-2026-12-01.md).

Write release numbers, enum names, diagnostic codes, MP codes, operation ids,
counts and times. Never write a returned value, the raw probe text, a file
path, a process id, a user or machine name, license data, an identity
reference other than a listed alias (`sa-title-bar`, `sa-about-dialog`,
`sa-installed-programs`, `sdk-file-version`, `installer-record`), or any text
copied from a dialog. Write "not run" with its reason for anything that did
not run, and "not observed" for anything nobody looked at. Say who observed
each item: a saved reply, a server log line, the operator, or the maintainer.
Nothing here is transferred from the SA 2024.1.0508.5 record.

Each session needs the maintainer's authorization for the current task. Do not
start, stop, or control SpatialAnalyzer, do not change any COM registration,
and run one server, one worker, and one SDK client at a time.

## Authorization and session

| Item | Value |
| --- | --- |
| Authorization | the date, the issue, and the station state the maintainer confirmed |
| Build | package name and SHA-256, or "development build"; the source revision; signed or unsigned; how it was built |
| Build identity at runtime | `briosaVersion` and `sourceRevision` from a saved `GetServerInfo` reply |
| Station | which SpatialAnalyzer releases were running, in the order they were started, and who started them |
| Registered SDK | the release the SDK application class pointed at, and when it was read |
| Inherited settings | Briosa and ASP.NET Core settings at user and machine scope, and any removed from the launching shell |
| Server settings | environment, endpoint, desktop mode, admission profile |
| Identity attestation | the claims attested, or "none"; for each attested claim, its listed alias or "reference withheld" |
| Server logs | which logs were kept (console output, the server's own structured log), and where |
| Process observations | when listings were taken, and where they are kept |

State the time zone of every time in the record.

## Runs

One table per run. Give each run its attestation state in the heading.

| Step | Observation |
| --- | --- |
| `GetServerInfo` before the SDK started | worker state; source and match state of both identity claims |
| `StartSpatialAnalyzerSdk` | gRPC status, duration, SDK generation |
| Activated SDK identity | version, source, match state; which installation the SDK process ran from |
| Application check before attachment | passed (diagnostic), or the rejection |
| `ConnectToSpatialAnalyzer` | gRPC status, duration, `ConnectEx` status code, diagnostic |
| Readiness probe | the interval between the bracketing log transitions, stated as an upper bound |
| Connected SA version | version and version state |
| Connected SA identity | version, source, match state |
| Execution readiness | state and `readyForMp` |
| Event `1204` (`ConnectedSaVersionUnrecognized`) | logged or not logged |
| MP operations requested | requested operation ids with MP codes, or "none" |
| MP steps sent | whether the readiness probe ran, and whether any later MP step was sent |
| `StopSpatialAnalyzerSdk` | gRPC status, duration, termination kind |
| `GetServerInfo` after Stop | worker state; source and match state of both identity claims |
| Server standard error | empty, or a count of lines |
| Afterwards | which processes the listings showed after Stop and after the server stopped |
| Dialog visibility | none seen (by whom), seen (step only), or not observed |

For a scripted run of `eng/Test-LicensedSpatialAnalyzer.ps1`, give the
attestation passed, the start and end times, and the pass or failure line. Say
what a pass asserts for that attestation state. The script reads client
reports in memory and removes its temporary server console logs. If a
structured server log is available, use it to record claim sources and
operation outcomes. Identify any observations the available evidence cannot
establish.

## Control Center flow

Only for a packaged build.

| Item | Observation |
| --- | --- |
| Headline | the exact **Overview** headline, and who read it |
| `GetServerInfo` while connected | build identity, readiness, both identity claims |
| Saved Connection setup | whether a saved evidence file existed for the package directory before, during and after |
| Dialog | none seen (by whom), seen (step only), or not observed |
| Stop | how the server was stopped, and what the listing showed afterwards |

## Determination

One bullet per question the session set out to answer, each with **pass**,
**fail**, **go**, **no-go**, or **not determined**, and the observation it
rests on. Separate what was observed from what is inferred.

## Limits

- The number of stations, installations and release pairs; whether the license
  edition and locale were recorded.
- Whether the build was a development build, a local package, or a published
  package, and whether this was protected licensed validation.
- Anything inferred instead of observed, with the alternative that was not
  ruled out.
- Every planned item that did not run or was not captured, with its reason.
- That these are observations, not a vendor guarantee, and that the readiness
  probe stays **Provisional** until the vendor confirms the format and its
  meaning.
