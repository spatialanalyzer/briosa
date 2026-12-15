# SA 2026.1.0529.7 licensed probe session 7, 2026-12-15

[Frame and radial procedure](../licensed-probe-session.md#frame-and-radial-checks) · [Session results](https://github.com/spatialanalyzer/briosa/issues/607#issuecomment-7720144313) · [Axis mapping](https://github.com/spatialanalyzer/briosa/issues/551)

On this fixture, each unsigned frame copy reversed just the requested
coordinate and left the origin unchanged. The radial check stopped during
the first shipped positive X trial. Its outcome is unknown. Keep the
parallel and radial projection bindings unchanged.

## Scope and identity

The maintainer separately approved each check and reserved the machine.
Each ran on SpatialAnalyzer `2026.1.0529.7` with a fresh disposable job.
The run limit was ten minutes. The separate process observation after
exit allowed up to five minutes. Recovery time is reported separately.
The observations below apply only to this installation. All times are UTC
on December 15, 2026.

- The [harness](https://github.com/spatialanalyzer/briosa/commit/fcaedec3027f722620ea63cde82e4ef0e6f472e7)
  has the same tree as [the merged revision](https://github.com/spatialanalyzer/briosa/commit/dab842d694096c09c2e04cc0e959a6334558b146).
- The frame check used the public API on
  [Server 0.13.1](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.1)
  at [`26f80ca4`](https://github.com/spatialanalyzer/briosa/commit/26f80ca4dee0f377ad52ff68c27f2a089bf878c2).
  The radial check used the worker from that package directly, without a
  server. The package SHA-256 was
  `5d232a3b9ca1145e0f96e93a96d20d85c6ab5efef959e799dedca2d51cb1c8ff`,
  matching the [release record](../../../../../docs/development/contract-major-3.md#server-0131).
- Both checks verified the connected application at runtime. The frame
  server had an activated SDK attestation configured from the SDK file
  version. The connection reported readiness for MP work. The frame
  record contains no runtime version reading for the activated SDK.
  The worker check verified the activated SDK version at runtime.

A local monitor checked application windows and process state.
Its labels describe what it could verify. `attention-required` called
for a window check. It did not identify the cause of the alert.

The startup monitor reported `attention-required` before preflight in both
jobs. Each stop record and signal was preserved. After each job loaded,
the maintainer confirmed it was untouched and approved its first preflight
on the same window. Each preflight found one matching application and no
SDK or bridge processes. Both checks verified that the collection count
increased by one before continuing setup.

## Results

| Measure | Frame, probe 58 | Radial, probe 59 |
| --- | ---: | ---: |
| Steps planned | 47 | 21 |
| `ExecuteStep` returned true | 47 | 9 |
| `GetMPStepResult` returned true | 47 | 9 |
| MP code 2 | 47 | 9 |
| Execution, result retrieval and MP code unknown | 0 | 1 |
| Steps never sent | 0 | 11 |
| Successful output reads | 106 | 10 |

Every recorded output read succeeded. Neither run repeated any operation
or sent an MP cleanup request after a stop.

## Frame copy

The public check ran from 00:47:02 to 00:47:04. It used the standard
operation profile, unchanged interaction mode, a 120-second worker
watchdog and a 150-second step limit.

The starting frame, each switch and the final restoration passed all
eight frame identity checks. Before copying, the harness read four
points under identity and again under a half turn about Z. The controls
produced distinct patterns. Each unsigned copy then returned MP code 2.
After switching to each verified copy, the harness read the same four
points. The scalar and vector coordinates agreed.

| Working frame | Pattern matching all four points | Origin unchanged |
| --- | --- | --- |
| Identity control | Identity | Yes |
| Half turn about Z | X and Y reversed | Yes |
| Unsigned X copy | Only X reversed | Yes |
| Unsigned Y copy | Only Y reversed | Yes |
| Unsigned Z copy | Only Z reversed | Yes |

Each group of four readings matched only the indicated pattern among
the five tested. Both controls preserve Z, so they do not independently
test whether the read path preserves negative Z. No step read an
internal handedness flag. The result describes the effect on these
points. Neither plan included a signed frame copy or parallel projection.

The last two steps restored and verified the starting frame. At 00:47:06,
after all 47 steps were recorded, the monitor reported `unable-to-observe`.
It could not confirm normal server shutdown.
The cause is unknown. The immediate count found only the scratch
application. Under separate recovery approval, postflight
passed and the job was discarded without saving. The final observation
at 00:49:38 found no remaining application, SDK or bridge processes.

## Radial projection

The worker check began at 00:52:02 with a 120-second step limit. The
first nine steps succeeded. The source read matched its control, the
perpendicular foot matched the expected location and the surface normal
was finite, nonzero and aligned with the expected direction up to sign.

At 00:52:03 the monitor reported `attention-required` during the first
shipped positive X trial. An axis error dialog was visible and the trial
was still pending. The record ended at 00:52:34 with the operator stop
and an indeterminate result for that trial. The dialog
supplies no MP code. The destination read, the other five trials and
their five reads were never sent. No signed and unsigned pair was
compared. It is unknown whether the interrupted call created a point.

The immediate count found the application and an SDK process.
The operator acknowledged the axis error dialog under the maintainer's
recovery instructions. Postflight failed because the SDK was still present.
It exited on its own. During recovery at 01:24:33 a count confirmed
that only the scratch application remained. The operator discarded the
job without saving.

The 300-second observation began at 01:25:21 after the application
closed. The first count found no remaining application, SDK or bridge
processes, so observation ended in the same second. No further trial ran.

SDK registration remained unchanged. Do not repeat the interrupted trial
to recover a result. A different radial check would need separate approval
and a new disposable job.
