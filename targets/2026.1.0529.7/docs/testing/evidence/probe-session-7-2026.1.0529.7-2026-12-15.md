# SA 2026.1.0529.7 licensed probe session 7, 2026-12-15

[Frame and radial procedure](../licensed-probe-session.md#frame-and-radial-checks) · [Tracking issue](https://github.com/spatialanalyzer/briosa/issues/607) · [Axis mapping](https://github.com/spatialanalyzer/briosa/issues/551)

The frame check completed all 47 calls. In the point readings each
shipped unsigned copy reversed the requested coordinate and left the
origin unchanged. The radial check stopped at its first trial with
completion unknown. Nothing was sent after that call. Both projection
bindings stay as shipped.

## Session

Both checks ran on 15 December 2026 UTC. These observations apply only
to SpatialAnalyzer 2026.1.0529.7 on this machine. They come from this
target's own run records, a read-only verification of those records and
the [condensed results](https://github.com/spatialanalyzer/briosa/issues/607#issuecomment-7720144313)
posted on the tracking issue. This summary holds counts, categories and
flags only.

| Field | Record |
| --- | --- |
| Checks | Probe 58 through the public API and probe 59 through the worker path. Each ran alone on its own fresh disposable job. The two jobs were independent and neither was saved. |
| Harness | [`fcaedec3027f722620ea63cde82e4ef0e6f472e7`](https://github.com/spatialanalyzer/briosa/commit/fcaedec3027f722620ea63cde82e4ef0e6f472e7), committed 14 December 2026 UTC. Its tree is identical to [`dab842d694096c09c2e04cc0e959a6334558b146`](https://github.com/spatialanalyzer/briosa/commit/dab842d694096c09c2e04cc0e959a6334558b146) on `main`, also committed 14 December 2026 UTC. |
| Package | The frame check used the published [Server 0.13.1](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.1) package for this target. Tag `v0.13.1` is commit [`26f80ca4dee0f377ad52ff68c27f2a089bf878c2`](https://github.com/spatialanalyzer/briosa/commit/26f80ca4dee0f377ad52ff68c27f2a089bf878c2), committed 14 December 2026 UTC. |
| Package SHA-256 | `5d232a3b9ca1145e0f96e93a96d20d85c6ab5efef959e799dedca2d51cb1c8ff`. The verification records this one value for the session. It equals the Windows server value for this target in the [Server 0.13.1 record](../../../../../docs/development/contract-major-3.md#server-0131). |
| Harness and package revisions | The harness commit follows the release commit. Every file that differs between them belongs to the probe harness, its portable tests or the probe runbook. No server, worker or protocol source differs. |
| Plans | 47 steps for probe 58 and 21 steps for probe 59, the sizes the procedure lists. |
| SDK registration | Unchanged at the end of the session. |

## Identity

The two runs established identity in different ways. The frame run
reached readiness with an activated SDK attestation configured from the
SDK file version (`sdk-file-version`) and a connected application
verified at runtime. Its record holds no runtime reading of the
activated SDK version. The worker record verifies the activated SDK and
the connected application separately at runtime. It is the only record
in this session with a runtime reading of the activated SDK.

## Startup

In each run the startup monitor stopped the launch before preflight.
The job had not been touched. Once it was ready and verified, the first
preflight went ahead under a separate approval. No operation was
repeated in either run.

## Counts

Execution, result retrieval, MP code and output reads are counted
separately. The execution row counts calls where `ExecuteStep` returned
true. The retrieval row counts calls where `GetMPStepResult` returned
true. Output reads are getter calls made after MP code 2.

| Measure | Frame check, probe 58 | Radial check, probe 59 |
| --- | --- | --- |
| Planned calls | 47 | 21 |
| Calls with successful execution | 47 | 9 |
| Calls with successful result retrieval | 47 | 9 |
| Calls with MP code 2 | 47 | 9 |
| Calls with execution, retrieval and code all unknown | 0 | 1 |
| Calls never sent | 0 | 11 |
| Output reads that succeeded | 106 | 10 |
| Output reads that failed | 0 | 0 |

The read-only verification rejected all 176 frame negative controls and
all 34 radial negative controls.

## Frame check (probe 58)

The plan reads four points under identity and under a half turn about
Z before any copy. The verification counts 8 controls. The four points
distinguished the two control frames.

| Reading | Expected `frame_effect` | Verified `frame_effect` |
| --- | --- | --- |
| Identity control | `identity` | `identity` |
| Half turn about Z control | `turned` | `turned` |
| Shipped unsigned X copy | `x` | `x` |
| Shipped unsigned Y copy | `y` | `y` |
| Shipped unsigned Z copy | `z` | `z` |

For each unsigned choice the readings in the copied frame reversed just
the requested coordinate, with the origin unchanged.

These readings are coordinates of four fixture points seen from each
copied frame. No step read handedness from SpatialAnalyzer. The
readings describe this fixture and leave SA's internal representation
of handedness unestablished. Both controls preserve Z, so the session
has no independent test of a negative Z reading. The
[procedure](../licensed-probe-session.md#frame-and-radial-checks)
explains that limit.

The last two planned steps switched back to the starting working frame
and read it again. Both succeeded, and the verification marks the frame
as restored. All 47 results were recorded at that point.

The stop in this run belongs to server shutdown. After the results were
recorded, the monitor could not confirm a normal shutdown and reported
`unable-to-observe`. It came after restoration and after the complete
record, and it changes none of the 47 results. No MP request followed.

Recovery took place under its own approval and has its own records. A
fresh count found only the scratch application. Postflight then passed
and the job was discarded without saving. The original run record with
its stop signal and the recovery records are kept apart.

## Radial check (probe 59)

This check used the worker path alone. It gives no public API result.

Nine setup and control calls completed with successful execution,
successful result retrieval and MP code 2. Ten output reads succeeded,
among them the source and surface checks.

The first trial sent the shipped signed positive X name. A dialog
reporting an axis error interrupted that call, and the monitor reported
`attention-required`. No execution result, no result retrieval and no
MP code were observed for it. Its completion is unknown.

The destination read for that trial was never sent. The other five
trials and their reads were never sent. That makes 11 unsent steps.
Nothing was retried. No MP cleanup or restoration request followed the
stop.

The SDK process was still present at the first count after the stop and
again at postflight, and the verification records no passing postflight
for this run. The SDK process exited on its own. The job was then
discarded without saving.

This run gives no basis for changing either projection binding. The
shipped signed radial name has no result on this target. The unsigned
variation was never sent on any axis.

## Final state

| Item | Frame check, probe 58 | Radial check, probe 59 |
| --- | --- | --- |
| Monitor status at the stop | `unable-to-observe` | `attention-required` |
| Point of the stop | Server shutdown, after restoration and the complete record | During the first trial |
| MP requests after the stop | None | None |
| Postflight | Passed | No pass recorded, SDK process still present |
| Final observation | `settled` | `settled` |

Both final observations found no remaining SpatialAnalyzer, SDK or
Briosa process. SDK registration was unchanged.

## Limitations

- Each check ran once, on one fixture, on this target and this machine.
- The frame readings cover the three shipped unsigned names. Neither
  plan includes a signed frame copy or a parallel projection.
- The frame run's activated SDK identity rests on the configured file
  version attestation.
- The monitor could not confirm how the frame run's server shut down.
- The radial check has no trial result. No signed and unsigned pair was
  compared on X, Y or Z.
- What the interrupted call left in its job is unknown. The job was
  discarded.
- The public summary gives the date. This record holds no start or end
  times.
- The run records are retained outside this repository.

## Decisions and remaining gaps

- [Axis mapping](https://github.com/spatialanalyzer/briosa/issues/551) has point readings for the shipped unsigned X, Y and Z frame copies on this fixture. Keep the parallel and radial bindings unchanged. The radial comparison remains open.
- The [tracking issue](https://github.com/spatialanalyzer/briosa/issues/607) has a complete frame record and an interrupted radial record for this target. The records confer no authority to repeat the interrupted call. A further radial run needs separate approval and a fresh disposable job.
