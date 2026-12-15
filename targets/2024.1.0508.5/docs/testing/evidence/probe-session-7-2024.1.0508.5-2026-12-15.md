# SA 2024.1.0508.5 licensed probe session 7, 2026-12-15

[Frame and radial procedure](../licensed-probe-session.md#frame-and-radial-checks) · [Session results](https://github.com/spatialanalyzer/briosa/issues/607#issuecomment-7721197759) · [Axis mapping](https://github.com/spatialanalyzer/briosa/issues/551)

On this fixture, each unsigned frame copy reversed only the requested
coordinate and preserved the origin. The first shipped positive X radial
trial has an unknown outcome. Keep both projection bindings unchanged.

## Scope and identity

The maintainer separately approved each check and a temporary switch of
the SDK registration. Both checks ran on SpatialAnalyzer `2024.1.0508.5`.
Each used its own disposable job and had a ten-minute run limit. The
separate process observation after exit allowed up to five minutes. All
times are UTC on December 15, 2026.

At 02:09:49 the operator verified the original registration for
`2026.1.0529.7`. At 02:10:24 the operator verified the temporary
registration for `2024.1.0508.5` before starting the first job.

- The [harness](https://github.com/spatialanalyzer/briosa/commit/fcaedec3027f722620ea63cde82e4ef0e6f472e7)
  has the same tree as [the merged revision](https://github.com/spatialanalyzer/briosa/commit/dab842d694096c09c2e04cc0e959a6334558b146).
- The frame check used the public API on
  [Server 0.13.1](https://github.com/spatialanalyzer/briosa/releases/tag/v0.13.1)
  at [`26f80ca4`](https://github.com/spatialanalyzer/briosa/commit/26f80ca4dee0f377ad52ff68c27f2a089bf878c2).
  The radial check used the worker from that package directly, without a
  server. The package SHA-256 was
  `28aa2924c2b3d8da098d7f574453fd5b42eae2cef2ae1de7fd43f15af37182f0`,
  matching the [release record](../../../../../docs/development/contract-major-3.md#server-0131).
- Both checks verified the connected application at runtime. The frame
  server had an activated SDK attestation configured from the SDK file
  version and reported readiness for MP work. The frame record contains
  no runtime version reading for the activated SDK. The worker check
  verified the activated SDK version at runtime.

A local monitor checked window responsiveness and process ownership.
Its labels describe what it could verify. The maintainer authorized
routine recovery, including checking each untouched job before its
first preflight and discarding it without saving after a stop.

The startup monitor signaled `unresponsive` for the frame job and
`attention-required` for the radial job. Both stops preceded preflight
and SDK connection. The original records and signals were preserved.
After each job loaded, the operator verified the original scratch job,
one responsive application window and no dialogs. Each first preflight
used a fresh record for the same job and found one matching application,
no SDK and no bridge processes. Both checks verified that the collection
count increased by one before continuing setup.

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

Every recorded output read succeeded. Neither run repeated an operation
or sent an MP cleanup request after a stop.

## Frame copy

The public check ran from 02:12:59 to 02:13:01. It used the standard
operation profile, unchanged interaction mode, a 120-second worker
watchdog and a 150-second step limit.

All eight frame identity checks passed. The harness read four points
under the identity frame and again under a half turn about Z. The
controls gave distinct patterns. Each unsigned copy returned MP code 2.
The harness switched to each verified copy and read the same four points.
The scalar and vector coordinates agreed.

| Working frame | Pattern matching all four points | Origin unchanged |
| --- | --- | --- |
| Identity control | Identity | Yes |
| Half turn about Z | X and Y reversed | Yes |
| Unsigned X copy | Only X reversed | Yes |
| Unsigned Y copy | Only Y reversed | Yes |
| Unsigned Z copy | Only Z reversed | Yes |

Each group matched only the indicated pattern among the five tested.
Both controls preserve Z, so they do not independently test a negative
Z reading. No step read an internal handedness flag. The result describes
the effect on these points. Neither plan included a signed frame copy
or parallel projection.

The last two steps restored and verified the starting frame. Postflight
passed. The job closed without saving and the observation at 02:14:19
found no remaining application, SDK or bridge processes.

## Radial projection

The worker check began at 02:15:26 with a 120-second step limit.
The first nine steps succeeded. The source read matched its control,
the perpendicular foot matched the expected location and the surface
normal was finite, nonzero and aligned with the expected direction up
to sign.

At 02:15:28 the monitor reported `wrong-owner`. Its progress stream
still showed step nine pending. The harness recorded a successful
surface check at step nine and a dispatch at step ten, the first shipped
positive X trial. These records do not establish the order of the signal
and that dispatch. The monitor could not confirm ownership. That
does not establish that another owner was present.

The harness record ended at 02:15:59 with an operator stop. Step ten
was indeterminate. An axis error dialog was visible during recovery.
The dialog supplies no MP code. The destination read and the five
remaining trials with their five reads were never sent. No signed
and unsigned pair was compared. Whether the trial created a point
is unknown. Do not repeat it to recover a result.

The immediate count found the application and one SDK process.
The operator acknowledged the axis error dialog. Postflight
failed because the SDK was still present. A fresh count confirmed
it. The job closed without saving.

The 300-second observation began at 02:17:29. The observer waited
500 ms between counts. The last poll finished 480 ms beyond the window, at
02:22:30, with no application or bridge processes and one SDK
process still listed. The SDK exited without intervention. A separate
count at 02:27:44 found no application, SDK or bridge processes. This
later count leaves the failed postflight and elapsed window on record.

The first elevation request timed out without changing the registration.
At 02:30:07 the SDK was still registered to this target. After a second
request, the original SDK registration was restored and verified at
02:47:51. No application, SDK or bridge processes remained. No further
trial ran.

[Further radial investigation](https://github.com/spatialanalyzer/briosa/issues/614)
would require a different plan and separate approval before any new run.
