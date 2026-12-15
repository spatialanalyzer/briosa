# Bounded licensed probe session (#277)

`tools/Briosa.LicensedProbes` prepares the bounded licensed session from
[#277](https://github.com/spatialanalyzer/briosa/issues/277) for SpatialAnalyzer
`2026.1.0529.7`. It settles specific binding questions that portable tests cannot
answer. It is not broad validation of the operation surface.

The maintainer approved the probe list on 2026-10-03, and the second session's
changes (probes 24 and 25, and the re-runs of probes 2, 11, 17, and 22) on
2026-10-19. Probes 26 to 33 prepare the third session, which does not run probe 28:
the `sa-modal-dialog-open`
report and the `InteractionMode` setting
([#313](https://github.com/spatialanalyzer/briosa/issues/313)), a sample of the
runtime-select getters ([#350](https://github.com/spatialanalyzer/briosa/issues/350)),
the omitted fit seed ([#311](https://github.com/spatialanalyzer/briosa/issues/311)),
the typed partial success
([#351](https://github.com/spatialanalyzer/briosa/issues/351)), and USMN's excluded
groups omitted or empty
([briosa-dotnet#39](https://github.com/spatialanalyzer/briosa-dotnet/issues/39)). Probes 34 to 37 and the
`--observe-processes` command prepare the fourth session
([#402](https://github.com/spatialanalyzer/briosa/issues/402)); see
[Licensed session 4](#licensed-session-4-402). Probes 38 to 49 prepare the fifth
session ([#546](https://github.com/spatialanalyzer/briosa/issues/546)); probe 50 is
not prepared. See [Licensed session 5](#licensed-session-5-546). Probes 51 to 57 prepare the sixth
session ([#573](https://github.com/spatialanalyzer/briosa/issues/573)); see
[Licensed session 6](#licensed-session-6-573). **Attaching to a running
SpatialAnalyzer still needs a separate maintainer go-ahead at session time**
(AGENTS.md validation level 5). Until then, use the dry run only. The harness is
never packaged, never part of a licensed-runner payload, and never run by
ordinary builds or tests. CI only compiles it and runs its portable tests.

## Design

The session has two phases. Each phase uses exactly one SDK client and starts
from a clean SA instance. The phases never overlap.

| Phase | Client | Runs |
| --- | --- | --- |
| `public-api` | The generated gRPC client against one packaged Briosa server. The server's single worker is the only SDK client. | Every probe the public API can express. The harness sends only shipped sequences. |
| `worker` | The harness hosts one unchanged `Briosa.Worker.exe` from the same package over the existing private control protocol. No Briosa server runs. | Only what the public API intentionally cannot express: a skipped setter, a blank value or empty list the API rejects, a recased label, alternate step text, one list entry's item type (probe 49), several list setters skipped in one step (probe 47), or the other name of a shipped positive axis, unsigned for signed (probes 51 and 59) or signed for unsigned (probe 51). |

The public path follows the existing SmokeClient licensed-scenario pattern: the
target-specific confirmation flag, a loopback-only address, an exact target
identity check, required MP readiness, typed errors read from the trailer, and
no retry. It does not connect or stop the SDK. The operator does that with the
maintained lifecycle client.

The worker path is a minimal host, like the server supervisor. The worker owns
the only SDK client on its single STA. It reports the runtime-verified activated
SDK version, which must equal the target; the harness rechecks that identity at
Connect and on the armed verification reply, refusing with
`activated-sdk-identity-mismatch`, or `worker-startup-failed` for an invalid
attachment. It attaches with one `ConnectEx` attempt and proves execution
readiness with the bounded `Make a System String` (`SA Version`) probe before
any step, reading the connected SA version at runtime. A verified match admits
the session. A verified mismatch blocks it even when the operator supplied a
matching connected-SA attestation. If the probe succeeds with MP code 2 and
returns unrecognized version text, a matching attestation can supply the missing
identity. The worker reports diagnostic codes only, never raw exception text.

Every worker command starts from the target's own shipped command builder for
the same request that the public phase uses. At most one explicit variation is
then applied: omit one setter, blank one value with the same SDK binding, send
one list with no items, recase one label, replace the step text, (probe 49 only)
give one list entry an item type in place of the shipped `Any`, or send the other name
of a shipped positive axis through the same setter. Probe 51 compares both
families. Probe 59 varies only the signed radial choice to unsigned. Probe 47 widens two
of these, and the plan refuses both anywhere else: one step may skip several of
Set Relationship Associated Data's four list setters, and its `Individual Points`
may be sent as a point name list with no items. Every other empty list is a
collection object name list, as in probe 33. The dry run prints each sequence
exactly as it will be sent, every skipped setter included, using labels only and
never values.

| # | Question | Path | Steps |
| --- | --- | --- | --- |
| 1 | USMN nominals group: omit, blank, or value | value: public. Omit and blank: worker (the API requires a value). | `p01-value`, `p01-shipped`, `p01-omit`, `p01-blank` |
| 2 | Fit seed geometry | value: public. Omit and blank: worker. | `p02-*` and the `c02-*` result-plane counts |
| 3 | Chart template chart | value: public. Omit and blank: worker. | `p03-*` |
| 4 | UI profile file | value: public. Omit and blank: worker. | `p04-*` |
| 5, 6 | Bounding plane High and Low names (SDK defaults `HighPlane` and `LowPlane`) | value: public. Omit and blank: worker. | `p05-06-*`, `p05-*`, `p06-*`, plus default-name and harness-name counts |
| 7 to 10 | Retired: the callout view list getter and setter, Circle Line Mode, and mirror frame plane substitutions | none | none (see below) |
| 11 | Retired: the Mesh Orientation substitution | none | none (see below) |
| 12, 13 | Getters without evidence | public | `p12`, `p13` |
| 14 | Retired: the instrument reference list getter after a wildcard add | none | none (see below) |
| 15, 16 | Retired: the restored `DeleteCloudPointsByXYZRange` bounds | none | none (see below) |
| 17, 18 | Label case sensitivity | worker (the API cannot recase a label) | `p17-recased` (control `p02-shipped`), `p18-shipped`, `p18-recased` |
| 19 to 21 | SDK step text (#246) | worker (both texts on both targets) | `p19-*`, `p20-*`, `p21-*` |
| 22 | Retired: the vector group runtime-select getter | none | none (see below) |
| 23 | Vector group fractional percentages (0.9.1) | public | `p23` |
| 24 | R0 and R0a: does the radial delete accept the `Cloud Names` reference list that the deleted X Y Z range operation sent ([#307](https://github.com/spatialanalyzer/briosa/issues/307), [#310](https://github.com/spatialanalyzer/briosa/issues/310))? | public; destructive on disposable clouds only | `c24-*`, `p24-r0`, `p24-r0a` |
| 25 | Does SA Interaction Mode Silent suppress the observed blocking dialogs, and do prompts still work under it ([#313](https://github.com/spatialanalyzer/briosa/issues/313))? | public: zero-match wildcard, missing template chart, Ask for String. Worker: blank High and Low plane names. | `p25-*`, `c25-*`; see [Probe 25](#probe-25-interaction-mode) |
| 26, 27 | With the setting `Unchanged` and SA in Manual, does the server report `sa-modal-dialog-open` when a dialog blocks an MP until its watchdog fires (#313)? 26: zero-match wildcard. 27: template chart that matches no chart. | public; opt-in; each ends its run in a planned stall | `p26-*`, `p27-*`; see [Probes 26 to 29](#probes-26-to-29-modal-dialogs-and-the-interactionmode-setting) |
| 28 | Does the server's detector see the blank High plane name dialog (#313)? The public API rejects a blank name, so the server cannot send it. | worker; opt-in; ends its run in a planned stall; not part of the third session | `p28-*` |
| 29 | Does the server setting `InteractionMode=Silent` apply Silent after Connect, so that the public triggers fail at once (#313)? | public; opt-in; runs alone on a server started with the setting | `c29-*`, `p29-*` |
| 30 | Do the runtime-select getters return the operator's selection ([#350](https://github.com/spatialanalyzer/briosa/issues/350), [#312](https://github.com/spatialanalyzer/briosa/issues/312))? A sample: one operation per list getter kind and three single-value getters. | public; the operator selects | `p30-*`; see [Probe 30](#probe-30-runtime-select-sample) |
| 31 | Do Fit Geometry to Points and Fit Geometry to Point Group Projected to Plane accept the omitted seed ([#311](https://github.com/spatialanalyzer/briosa/issues/311))? | public (the API omits the setter when the seed is absent) | `p31-*`, `c31-*` |
| 32 | Is MP code 4 reported end to end as a typed partial success ([#351](https://github.com/spatialanalyzer/briosa/issues/351))? | public | `p32-partial`, `c32-partial` |
| 33 | Does SA run USMN correctly with `Groups to be Excluded` omitted or empty ([briosa-dotnet#39](https://github.com/spatialanalyzer/briosa-dotnet/issues/39))? The public API never sends SA an empty list. | worker | `p33-*`; see [Probe 33](#probe-33-usmn-excluded-groups) |
| 34 | How large are representative list results where the response budget applies ([#245](https://github.com/spatialanalyzer/briosa/issues/245), [#399](https://github.com/spatialanalyzer/briosa/issues/399))? | public and worker; opt-in | `p34-*`, `c34-*`; see [Probes 34 to 37](#probes-34-to-37) |
| 35 | Do the five corrected callout text setters work ([#220](https://github.com/spatialanalyzer/briosa/issues/220))? | public; opt-in; needs `callout_view` | `p35-*`, `c35-*` |
| 36 | Does the corrected TCP uncertainty notes getter work (#220)? | public; opt-in; needs `tcp_fixture` | `p36-notes` |
| 37 | Does the corrected robot `Machine ID` reach Get Robot/Machine Parameter (#220)? | public; opt-in; needs `robot_machine` | `p37-parameter` |
| 38 | Does the copy reverse the chosen frame axis, and does the parallel projection move along the requested WCF axis? | public; opt-in; projection needs `projection_surface` | `p38-*`, `c38-*`, and when `projection_surface` has `construct` true the setup steps `s-plane-PS38` and `s-surface-S38`; see [Licensed session 5](#licensed-session-5-546) |
| 39 | Does Generate General Mesh work with both sizes absent, and with 0.05 and 0.25? | public; opt-in | `p39-*`, `c39-*` |
| 40 | Does Generate General Mesh read or write its JSON file? | public; opt-in | `p40-*`, `c40-*` |
| 41 | Do the ZXZ and ZYZ decompositions return two different Rz angles? | public; opt-in | `p41-zxz`, `p41-zyz` |
| 42 | Does the link parameters getter accept the letter case SA returns? | public; opt-in; needs `robot_link`; getter only | `p42-link-get` |
| 43 | Which of Get Last Instrument Index's two `Instrument ID` outputs holds what? | public; opt-in | `p43-last-index` |
| 44 | Does an empty highlight list with the flag false clear the highlights? | public; opt-in; the operator answers | `p44-*` |
| 45 | Is SA's own auto-vectors group prefix followed by a space? | public; opt-in | `p45-relationship`, `c45-auto-vectors` |
| 46 | Does a skipped setter equal its documented default (two suffixes and the picture scale)? | public; opt-in; parts need `projection_surface` and `picture_callout` | `p46-*`, `c46-*` |
| 47 | How does Set Relationship Associated Data treat a skipped or empty list setter on a geometry relationship? | worker; opt-in | `p47-*`, `c47-*` |
| 48 | Does Extract Geometry from Point Clouds accept one skipped setter? | worker; opt-in | `p48-*`, `c48-*` |
| 49 | Does Generate Geometry Relationship Summary accept a list entry typed Relationship or Feature Check instead of `Any`? | worker; opt-in; the feature check part needs `feature_check` | `p49-*` |
| 50 | Does Delete Event work when the event is named with type `Any`? | not prepared; refused | none |
| 51 | Do the left-handed frame copy and the radial projection work with the signed axis name, and with the unsigned name of the same axis ([#551](https://github.com/spatialanalyzer/briosa/issues/551))? | worker; opt-in | `p51-*`, `c51-*`, and the setup steps `s-plane-PS51` and `s-surface-S51` |
| 52 | Can the second Z rotation of the ZXZ and ZYZ decompositions be obtained ([#554](https://github.com/spatialanalyzer/briosa/issues/554))? | public; opt-in | `p52-*` |
| 53 | Does a highlight clear with the list setter skipped clear the highlights ([#555](https://github.com/spatialanalyzer/briosa/issues/555))? | worker; opt-in; the operator reports | `p53-*` |
| 54 | Do frame-set export and import work with a frame layout, and with one other layout, each on a file of its own layout ([#558](https://github.com/spatialanalyzer/briosa/issues/558))? | public; opt-in; the operator answers | `p54-*`, `c54-*` |
| 55 | Which of the 44 layouts export and import a frame set (#558)? | public; opt-in; its own run | `p55-*`, `c55-*` |
| 56 | How do the five associated-data getters report a new plane fit (#556)? | worker, opt-in, alone | `p56-plane`, `p56-read` |
| 57 | Does the single-object runtime select return the selected object with its own type, under a concrete filter and under the any-type filter ([#543](https://github.com/spatialanalyzer/briosa/issues/543))? | public, opt-in, alone; the operator selects | `p57-select-concrete`, `p57-select-any` |

**Probe 2 fixture ([#311](https://github.com/spatialanalyzer/briosa/issues/311)).** The fits
in probes 2 and 17 fit the coplanar group `GFIT` (the four corners of `G1`). The
2026-10-07 session fitted `G1`, whose two points at z = ±20 exceed the default
fit profile's tolerance. Both targets' MP documentation lists that case as
`PARTIAL SUCCESS` ("the fit was successful, but the tolerance was exceeded"),
which is the MP code `4` that session recorded. A blank `Fit Profile Name`, which
the shipped mapping sends when the field is absent, selects the default profile.

**Runtime-select gesture ([#312](https://github.com/spatialanalyzer/briosa/issues/312)).**
SA's help (`Selection.htm`, `F2Selection.htm`) says that a click in the main tree
does not add to a prompt's selection. Licensed session 2 completed the retired
probe 22's selection with **F2**, a check in the selection tree, **OK**, then
**Enter**. Probe 30's prompts ask for the same gesture.

**Partial success trigger (#351).** Probe 32 fits `G1`, as the 2026-10-07 session
did, so that the tolerance is exceeded. That fit returned MP code `4`
(`PARTIAL SUCCESS`) and created its plane, the only code-4 trigger seen on both
targets. The shipped server now reports it as a success with execution state
`MP_EXECUTION_STATE_PARTIAL_SUCCESS`.

Step texts for #19 to #21 are the SDK View Code forms, which are authoritative
per #246: `Compute Group to Group Orientation (Rx,Ry,Rz)`,
`Angle Between Two Planes' normals` (straight apostrophe), and
`Show / Hide Points`. They are paired with the SA 2026 installed-documentation
forms (`(Rx, Ry, Rz)`, a curly apostrophe, and `Show/Hide Points`). Each record
states which text this target ships.

The optional SDK-ownership probes from #252 (worker crash, watchdog kill, parent
death) are not included, and not part of the fourth session's harness either; they
are kept in the draft pull request
https://github.com/spatialanalyzer/briosa/pull/428.

**Retired probes.** Probes 7 to 10 and 14 to 16 answered their questions in the
2026-10-07 session (see [Recorded sessions](#recorded-sessions)): on both exact targets the
substituted getters returned nothing and the substituted setters were rejected
with MP code `-1`. Briosa retired these operations
([#308](https://github.com/spatialanalyzer/briosa/issues/308),
[#310](https://github.com/spatialanalyzer/briosa/issues/310),
[#307](https://github.com/spatialanalyzer/briosa/issues/307)), so the plan no
longer sends them and `--exclude-probe` refuses their numbers. The numbers are
not reused, so the 2026-10-07 records keep their meaning. Retiring them also
removes the "Encountered an improper argument." dialog that preceded `p11` in
that session.

Probes 11 and 22 answered their questions in licensed session 2 (2026-10-25).
Run first and in isolation, the Mesh Orientation substitution raised that same
dialog and the MP never completed until the server's watchdog ended the worker.
The runtime-select gesture completed probe 22's selection, but the vector group
getter returned nothing. Briosa retired these operations
([#309](https://github.com/spatialanalyzer/briosa/issues/309),
[#350](https://github.com/spatialanalyzer/briosa/issues/350)), and the plan
retires both numbers the same way. It also drops the `GRID` and `CPOLY`
fixtures that only probe 11 used, and the runtime select that probe 25 sent
under Silent.

## Safety controls

- **Explicit confirmation.** A licensed run requires `--confirm-licensed-sa2026`.
  Any other target's confirmation is refused. Unknown, repeated, or
  contradictory options are refused before any client starts.
- **Dry run.** `--dry-run` builds and validates the plan, prints every planned
  call, and creates no channel, process, or connection. It refuses connection
  options.
- **One client.** The public phase requires exactly one SA process, one Briosa
  worker, and at most one SDK process. The worker phase requires one SA process
  and no Briosa server, Briosa worker, or `SpatialAnalyzerSDK` process. The
  harness counts processes by name only.
- **Harness-owned fixtures.** Setup counts collections, creates `B277`, and
  requires the count to rise by exactly one. Manual fixtures may never use `B277`.
- **Destructive scope.** Only probe 24's two steps destroy anything: `p24-r0`
  and `p24-r0a` each delete the points within 1 unit of `D1` from their own
  disposable 8-point cloud (`CDELR`, `CDELRA`). The only accepted destructive
  request is `DeleteCloudPointsByRadialDistanceFromPoints`. Plan validation
  proves that it names only one disposable cloud in `B277`, points only in
  `B277`, and that an earlier setup step creates the cloud. The session refuses
  the step unless that creation succeeded in the same session. Each delete
  requires a before-count of exactly 8, and the sentinel cloud `CDELS`, which no
  step targets, must still hold 8 points after both deletes, or the session
  stops as a containment failure. The worker phase never runs destructive
  operations.
- **Operator checkpoints.** A licensed run pauses at each checkpoint the dry
  run lists, and sends nothing until the operator answers it (see
  [Operator checkpoints](#operator-checkpoints)). An unanswered checkpoint stops
  the session (`operator-checkpoint-not-confirmed`). After a step, the step's own
  result is kept.
- **Interaction mode.** SA keeps its interaction mode across restarts and has no
  getter. Probe 25 therefore changes it only between its own baseline and restore
  steps, the plan refuses to end with Silent in effect, and a licensed run that
  includes probe 25 requires the operator's `--restore-sa-interaction-mode`. See
  [Probe 25](#probe-25-interaction-mode). The same holds for probes 26 to 29.
- **Opt-in probes and planned stalls.** Probes 26 to 29 and 34 to 61 run only when
  `--probe` names them (see [Selecting probes](#selecting-probes)). A stall step (probes 26
  to 28) accepts only the stall it is planned to end in. The plan holds at most one
  stall step, and it is always the last step, so nothing is ever sent after a
  stall. Probe 29 needs a server setting that no other probe uses, so it runs
  alone.
- **Stop on the first unexpected disposition.** Guards, setup steps, and worker
  controls accept only success. Wildcard checks also accept an MP failure,
  because an empty match may be reported that way. Probes and variants accept
  any determinate SDK outcome, because that outcome is the answer:

  | Outcome | Execution disposition | Accepted by probes and variants |
  | --- | --- | --- |
  | `Succeeded`: MP code `2`, or code `4` (`PARTIAL SUCCESS`), and every output retrieved | Completed | Yes |
  | `MpFailed`: `GetMPStepResult` returned true with another MP code, or code `4` from an operation on the server's exception list | Completed | Yes |
  | `OutputRetrievalFailed`: an MP code, but an output was not retrieved | Completed | Yes |
  | `ArgumentRejected`: a setter returned false; `ExecuteStep` was not called | Not started | Yes |
  | `ExecuteStepRejected`: setters returned true; `ExecuteStep` returned false | Started, outcome unknown | Never |
  | `MpResultUnavailable`: `ExecuteStep` returned true; `GetMPStepResult` returned false | Started, outcome unknown | Never |
  | `Indeterminate`: timeout, cancellation, lost channel, or untyped failure | Started, outcome unknown | Never |

  An SDK call that throws is classified by its proven phase, as the shipped
  server reports `SdkCallFaulted`: a fault before `ExecuteStep` is `NotStarted`
  and is not accepted; a fault in `ExecuteStep` or `GetMPStepResult` is
  `Indeterminate`; a getter fault after MP code `2` or `4` is `OutputRetrievalFailed`.
  The record keeps the value-free `sdk-*-faulted` diagnostic code.

  Code `4` is classified as the shipped server reports it
  ([#351](https://github.com/spatialanalyzer/briosa/issues/351)): a partial
  success is `Succeeded`, and the record keeps MP code `4`. The four operations
  on the server's `MpPartialSuccessExceptions` list report code `4` as
  `MpFailed`.

  The dispositions match the shipped server. Anything not accepted stops the
  session and leaves the remaining steps not run. This includes a not-started
  refusal, an unmet requirement, and every outcome whose completion is unknown.
  The record keeps the exact kind, for example `ExecuteStepRejected`, with the
  stop reason `outcome-unknown-do-not-replay`.
- **No replay.** Each step is sent at most once. A timeout, cancellation, or lost
  channel is recorded as an unknown outcome. After any outcome whose completion
  is unknown, including `ExecuteStep` returning false or `GetMPStepResult`
  returning false, no further step is sent and nothing is retried. In the worker
  phase the harness normally terminates its worker. It leaves the worker alone
  after a stop signal or an unknown outcome in probe 61.
- **Operator exclusions only remove probes.** `--exclude-probe` removes one
  probe's probe, variant, and check steps. It never removes a guard or fixture
  setup step, and the remaining plan must pass the same validation. See
  [Excluding probes](#excluding-probes).
- **Missing manual fixtures (#402).** A probe 34 to 37 step whose manual
  fixture the manifest omits is recorded as `fixture-missing`. It is never sent and
  never a pass, and the dry run, the JSON record (`fixtures_missing`) and the
  markdown record each name the missing keys. A guard or setup step never needs a
  manual fixture.
- **The harness ends only the worker it launched.** A termination request targets
  that process alone. The harness never ends SpatialAnalyzer, a server or an
  SDK process. The command
  `--observe-processes` only reads the process list.
- **No sensitive data.** Records hold labels, MP step text, dispositions, MP
  codes, output retrieval, counts of harness-created objects, and value-free
  flags (probes 30 and 33). They never hold argument or returned values,
  manifest contents, paths, or license data.

## Fixtures

### Created by the harness

Every phase creates these objects in the new collection `B277` before any probe
runs.

| Fixture | Purpose |
| --- | --- |
| `G1` with points P1 to P6: four corners of a 100-unit square at z = 0, plus two points at z = ±20 | Fits, bounding planes, ensure-unique, show/hide |
| `G2`: `G1` rotated 1° about Z | Group-to-group orientation (#19) |
| `PA` (normal +Z) and `PB` (45° to `PA`) | Seed geometry, reference plane, angle (#20) |
| `G3`: measured P1 to P3, one within ±1 and two 5 units out | Relationship `R1` and vector group `VG1` (one third in tolerance) |
| `GFIT`: the four coplanar corners of `G1` | Fits (#2, #17) |
| `GDEL` (eight points D1 to D9 without D6, as in the 2026-10-07 session) and clouds `CDELR`, `CDELRA`, and the sentinel `CDELS`, each built from `GDEL` | Radial delete controls (#24) |

The worker phase creates only `G1`, `G2`, `GFIT`, `PA`, `PB`, `G3`, `R1`, and `VG1`.

### Prepared manually

These cannot be created reliably through the public API. Prepare them once per
target in a disposable job that contains a collection named, for example,
`B277M`, and never a collection named `B277`. Save the job and reopen it at the
start of each phase. **Never save the job after a phase.**

1. **USMN instruments (#1, #33).** Two instruments in `B277M`, each with
   observations to the same four or more targets. Simulated observations are
   acceptable. Also a nominal point group, for example `Nominals`, that has the
   same target names. A manual USMN on this data must solve.
2. **Template chart (#3).** One existing chart. Its name goes in
   `template_chart_name`.
3. **User-interface profile file (#4).** Export a UI profile to a local file.
   Record its full path and profile name. This probe changes the active UI
   profile, so restore your own profile after the session.

Fixture manifest (the harness reads it; its values never appear in any output):

```json
{
  "schema_version": 1,
  "spatial_analyzer_target": "2026.1.0529.7",
  "usmn_instruments": [
    { "collection": "B277M", "instrument_id": 0 },
    { "collection": "B277M", "instrument_id": 1 }
  ],
  "usmn_nominals_group": { "collection": "B277M", "name": "Nominals" },
  "template_chart_name": "B277M Template",
  "ui_profile_name": "Default",
  "ui_profile_file": "C:\\briosa-277\\profile.xml"
}
```

The manifest no longer accepts `circle_line_surface`, which served a retired
probe. Remove it from a manifest written for the 2026-10-07 session, or the harness
refuses it as an unknown property. `callout_view` served the retired probes 7 to 10
and now serves probe 35, with the same shape; see
[Session 4 fixtures](#session-4-fixtures). The other session 4 keys are optional
too, so a manifest without them stays valid. Session 5 adds four more optional
keys; see [Session 5 fixtures](#session-5-fixtures). Session 6 adds none; see
[Session 6 fixtures and files](#session-6-fixtures-and-files).

## Probe 25: interaction mode

Probe 25 runs last in each phase. It verifies, before the
[#313](https://github.com/spatialanalyzer/briosa/issues/313) `InteractionMode`
setting is built, what SA Interaction Mode Silent does to the blocking dialogs
the 2026-10-07 session observed.

| Step | Public phase | Worker phase |
| --- | --- | --- |
| Baseline | `p25-baseline` sets the restore mode | `p25-baseline` sets the restore mode |
| Before Silent | zero-match wildcard (`c25-zero-match-baseline`), template chart that matches no chart (`p25-chart-missing-baseline`), Ask for String (`p25-ask-baseline`) | blank High and Low plane names (`p25-blank-*-baseline`) |
| Silent | `p25-silent` | `p25-silent` |
| Under Silent | the same three triggers | the same two blanks, with harness-name and default-name counts |
| Restore | `p25-restore` | `p25-restore` |

- **Modes.** `Set Interaction Mode` sets three values at once. Every probe 25
  step sends MP mode `Halt on Failure or Partial Success`, which SA documents as
  the value it returns to when a script exits, and MP dialog mode
  `Allow Application Interaction` (maintainer decision, 2026-10-19), so the
  operator can use SA's UI during prompts. Only the SA mode changes: the
  baseline and restore steps send `--restore-sa-interaction-mode`, the Silent
  step sends `Silent`. The baseline step makes the before-Silent steps a control
  in the same SA instance.
- **The restore mode comes from the operator.** SA persists the SA mode and the
  MP dialog mode across restarts and has no getter. On the probe machine a value
  named `InteractionMode` exists under
  `HKCU\Software\New River Kinematics\Spatial Analyzer\Settings`. Read it before
  the session, at the `p25-baseline`, `p25-silent`, and `p25-restore`
  checkpoints, and include its digit in the checkpoint answer as `registry-<digit>`,
  for example `none registry-0`. Whether and when SA writes it, and
  which mode each value means, are observations for the evidence record, not
  facts the harness relies on.
- **Dialogs that Silent does not suppress block the MP** until the operator
  clicks OK, as in the 2026-10-07 session. Watch the screen during every probe
  25 step and dismiss such a dialog promptly. In the public phase, start the
  server with a 2-minute quick budget and the harness with a longer step timeout
  (see [Phase 1](#phase-1-public-api)), so a dismissal is not overtaken by the
  watchdog.
- **Prompts.** For `p25-ask-baseline` and `p25-ask-silent`, replace the answer
  with `B277-entered` and click OK. The record keeps only whether the answer was
  the initial answer or that entry. Under Silent, SA may not prompt at all;
  record what it does.
- **If a session stops inside probe 25** after `p25-silent`, SA stays in Silent.
  Recover as in [When a session stops](#when-a-session-stops), then run the
  same phase with `--interaction-mode-restore-only --restore-sa-interaction-mode <mode>`
  on a clean SA. That plan sends only `p25-restore`.
- `--exclude-probe 25` removes the whole block; the run then needs no restore mode.

## Probes 26 to 29: modal dialogs and the InteractionMode setting

[#313](https://github.com/spatialanalyzer/briosa/issues/313) added the server
setting `Briosa:SpatialAnalyzer:InteractionMode` and the `sa-modal-dialog-open`
report. When an exchange stalls past its bound while SpatialAnalyzer shows a
modal dialog, the server reports that diagnostic instead of the generic timeout
code (see the
[Windows package guide](../operations/windows-package.md#spatialanalyzer-interaction-mode)).
These probes check both against the dialogs that licensed sessions 1 and 2
observed. All four are opt-in, and the third session runs 26, 27, and 29.

| Probe | Run | Steps | Expected |
| --- | --- | --- | --- |
| 26 | public, server setting `Unchanged` | `p26-baseline` sets the restore mode, which must be Manual. Then `p26-zero-match-stall`. | "No objects matched specified criteria." stays open until the 2-minute quick budget ends the MP. The server then reports `sa-modal-dialog-open`, failure kind `WORKER_WATCHDOG_TIMEOUT`, disposition `STARTED_OUTCOME_UNKNOWN`, and recovery guidance `OPERATOR_INTERVENTION_REQUIRED`. |
| 27 | public, server setting `Unchanged` | `p27-baseline`, `p27-chart-missing-stall` | The same, with "Template Chart Not found". |
| 28 | worker | `p28-baseline`, `p28-blank-high-stall` | "Blank 'High' Plane Not Allowed!" stays open until the step's 60 s deadline. The harness then runs the server's own detector, which reports `sa-modal-dialog-open`. |
| 29 | public, server setting `Silent` | `c29-zero-match-setting`, `p29-chart-missing-setting`, `p29-restore` | `external-connect` reports `ready_for_mp`, which the server allows only after Set Interaction Mode returned MP code `2`. The server log records event 1202 with `interaction-mode-applied`. Both triggers return MP code `3` within milliseconds, with no dialog. `p29-restore` sets the restore mode. |

- **Planned stalls (26 to 28).** Each stall step ends its run on purpose. When its
  outcome is the planned stall, the step is recorded as observed, the run
  completes with exit code `0`, and the record says `ended_in_planned_stall`. Its
  completion is still unknown: nothing is sent after it, and the run needs the
  [stall recovery](#after-a-planned-stall). Any other outcome is unexpected and
  stops the run as usual, for example MP code `3` because the dialog was
  dismissed, or the generic `worker-execution-watchdog-timeout` code.
- **Do not dismiss a stall step's dialog** until the harness prints the step's
  result. The console says `PLANNED STALL` when the step is dispatched. The
  checkpoint before the step confirms that no dialog is open. At the checkpoint
  after it, dismiss the dialog with OK and answer `dialog-dismissed`; the dialog's
  text is never recorded.
- **Every other dialog** in the same run, for example a zero-match dialog from a
  count check, must still be dismissed promptly, before the quick budget ends.
- **Why probe 28 runs in the worker phase, and not in the third session.** The
  public API rejects a blank plane name before dispatch, so a server can never send
  it. The worker phase has no server. When a worker step's deadline elapses, the
  harness checks for a dialog with the server's own detector
  (`SpatialAnalyzerModalDialogProbe`) before it ends its worker, as the server's
  watchdog does. Probe 28 therefore checks the shipped detection rule against the
  third dialog, but not the server's reporting path. No caller can reach that
  dialog, and licensed session 2 already showed that Silent suppresses both
  blank-plane dialogs, so the third session leaves probe 28 out. It stays opt-in, and
  the evidence records it as unrun.
- **Probe 29's server setting.** Start the server with the setting that the dry
  run prints (`--Briosa:SpatialAnalyzer:InteractionMode=Silent`). For every other
  public plan, the dry run prints `Unchanged`. The setting persists the mode in SA.
  `p29-restore` returns SA to the restore mode, and the server sets Silent again
  only at its next Connect. If the run stops before `p29-restore`, restart the
  server **without** the setting before you run `--interaction-mode-restore-only`
  (see [When a session stops](#when-a-session-stops)).

## Probe 30: runtime-select sample

[#350](https://github.com/spatialanalyzer/briosa/issues/350) removed the vector
group runtime select, because its getter returned nothing after a completed
selection. Probe 30 samples the other runtime-select operations: one per list
getter kind, and three single-value getters. Its vector name list step
(`p30-vector-list`) was retired with its operation after licensed session 3
([#363](https://github.com/spatialanalyzer/briosa/pull/363)): on both targets F2
opened "This selection mode does not allow a list." and no operator could complete
the selection. The step id is not reused.

| Step | Getter | Value kind | Operator selects |
| --- | --- | --- | --- |
| `p30-point-list` | `GetPointNameRefListArg` | point name list | `B277::G1::P1` |
| `p30-object-list` | `GetCollectionObjectNameRefListArg` | collection object name list (Object Type Plane) | `B277::PA` |
| `p30-relationship-list` | `GetCollectionObjectNameRefListArg` | collection item name list | `B277::R1` |
| `p30-instrument-list` | `GetColInstIdRefListArg` | collection instrument list | the first USMN fixture instrument |
| `p30-instrument` | `GetColInstIdArg` | collection instrument | the first USMN fixture instrument |
| `p30-point` | `GetPointNameArg` | point name | `B277::G1::P1` |
| `p30-collection` | `GetCollectionNameArg` | collection name | `B277` |

SA's prompt names the fixture and the gesture. Press **F2**, check the fixture in
the selection tree, click **OK**, then press **Enter**. The record keeps the number
of items returned and whether they are exactly the requested fixture
(`selection_count`, `selection_is_requested`), never a name. A getter that returns
nothing is recorded as `OutputRetrievalFailed`, as the removed operation was.

The first USMN fixture instrument is the first entry of `usmn_instruments` in the
fixture manifest. Both instrument steps select it, and `selection_is_requested` is
true only for that instrument.

Reading the results:
- `p30-object-list` and `p30-point` use getters that earlier sessions read after
  other MP steps: the wildcard counts, and probe 12. A failure there points at the
  runtime select rather than at the getter.
- The two instrument steps are controls for each other. If both fail, investigate
  their shared selection path before either getter.
- A retirement decision stays scoped to the RPC and exact target observed. A failed
  step does not retire the other operations of the family, or the same operation on
  the other target.

The sample leaves out:
- the report and picture lists, which use the relationship list's getter and value
  kind and need fixtures this job does not have;
- the object-name single getter, which probe 13 read after Ensure Unique;
- the cloud-point select, which needs a pick in the graphics view;
- the eight surface-face constructors and the surface-face list, which need CAD
  surfaces. The constructors have no getter.

## Probe 33: USMN excluded groups

Every client offers USMN's `excluded_groups` as optional
([briosa-dotnet#39](https://github.com/spatialanalyzer/briosa-dotnet/issues/39)),
but the mapping that session 3 tested required at least one group. It refused an
empty list with `InvalidArgument` before SA saw the request, so only the worker
phase can ask SA whether USMN needs the list. Since
[#363](https://github.com/spatialanalyzer/briosa/pull/363), the server skips the
setter for an empty list instead, so the public API still never sends one. Probe 33
runs USMN three times on probe 1's fixtures:

| Step | `Groups to be Excluded` | Expected if SA runs USMN correctly without the list |
| --- | --- | --- |
| `p33-shipped` | `G3`, as the shipped request sends it (the control) | MP code `2` and both outputs |
| `p33-omit` | setter skipped | MP code `2`, both outputs, and the control's errors |
| `p33-empty` | a list with no items | the same |

- `G3` is a harness group that USMN does not use, so excluding it and excluding
  nothing should give the same solution.
- The harness keeps the control's RMS and maximum errors in memory. Each variant
  records only `errors_equal_control`: `true` when both its errors equal the
  control's within one part per million (an absolute 1e-9 for a zero error). No
  error value is recorded.
- The variants accept any determinate outcome, so an MP failure or a refused
  setter is an answer, and the run continues. An outcome whose completion is
  unknown stops the run as usual, and `p33-empty` is then recorded as not run.
- USMN runs with `Show USMN Dialog` set to `No`. If a dialog opens anyway, dismiss
  it within the step timeout and answer `dialog-dismissed` at the checkpoint after
  the step.
- Excluding `G3` does not change the solution, so the probe cannot tell a skipped
  setter from one that SA kept from the control. The shipped server already relies
  on skipped setters elsewhere, for example for Quick Align's empty lists.

**What the result decides.** Read each target's record on its own; a result never
carries over to the other target.
- If SA runs either variant correctly (all three of its hypotheses match), the
  server accepts an empty `excluded_groups` before the protocol checkpoint
  ([#363](https://github.com/spatialanalyzer/briosa/pull/363)). It skips the setter,
  as it does for Quick Align's empty lists, or sends the empty list, whichever the
  probe shows SA accepts. The clients keep the list optional.
- If SA runs neither variant correctly, `excluded_groups` becomes required in the
  0.5.0 clients.

**Result (licensed session 3, 2026-11-09).** Both targets ran `p33-omit`
correctly, and the SDK setter refused the empty list in `p33-empty`
(`ArgumentRejected`), so that step never ran. #363 therefore skips the setter for
an empty list and never sends one. The clients keep the list optional.

**Not covered.** The server also refuses five other lists when they are empty.
The third session does not probe them:
- Locate Instrument (Group to Surface Quick Fit) `other_objects_to_transform`:
  neither fixture job has a surface to fit to, and adding one would need manual
  work with licensed SA in both jobs. The list becomes required in the 0.5.0
  clients, as the server requires it now.
- Feature Inspection Auto Filter's `point_names`, `group_names`, `cloud_names`,
  and `feature_check_name_list`: a probe would need CAD with feature checks. They
  become required in the 0.5.0 clients.

## Operator checkpoints

A licensed run prints one progress line when it dispatches each step and one
when the step returns, with the step identifier, the outcome kind, the MP code,
and the elapsed time. At each checkpoint it writes a request file into the
`checkpoints` folder of `--output-directory`, prints its name, and waits up to
`--operator-timeout-seconds` for the matching `.response.txt` file. Write one
line to it:

- `none` when no dialog was open;
- `dialog-seen` when a dialog appeared and was already gone, or `dialog-dismissed`
  when you dismissed it with OK, including during the step; or
- `license-prompt-abort` when SpatialAnalyzer shows a license prompt. Do not
  dismiss it and do not copy anything from it. The run then sends nothing more.

At a checkpoint of probes 51 to 57 (session 6) the first word is `none` or
`license-prompt-abort` only. `dialog-seen` and `dialog-dismissed` are refused there,
because nothing is dismissed for the harness in session 6. For a license
prompt, follow [License prompt first](#license-prompt-first). For any other
prompt or dialog at a checkpoint, or if SA does not respond, touch nothing
and create `checkpoints\operator-stop.signal` instead of answering. See
[Stopping a run without touching SpatialAnalyzer](#stopping-a-run-without-touching-spatialanalyzer).

For probes 60 and 61, wait for each new request file. Read the unique
response filename at the end of that request. Confirm that the reserved
scratch job is still active, SpatialAnalyzer responds and no dialog or
prompt appeared. Only then write `none` as a single UTF-8 line with no
spaces or extra lines. Close the temporary file in the same folder and
rename it to the requested filename. Allow time for the harness to read
it before the deadline. A late, unreadable or malformed response stops
the run. Never reuse an answer from another checkpoint.
Use `license-prompt-abort` or the license signal for a license prompt.
For any other prompt, a different or uncertain job, or an unresponsive
application, use `checkpoints\operator-stop.signal`. Leave SpatialAnalyzer
untouched. A prewritten response, an invalid answer or a missing confirmation
stops the run. A received result stands even when its confirmation is missing.
A failed check, a stop signal or an unknown outcome ends the sequence without
waiting for another confirmation. Never repeat a stopped step.

For the other probes you may add up to two detail words after the first: `lines-shown` or
`lines-not-shown` (probe 35's callout lines), `highlight-shown` or
`highlight-not-shown` (probe 44's highlight state) and
`registry-<digit>` (probe 25's `InteractionMode` registry value). After a probe 53
highlight step, `none` is followed by exactly one of `highlights-0`,
`highlights-1-first`, `highlights-1-second` and `highlights-2`: which of the step's
two harness items show a highlight. No other checkpoint accepts these four words,
and a session 6 checkpoint accepts no other detail word. Nothing else is accepted, so no dialog text,
machine or account name, process id, license text or path can reach a record, and
none may be written anywhere else in the evidence either. Except on probes 60 and 61, the
harness sets a refused answer aside as `.refused-<n>.txt` and keeps waiting.
The following steps require checkpoints.

| Step | When | Why |
| --- | --- | --- |
| `p24-r0`, `p24-r0a` | after | #307: record any dialog from the delete before the next step |
| every probe 25 step | after | #313: record whether each trigger opened a dialog |
| the stall steps of probes 26 to 28 | before and after | #313: no dialog before the step; after it, the dialog that stalled it, still open |
| every other step of probes 26 to 33 | after | record any dialog, including the selection prompt of probe 30 and a zero-match dialog from a count |
| `p42-link-get`, every probe 44 step, and probe 46's `c46-callouts-before`, `p46-scale-absent`, `p46-scale-default` and `c46-callouts-after` | after | #546: record any dialog; at probe 44, also whether the harness object is highlighted |
| every probe 53 highlight step, and probe 54's `p54-export-other-layout`, `p54-import-harness-other`, `c54-import-harness-other`, `p54-reimport-other-layout` and `c54-reimport-other-layout` | after | #573: confirm that SA shows no dialog and responds, and never dismiss one (create the stop file instead); at probe 53, also which of the step's two harness items show a highlight |
| probe 57's `p57-select-concrete` and `p57-select-any` | before and after | #543: before, SA shows no dialog and the harness plane is in the job; after, SA shows no dialog and responds. Never dismiss anything (create the stop file instead) |
| every step of probes 60 and 61, including guards and setup | before and after | Confirm the active scratch job and responsiveness at both pauses. Never dismiss a prompt. |

## Dry run

Run the dry run from this target directory with the pinned SDK. It needs no SA,
license, or SDK.

```powershell
dotnet restore Briosa.slnx --locked-mode
dotnet build tools/Briosa.LicensedProbes -c Release --no-restore
$probe = 'tools/Briosa.LicensedProbes/bin/Release/net10.0-windows/Briosa.LicensedProbes.exe'
& $probe --phase public-api --dry-run --fixtures C:\briosa-277\fixtures.json
& $probe --phase worker --dry-run --output-directory artifacts\probe-277\plan-worker
```

Without `--fixtures`, the dry run uses a built-in placeholder manifest. With
`--output-directory`, it also writes JSON and markdown plan records marked as
dry runs. Those records are not evidence.

## Excluding probes

`--exclude-probe <n>` removes probe `n` from the selected phase. `n` is one probe
number from the approved list (the `#` column above), for example `24`. Repeat
the option to exclude several probes. It is accepted in dry runs and licensed
runs of both phases. Earlier sessions only. For session 4, follow
[F1](#fallback-rules-proposed); nothing from a stopped run is rerun under its
authorization. Use it to collect the remaining probes when one probe
cannot run, for example after it stopped a session. Rerun the whole phase on a
clean SA as described in [When a session stops](#when-a-session-stops).

```powershell
& $probe --phase public-api --dry-run --fixtures C:\briosa-277\fixtures.json --exclude-probe 24
```

The harness refuses, before any client starts and with exit code `2`:

- a value that is not one canonical probe number (`024`, `+24`, and `5-6` are
  refused), a number outside the approved list, a retired probe (7 to 11,
  14 to 16, 22), or the same number twice;
- a probe that has no steps in the selected phase, for example `17` in the
  public phase or `24` in the worker phase;
- a probe that shares a step with another probe unless both are excluded:
  `5` and `6` share `p05-06-value` (public) and `p05-06-shipped` (worker);
- an exclusion that would remove a prerequisite of a remaining step. The plan
  declares these explicitly, and the dry run prints them as
  `prerequisites (run earlier)`. `p17-recased` needs its control
  `p02-shipped`, so the worker phase refuses `--exclude-probe 2` unless
  `--exclude-probe 17` is also given;
- an exclusion that leaves no probe in the phase.

Excluding a probe removes only its probe, variant, and check steps, for example
`p02-value` and `c02-value` for probe 2 in the public phase. Guard and fixture setup steps always run, including fixtures
that only the excluded probe uses, so the remaining probes see the same SA
state as in the full plan.

The dry-run output, the JSON record, and the markdown record each state the
exclusion, for example
`Excluded by operator: #24 — reason not recorded by harness`. Excluded steps
keep their place in the records with the classification `excluded` (markdown:
"Excluded by operator; not sent."), which is distinct from `not-run`, a planned
step that a stop or refusal prevented. A licensed run completes, with exit code
`0`, when every step that was not excluded is observed.

The harness does not record why a probe was excluded. **Every exclusion must be
justified in the committed evidence**: name the earlier record that stopped (or
the other reason), the step, and its stop reason, and state that the excluded
probe remains unanswered by this record.

`--exclude-probe` refuses the opt-in probes 26 to 29 and 34 to 61, which the default
plan never contains.

## Selecting probes

`--probe <n>` runs only probe `n` of the selected phase. Repeat it to run several
probes. It is the only way to run the opt-in probes 26 to 29 and 34 to 61 (probe 50
is not prepared), and the third session uses it so that it does not repeat the
probes that earlier sessions answered.

Run probe 56 alone in the worker phase. Mixing it with another probe would
change the starting conditions for the read-back.

Run probe 57 alone in the public phase, on a fresh scratch job. The harness
refuses it with any other probe, and it has no worker steps.

Run [probe 60](#public-relationship-read) alone in the public phase on a
fresh scratch job. There is no worker variant.

Run the [unsigned radial check](#unsigned-radial-check) alone as worker
probe 61. The [frame check](#frame-and-radial-checks) runs alone as public
probe 58. Worker probes 51 and 59 are available only as historical dry runs.
The signed radial trial they contain must never be repeated.
Earlier plans keep every guard and shared fixture step. Session 5's two
projection surface setup steps, `s-plane-PS38` and
`s-surface-S38`, are not shared: they run only when probe 38 or 46 is selected and
the manifest's `projection_surface` asks the harness to make the surface
(`construct` true); see [Session 5 fixtures](#session-5-fixtures). Session 6's two,
`s-plane-PS51` and `s-surface-S51`, are not shared either: they run only when probe
51 is selected, and no manifest key changes them; see
[Session 6 probes](#session-6-probes).

```powershell
& $probe --phase public-api --dry-run --probe 30 --probe 31 --probe 32 --probe 26 --restore-sa-interaction-mode manual
& $probe --phase worker --dry-run --probe 33
```

The harness refuses, before any client starts and with exit code `2`:

- `--probe` together with `--exclude-probe` or `--interaction-mode-restore-only`;
- a value that is not one canonical probe number, a retired probe, or the same
  number twice;
- a probe that has no steps in the selected phase;
- a selection that splits a step serving several probes (`5` without `6`), or that
  leaves out a prerequisite of a selected step: in the worker phase, `--probe 17`
  needs `--probe 2`;
- two stall probes, for example `--probe 26 --probe 27`;
- probe 29 with any other probe;
- probe 57 with any other probe;
- probe 58 or 59 with any other probe;
- a stall probe with a restore mode other than `manual`. The stall ends the run,
  so no later step could restore another mode.

The dry run, the JSON record (`selection`), and the markdown record each state
the selection, for example
`Selected by operator (--probe): #26, #30; no other probe is part of this plan`.
Probes that were not selected do not appear in the records at all.

## Licensed session (only after the session-time go-ahead)

Use the package and harness built from the same reviewed commit. Pass
`--harness-revision <sha>` so the record names that commit. Each attestation
reference is one of the harness's predefined evidence aliases, which say which kind
of evidence was read and never what it said: `sa-title-bar`, `sa-about-dialog`,
`sa-installed-programs`, `sdk-file-version` or `installer-record`. The harness
refuses any other reference; use the same aliases for the server's attestation
arguments.

### Phase 1: public API

1. For session 4, check the [clean state](#before-the-session-once-per-target)
   instead and skip the rest of this step: nothing is closed to make it. Otherwise,
   close every SpatialAnalyzer, Briosa, and `SpatialAnalyzerSDK` process. Start
   exactly one SA `2026.1.0529.7` instance normally, not hidden, and open the
   fixture job.
2. Run `./eng/Test-LicensedRunnerState.ps1 -Phase Preflight`. For session 4, run it
   through the [state check](#running-the-state-check) wrapper instead.
3. Extract the package. Start `Briosa.Server.exe` with
   `--Briosa:Desktop:Mode=Disabled`, the loopback port, and the activated-SDK
   attestation version and reference. Leave the connected-SA attestation
   unconfigured to require runtime verification, or configure both its version
   and reference to allow the fallback. Add every
   `--Briosa:` argument that the public-phase dry run prints for the same plan
   (the same `--probe` or `--exclude-probe` options): the `Server admission`
   arguments and the `InteractionMode` setting. The
   packaged `standard` profile does not admit the device and operator-guided
   probes, so the harness needs `--Briosa:Security:Operations:Profile=device`
   plus a per-operation `allow` override for each operator-guided selector and
   for the probe 25 operations. The harness refuses a plan that needs an
   exclusive workflow, which no setting can admit. Also add
   `--Briosa:Worker:ExecutionWatchdogTimeout=00:02:00`: probe 25 opens dialogs
   that block a quick MP until the operator dismisses them, and the default
   30 s quick budget would end the run as an unknown outcome first. Record the
   setting in the evidence.
4. With the connected-SA attestation omitted, run the guarded command below.

   ```powershell
   Briosa.LifecycleClient --address http://127.0.0.1:50051 --scenario external-connect --timeout-seconds 90 --require-no-connected-sa-attestation
   ```

   The command must report `ready_for_mp` and
   `connected_spatial_analyzer_identity.source` must be `RUNTIME_VERIFICATION`.
   For a supplied attestation pair, omit `--require-no-connected-sa-attestation`
   and check for `RUNTIME_VERIFICATION` or `OPERATOR_ATTESTATION`.
   For session 4, a license prompt during this step
   has its own branch in [License prompt first](#license-prompt-first).
5. Run the public phase. Its client step timeout must exceed the 2-minute quick
   budget:

   ```powershell
   & $probe --phase public-api --confirm-licensed-sa2026 `
     --fixtures C:\briosa-277\fixtures.json `
     --output-directory artifacts\probe-277\public-api `
     --address http://127.0.0.1:50051 --harness-revision <sha> `
     --step-timeout-seconds 150 --restore-sa-interaction-mode <manual|automatic>
   ```

   Answer each [operator checkpoint](#operator-checkpoints) as it is printed.
   During each probe 30 step, SA prompts for a selection: press **F2**, check the
   fixture that the prompt names in the selection tree, click **OK**, then press
   **Enter**, within `--operator-timeout-seconds` (default 300).
6. For session 4, follow [Session 4 postflight](#session-4-postflight) now and skip
   the remaining instructions in this step, including `stop-sdk`. Otherwise, run `Briosa.LifecycleClient ... --scenario stop-sdk`, stop the server,
   and run `Test-LicensedRunnerState.ps1 -Phase Postflight`.

### Phase 2: worker

1. For session 4, check the [clean state](#before-the-session-once-per-target)
   instead and skip the rest of this step. Otherwise, close SA completely, without
   saving. Start one clean SA `2026.1.0529.7`
   instance and reopen the fixture job. Do not start a Briosa server.
2. Run `Test-LicensedRunnerState.ps1 -Phase Preflight`. For session 4, run it
   through the [state check](#running-the-state-check) wrapper instead.
3. Run the worker phase with the worker from the same extracted package:

   ```powershell
   & $probe --phase worker --confirm-licensed-sa2026 `
     --fixtures C:\briosa-277\fixtures.json `
     --output-directory artifacts\probe-277\worker `
     --worker-path <extracted package>\Briosa.Worker.exe `
     --harness-revision <sha> --restore-sa-interaction-mode <manual|automatic>
   ```

   To allow fallback, add both `--connected-sa-attested-version <observed release>`
   and `--connected-sa-attestation-reference <evidence alias>`. Use the actual
   connected application release established by retained evidence and the alias
   for the kind of evidence reviewed. The worker phase requires that release to
   match the target. A half pair is rejected before the worker starts.

   Answer each [operator checkpoint](#operator-checkpoints) as it is printed. The
   worker's step timeout (`--step-timeout-seconds`, default 120 s) is its only
   watchdog, so dismiss a blocking dialog well within it.

4. For session 4, follow [Session 4 postflight](#session-4-postflight) now and skip
   the rest of this step. Otherwise, run `Test-LicensedRunnerState.ps1 -Phase Postflight`
   and close SA without saving.

Both phases record the observed connected-SA evidence source in
`identity.connected_sa_evidence`. When runtime verification supplies a
recognized release, `identity.connected_sa_runtime_version` records the
four-part release number. The record omits raw probe text.

Exit code `0` means every step that was not excluded was observed as planned. `1` means the session
stopped or was refused, and the record says where and why. `2` means a usage or
manifest error, and nothing started.

### Third session: runs

The third session runs probes 26, 27, and 29 to 33, in three public runs and one
worker run per target. Each run needs the maintainer's go-ahead, and each starts
from a clean SA with the fixture job: a public run as step 1 of phase 1 describes,
and run D as step 1 of phase 2 describes. Every run uses
`--restore-sa-interaction-mode manual`. The public runs also use the 2-minute quick
budget and `--step-timeout-seconds 150`. Run D has no server and no quick budget:
the worker's default step timeout of 120 s is its only watchdog.

Build the packages from the reviewed merge commit with the label `0.10.0-probe-s3`.
The label also appears as the server version in the records. Record the merge SHA
and the SHA-256 of both targets' packages in the evidence. The probe build still
declares compatibility 2.0 on both targets; the major-3 freeze raises it to 3.0
separately.

| Run | Phase | Selection | Server setting from the dry run | Ends with |
| --- | --- | --- | --- | --- |
| A | public | `--probe 30 --probe 31 --probe 32 --probe 26` | `Unchanged` | the planned stall `p26-zero-match-stall` |
| B | public | `--probe 27` | `Unchanged` | the planned stall `p27-chart-missing-stall` |
| C | public | `--probe 29` | `Silent` | `p29-restore` |
| D | worker | `--probe 33` | none (no server) | `p33-empty` |

In run C, check the server log for event 1202 with `interaction-mode-applied`
before you run the harness. If run A stops before its stall, run probe 26 again
alone with `--probe 26`. The evidence records probe 28 as unrun. Read run D's
record as [Probe 33](#probe-33-usmn-excluded-groups) describes before the server or
the clients change `excluded_groups`.

Before closing [#313](https://github.com/spatialanalyzer/briosa/issues/313), read
these facts from each target's records. The harness exit code alone does not
establish them:

- **Runs A and B.** The stall step's `execution_disposition` is exactly
  `StartedOutcomeUnknown`. The match for a planned stall compares the transport, the
  diagnostic, the failure kind, and the recovery guidance, but not the disposition.
- **Run C.** `c29-zero-match-setting` and `p29-chart-missing-setting` both have MP
  code `3`, and the operator's answer after each one is `none`, so no dialog opened.
  These steps accept other determinate outcomes too, and the MP code is a hypothesis
  that does not stop the run.

### When a session stops

For the [fixed release sweep](silent-regression.md), use its own stop
and new-attempt rules. The numbered-probe rerun instructions below do
not apply. Connect may have set Silent, which persists across restarts.
If the restore was never submitted, establish the current state with
the operator and agree a separate recovery plan before restoring the
recorded mode. Use `InteractionMode=Unchanged` on a recovery server.
If the restore outcome is uncertain, never repeat it to obtain evidence.

For session 4, follow [Session 4 postflight](#session-4-postflight) now and skip the
remaining instructions in this section, including `stop-sdk`.

An unknown outcome (`outcome-unknown-do-not-replay`), including `ExecuteStep`
or `GetMPStepResult` returning false, can leave SA or the SDK in an uncertain
state. Do not rerun the phase against the same SA instance. Follow
the licensed-runner recovery steps: close residual Briosa and SDK processes,
close every SA instance, and start a clean one. Other stop reasons, such as a
failed fixture step, unmet requirement, or failed control, also end the phase.
After fixing the cause, rerun the whole phase from step 1 on a clean SA. Steps
are never resumed or replayed individually. To collect the remaining probes
without the probe that stopped the session, rerun the whole phase from step 1
on a clean SA with `--exclude-probe` (see [Excluding probes](#excluding-probes)).
The rerun repeats every guard, fixture, and remaining probe step; it never
resumes the stopped session.

If the stop came after `p25-silent` and before `p25-restore` completed, SA is
still in Silent, and it stays so across restarts. After recovery, on a clean SA,
run the same phase with `--interaction-mode-restore-only` and the same
`--restore-sa-interaction-mode` before anything else. It sends only
`p25-restore`, and needs no fixture job.

The same applies when run C (probe 29) stops before `p29-restore` completed,
because its server set Silent at Connect. Start the server for the recovery from
the restore-only dry run, which prints `InteractionMode=Unchanged`. A server that
still has the Silent setting would set Silent again at its Connect.

### After a planned stall

For session 4, follow [Session 4 postflight](#session-4-postflight) now and skip the
remaining instructions in this section, including `stop-sdk`.

A run that ends in its planned stall (probes 26 to 28) completes, but the stalled
step's completion is unknown, so recover before any further SDK use:

1. At the checkpoint after the stall step, dismiss the dialog with OK and answer
   `dialog-dismissed`. Never record the dialog's text.
2. Public runs: run `Briosa.LifecycleClient ... --scenario stop-sdk`, then stop the
   server. The worker run has already ended its worker.
3. Close SA without saving (File > Exit > No).
4. Census the processes. A `SpatialAnalyzerSDK` process that a stalled worker
   activated can outlive SA ([#252](https://github.com/spatialanalyzer/briosa/issues/252)).
   Stop it only with the maintainer's OK, and record that in the session notes.
5. Start the next run from a clean SA.

## Licensed session 4 (#402)

[#402](https://github.com/spatialanalyzer/briosa/issues/402) supplies the result
sizes that Server 0.10.1 and its follow-ups wait for
([#245](https://github.com/spatialanalyzer/briosa/issues/245) and
[#399](https://github.com/spatialanalyzer/briosa/issues/399)), and exercises the
bindings that [#220](https://github.com/spatialanalyzer/briosa/issues/220) and
[#221](https://github.com/spatialanalyzer/briosa/issues/221) corrected but never ran
live.

**Not in this session.** The SDK-ownership scenarios of
[#252](https://github.com/spatialanalyzer/briosa/issues/252) are kept, with the
findings that keep them out, in the draft pull request
https://github.com/spatialanalyzer/briosa/pull/428. Cold-start timings for
[#371](https://github.com/spatialanalyzer/briosa/issues/371) are prepared
separately in the draft pull request https://github.com/spatialanalyzer/briosa/pull/431.
The `briosa-examples` tutorials are recorded as not run in session 4 (decision D9):
each language example starts its own Briosa server, and this session has no residual
check between programs, no empty-job preflight, and no timeout or license-prompt rule
for a running example.

Session 4 attaches no second SDK client, and its harness stops no SDK generation and
terminates no process except the worker it launches itself in the worker phase. For
#252 it only records, read-only, what postflight observes.

**Status: prepared, not run.** Nothing in this section may run against a licensed
SpatialAnalyzer until the maintainer authorizes the session, and again at each
authorization point below (AGENTS.md validation level 5). Every rule marked
**Proposed** is a recommendation until the maintainer agrees to it on #402; change
it to **Agreed** with the date before the session starts.

**One action while a clock runs.** No timed step may wait on a question or on the
operator's judgement. If SpatialAnalyzer shows a license prompt, the
[license rule](#license-prompt-first) applies before every other instruction in this
section. Otherwise, if a situation is not covered by an agreed rule, stop the run
with Ctrl+C as the [abandon rule](#abandon-rule-proposed) does, record it, and ask
between runs.

**Operating precondition: exclusive use, reserved by the maintainer.** The session
needs exclusive use of the Briosa server it starts, of the worker the harness hosts,
and of the SpatialAnalyzer instance, for its whole duration; the project's initial
target is single-tenant (see AGENTS.md). Nothing the operator can check establishes
that, so it is a maintainer reservation (decision D2): before authorizing the
session, the maintainer confirms that no other client will use a Briosa worker, a
loopback Briosa server or SpatialAnalyzer on the machine while the session lasts,
and the evidence records that confirmation. The preflight process check is what it
is: a check for known Briosa and SDK processes at that moment. The probes are
passive: they do not defend against another client changing server or SA state
during a run; they record what they observe.

This target is observed on its own. Nothing recorded on SA `2024.1.0508.5` applies here,
and nothing recorded here applies there.

### What each scope item uses

| # | Scope item | Command | Records | Posted on |
| --- | --- | --- | --- | --- |
| 1 | Result sizes | `--phase public-api --probe 34` and `--phase worker --probe 34` | element counts, or unknown; private frame bytes (worker phase) and protobuf message bytes (public phase); whether a list came back, and whether the worker rejected a result's encoding (its size is then unknown) | #245 (and #399) |
| 2 | Corrected bindings | `--phase public-api --probe 35 --probe 36 --probe 37` | setter and getter dispositions, MP codes, output retrieval | #402 (#220 and #221 are closed) |

Preflight and postflight use `--observe-processes`, a
[read-only process observation](#read-only-process-observation), and the
[state check](#running-the-state-check).

### Probes 34 to 37

All four are opt-in: they run only when `--probe` names them, and the default plan
never contains them. A step that needs a manual fixture the manifest omits is
recorded as `fixture-missing`: it is never sent, and it is never a pass.

| # | Question | Phase | Steps | Manual fixture |
| --- | --- | --- | --- | --- |
| 34 | How large are representative list results, measured where the response budget applies? | public and worker | `p34-bspline`; for each of 100, 500, 2,000, 10,000 and 20,000 points: `p34-points-N`, `c34-count-N`, `p34-list-N`; `p34-objects-harness`, `p34-objects-job`; `c34-count-job-group`, `p34-list-job-group`; `c34-count-job-cloud` | `result_size_point_group` (the job's large group), `result_size_cloud` (the job's cloud); the ladder needs none |
| 35 | Do the five callout text and notes setters, now `SetEditTextArg`, work through the generated client? | public | `c35-callouts-before`, `p35-text`, `p35-point`, `p35-point-comparison`, `p35-relationship`, `p35-vector`, `c35-callouts-after` | `callout_view` |
| 36 | Does the TCP uncertainty notes getter, now `GetEditTextArg`, return the notes? | public | `p36-notes` | `tcp_fixture` |
| 37 | Does the robot `Machine ID`, now `SetColInstIdArg`, reach Get Robot/Machine Parameter? | public | `p37-parameter` | `robot_machine` |

- **Probe 34's ladder.** The harness fits the B-spline `BSZ` through `GFIT`'s four
  corners and constructs each group `SZ<N>` with Construct Points N-Spaced on
  Curves, so the ladder needs no manual work. The worker response budget is 1 MiB
  ([#411](https://github.com/spatialanalyzer/briosa/pull/411)). At about 70 bytes
  of private frame per point name, a test pins against this build's encoders, 100
  to 10,000 points fit it and 20,000 do not; 2,000 is the first rung beyond the
  former 64 KiB frame limit. The protobuf message is roughly a third of the frame.
  So the ladder brackets the worker budget, but it does not establish a crossing of
  the published clients' 4 MiB receive limit: no rung's message can reach it. The
  rungs run in ascending order, so a stop loses only the larger ones.
- **What is measured.** In the worker phase the harness is the worker's host, and it
  counts the bytes of each frame it reads: that payload is the quantity the worker
  response budget bounds. In the public phase it measures the protobuf message the
  generated client received. When the worker cannot encode a result, it sends its
  bounded replacement: the existing completed `DataLoss` / `OutputRetrievalFailure`
  outcome, or an SDK call fault with that output withheld, with
  `worker-output-encoding-rejected`. The product gives that code both to a result
  over the budget and to a value it cannot encode at all (for example a non-finite
  number), so the record says `encoding_rejected` with `original_size: unknown`,
  never an overflow, and keeps the replacement frame's size apart.
- **Whether a list came back, and its element count.** Each size step's
  `list_result` says `delivered` (the step succeeded with its list), `rejected` (the
  worker rejected the result's encoding) or `unavailable` (no list came back, for
  example after an MP failure); the markdown table says the same. For a rejected or
  unavailable list: Worker: record the received replacement or error frame's bytes.
  Public RPC error: no result message was delivered; leave public message bytes blank.
  Trailer size was not measured. The element count comes from the list itself, or
  else from a successful count of the same group just before it (`c34-count-N`,
  `c34-count-job-group`), marked "from its count". Whenever neither a successful list
  nor a successful corresponding count supplies one, the element count is recorded as
  unknown. The two object lists have no count step, so a rejected or unavailable
  object list's element count is always unknown.
- **Clouds.** No operation returns cloud points as a list, so the job's cloud is
  counted only (`c34-count-job-cloud`). The ladder's bytes per element give the size a
  list of that many names would need, as an estimate labelled as such.
- **Probe 35.** A refused setter is `ArgumentRejected`. Any recorded MP code means
  every setter, including the text one, returned true. The vector callout names
  vector `P1` of `VG1`. If that is not a vector name in `VG1`, the MP fails after the
  setters, which still answers the question. At the checkpoint after each callout,
  answer with the dialog word and `lines-shown` or `lines-not-shown` for whether the
  callout shows the harness's two lines.
- **Probe 36.** All nine outputs retrieved (hypothesis `9 of 9`) means the notes
  getter worked. A refused getter after MP code `2` is `OutputRetrievalFailed`. The
  record keeps only the number of note lines.
- **Probe 37 and the other two robot routes.** Start and Stop Robot/Machine
  Interface carry the same `Machine ID` correction. Their generated RPCs exist, but
  the server's admission refuses both: they are exclusive workflows, which no server
  setting admits, so no request to them reaches the worker. The session records both
  as **not run: refused by admission policy (exclusive workflow)**. See decision D6.
- **Undefined values.** A failure kind, execution disposition, recovery guidance,
  execution state or gRPC status number that this build does not define is recorded
  as `withheld`. Only a disposition this build recognizes (`Completed` or
  `NotStarted`) establishes completion; any other leaves the step's completion
  unknown, so the run stops without replay.

### Read-only process observation

`Briosa.LicensedProbes --observe-processes --output-directory <new folder>
[--observe-seconds <0-1800>]` reads the process list (names, parents, start times,
sessions) every 500 ms until a complete snapshot shows no `SpatialAnalyzerSDK`,
`Briosa.Worker` or `Briosa.Server` process, or until the window ends (`0` takes one
snapshot). It connects to nothing, opens a process only to read a tracked one's
start time and session with a query-only handle, and has no code path that stops,
terminates or signals anything.

Each snapshot is **complete**, **incomplete** (the list ended early, or a tracked
process's start time could not be read) or **failed**. Only a complete snapshot can
show a process absent; the others are counted as gaps. Reading the list takes time,
so the observation records every snapshot, an empty, incomplete or failed one
included, with its `start_ms`, `end_ms` and `status` under `snapshots.bounds`. The
offsets are whole milliseconds from a monotonic clock, each start rounded down and
each end rounded up, so every recorded interval contains the true one; only
`started_at` and `completed_at` are wall-clock readings. Every bound is stated
conservatively, and none says a process was running at a particular instant: a
process listed by a snapshot was running at some moment at or after that snapshot's
start and no later than its end, and a process missing from a complete snapshot had
exited by that snapshot's end. So a process exited at or after its
`last_seen_snapshot_start_ms` (the start of the last snapshot that listed it) and no
later than its `first_absent_snapshot_end_ms` (the end of the first complete snapshot
without it); `first_seen_snapshot_end_ms` is the end of the first snapshot that
listed it, and `listed_in_first_snapshot` says whether the observation's first
snapshot listed it. A process that a complete snapshot missed and a later one listed
again is counted under `reappearances`. Each process is labelled the first time it is
seen (`sdk-1`, `worker-1`) with its role, its parent's role (`server`, `harness`,
`svchost` for a Windows service host, `other`, or `exited`) and its start time.
Process names are matched without case, as Windows matches them. The record keeps no
process id, path or argument.

The **residual** is every SDK, worker or server process listed in the final complete
snapshot; a listed process may have exited before that snapshot returned.
`spatial_analyzer_listed_in_final_snapshot` counts the SpatialAnalyzer processes that
snapshot listed. When the observation ended without a complete snapshot,
`residual_known` is false, that count is null, and postflight cannot pass on that
record. The command exits `0` only for a known, empty residual.

### Running the state check

`eng/Test-LicensedRunnerState.ps1` reports in one `Write-Host` JSON line and, when it
finds an issue, throws; PowerShell's display of that throw, or of an error record a
process query writes, can include a path. So in session 4 run it only through the
wrapper below, from the target directory, and only in **64-bit PowerShell 7**
(`pwsh`). In Windows PowerShell 5.1 the script cannot run (it reads `$IsWindows`
under strict mode), and the wrapper prints only
`State check (<phase>): failed (needs 64-bit PowerShell 7)`.

The wrapper keeps the streams apart. It accepts only the script's own `Write-Host`
report, parses it, and checks its fields, their types and the issue codes the script
can report; it prints JSON rebuilt from those checked values, never the text it
received. Any error record or exception makes the status `failed`, even after a valid
report. With no valid report it prints only the status line. The harness tests run
both blocks, as committed here, against the real script with its two process queries
mocked.

Preflight:

```powershell
& {
    $phase = 'Preflight'
    if ($PSVersionTable.PSVersion.Major -lt 7 -or -not [Environment]::Is64BitProcess) {
        "State check (${phase}): failed (needs 64-bit PowerShell 7)"
        return
    }

    # The streams stay apart: only the script's own Write-Host line can be a report, and any
    # error record or exception fails the check. Nothing the script printed is shown as it was.
    $hostLines = [System.Collections.Generic.List[string]]::new()
    $errors = 0
    try {
        & ./eng/Test-LicensedRunnerState.ps1 -Phase $phase *>&1 | ForEach-Object {
            if ($_ -is [System.Management.Automation.ErrorRecord]) { $errors++ }
            elseif ($_ -is [System.Management.Automation.InformationRecord] -and $_.Tags -contains 'PSHOST') { $hostLines.Add([string]$_.MessageData) }
        }
    }
    catch {
        $errors++
    }

    # The one report is parsed and checked; the JSON printed is rebuilt from the checked values.
    $report = $null
    try {
        $codes = 'WINDOWS_X64_REQUIRED', 'GITHUB_RUNNER_IDENTITY_INVALID', 'EXACT_SA_INSTANCE_COUNT_INVALID', 'RESIDUAL_BRIOSA_PROCESS', 'RESIDUAL_SDK_PROCESS'
        $fields = 'phase,success,exact_sa_instance_count,briosa_process_count,sdk_process_count,issue_codes'
        if ($hostLines.Count -eq 1) {
            $parsed = ConvertFrom-Json -InputObject $hostLines[0] -ErrorAction Stop
            $issues = @($parsed.issue_codes)
            $counts = @($parsed.exact_sa_instance_count, $parsed.briosa_process_count, $parsed.sdk_process_count)
            if ($parsed -is [System.Management.Automation.PSCustomObject] -and
                (@($parsed.PSObject.Properties.Name) -join ',') -ceq $fields -and
                $parsed.phase -ceq $phase.ToLowerInvariant() -and
                $parsed.success -is [bool] -and
                $parsed.issue_codes -is [array] -and
                @($counts | Where-Object { $_ -is [long] -and $_ -ge 0 }).Count -eq 3 -and
                @($issues | Where-Object { $_ -is [string] -and $codes -ccontains $_ }).Count -eq $issues.Count -and
                $parsed.success -eq ($issues.Count -eq 0)) {
                $report = [ordered]@{
                    phase = $phase.ToLowerInvariant()
                    success = [bool]$parsed.success
                    exact_sa_instance_count = [long]$counts[0]
                    briosa_process_count = [long]$counts[1]
                    sdk_process_count = [long]$counts[2]
                    issue_codes = [string[]]$issues
                }
            }
        }
    }
    catch {
        $report = $null
    }

    if ($null -ne $report) { ConvertTo-Json -InputObject $report -Compress }
    $status = if ($errors -eq 0 -and $null -ne $report -and $report.success) { 'passed' } else { 'failed' }
    "State check (${phase}): $status"
}
```

Postflight:

```powershell
& {
    $phase = 'Postflight'
    if ($PSVersionTable.PSVersion.Major -lt 7 -or -not [Environment]::Is64BitProcess) {
        "State check (${phase}): failed (needs 64-bit PowerShell 7)"
        return
    }

    # The streams stay apart: only the script's own Write-Host line can be a report, and any
    # error record or exception fails the check. Nothing the script printed is shown as it was.
    $hostLines = [System.Collections.Generic.List[string]]::new()
    $errors = 0
    try {
        & ./eng/Test-LicensedRunnerState.ps1 -Phase $phase *>&1 | ForEach-Object {
            if ($_ -is [System.Management.Automation.ErrorRecord]) { $errors++ }
            elseif ($_ -is [System.Management.Automation.InformationRecord] -and $_.Tags -contains 'PSHOST') { $hostLines.Add([string]$_.MessageData) }
        }
    }
    catch {
        $errors++
    }

    # The one report is parsed and checked; the JSON printed is rebuilt from the checked values.
    $report = $null
    try {
        $codes = 'WINDOWS_X64_REQUIRED', 'GITHUB_RUNNER_IDENTITY_INVALID', 'EXACT_SA_INSTANCE_COUNT_INVALID', 'RESIDUAL_BRIOSA_PROCESS', 'RESIDUAL_SDK_PROCESS'
        $fields = 'phase,success,exact_sa_instance_count,briosa_process_count,sdk_process_count,issue_codes'
        if ($hostLines.Count -eq 1) {
            $parsed = ConvertFrom-Json -InputObject $hostLines[0] -ErrorAction Stop
            $issues = @($parsed.issue_codes)
            $counts = @($parsed.exact_sa_instance_count, $parsed.briosa_process_count, $parsed.sdk_process_count)
            if ($parsed -is [System.Management.Automation.PSCustomObject] -and
                (@($parsed.PSObject.Properties.Name) -join ',') -ceq $fields -and
                $parsed.phase -ceq $phase.ToLowerInvariant() -and
                $parsed.success -is [bool] -and
                $parsed.issue_codes -is [array] -and
                @($counts | Where-Object { $_ -is [long] -and $_ -ge 0 }).Count -eq 3 -and
                @($issues | Where-Object { $_ -is [string] -and $codes -ccontains $_ }).Count -eq $issues.Count -and
                $parsed.success -eq ($issues.Count -eq 0)) {
                $report = [ordered]@{
                    phase = $phase.ToLowerInvariant()
                    success = [bool]$parsed.success
                    exact_sa_instance_count = [long]$counts[0]
                    briosa_process_count = [long]$counts[1]
                    sdk_process_count = [long]$counts[2]
                    issue_codes = [string[]]$issues
                }
            }
        }
    }
    catch {
        $report = $null
    }

    if ($null -ne $report) { ConvertTo-Json -InputObject $report -Compress }
    $status = if ($errors -eq 0 -and $null -ne $report -and $report.success) { 'passed' } else { 'failed' }
    "State check (${phase}): $status"
}
```

Keep the one or two lines the wrapper prints. After a `failed` status, take
`--observe-processes --observe-seconds 0` with a new output folder at once. The check
reports counts only, and its `briosa_process_count` combines servers and workers, so
nothing in it identifies a process to match on recheck; its `issue_codes` say why it
failed. Record the first of these that applies, and stop nothing:

1. **observation inconclusive**: the wrapper printed no JSON line, or the follow-up
   snapshot is incomplete or failed;
2. **absent when rechecked**: the wrapper printed a JSON line, and the follow-up
   snapshot is complete and lists no SDK, worker or server process;
3. otherwise **listed on recheck: `<labels>`**: only the labels the follow-up
   snapshot lists in a category the check counted (`sdk-*` for `sdk_process_count`;
   `server-*` and `worker-*` for `briosa_process_count`), without asserting that they
   are the processes the check counted. If a category the check counted has no label
   in the snapshot (for example the check counted an SDK process and the snapshot
   lists only a worker), record **observation inconclusive** instead.

What happens next is [F5](#fallback-rules-proposed): before a run, the run does not
start; in postflight, postflight goes on.

### Session 4 fixtures

The probe 1 to 4 fixtures are unchanged. Session 4 adds optional manifest keys;
leave out any fixture that does not exist, and its steps are recorded as not run.
Prepare them in the same disposable fixture job, never in `B277`.

| Key | Fixture | Used by |
| --- | --- | --- |
| `result_size_point_group` | `{ "collection", "name" }` of a representative large point group, proposed at least 20,000 points (for example from an imported ASCII point file) | `c34-count-job-group`, `p34-list-job-group` |
| `result_size_cloud` | `{ "collection", "name" }` of a representative scan cloud, proposed at least 1,000,000 points | `c34-count-job-cloud` |
| `callout_view` | `{ "collection", "name" }` of an existing callout view. The key served the retired probes 7 to 10 with the same shape; it now serves probe 35. | probe 35 |
| `tcp_fixture` | `{ "fixture": { "collection", "name" }, "measurements": [ { "collection", "group", "target" }, ... ], "tcp_in_working": [16 numbers, row by row] }`; `tcp_in_working` defaults to the identity | probe 36 |
| `robot_machine` | `{ "collection", "instrument_id", "parameter_name" }` of a robot in the job and one of its parameter names | probe 37 |

The values never appear in any output. The dry run with `--fixtures` lists each
missing key as `FIXTURE MISSING`.

### Before the session (once per target)

1. Build the package and the harness from the reviewed merge commit, as for the
   third session, with the label `0.10.1-probe-s4`. Record the merge SHA and the
   package's SHA-256 in the evidence. Pass `--harness-revision <sha>` to every
   harness command.
2. Write the fixture manifest, then check it with the dry runs of exactly the two
   selections the runs use. Each must exit `0` and print no `FIXTURE MISSING` line
   that you did not expect:

   ```powershell
   & $probe --phase public-api --dry-run --fixtures <manifest> --probe 34 --probe 35 --probe 36 --probe 37
   & $probe --phase worker --dry-run --fixtures <manifest> --probe 34
   ```

3. Confirm on #402 that every **Proposed** rule and decision in this section is
   agreed, including the maintainer's exclusive-use reservation (D2) and whether
   the maintainer accepts R1's setup risk (D12). Agree the go-ahead for each run
   separately.

**Clean state (checked, never made).** Every run below starts only when the
operator has checked all of these, and none is produced by closing or terminating a
process:

- the maintainer's exclusive-use reservation (D2) covers the session;
- the run's authorization was given after the maintainer saw every earlier run's
  record, and every residual an earlier run left is recorded and resolved by the
  maintainer's decision between runs, or recorded as unresolved with the
  maintainer's agreement, between runs, to go on;
- no license prompt is open, and any license prompt that appeared earlier in the
  session has been resolved by the maintainer between runs;
- the [state check](#running-the-state-check) with `-Phase Preflight` prints
  `State check (Preflight): passed`;
- `--observe-processes --observe-seconds 0` with a new output folder ends with a
  complete snapshot, `spatial_analyzer_listed_in_final_snapshot` `1` and
  `residual: none`: at that
  moment no known Briosa or SDK process runs (the run's own server is not started
  yet);
- that one SA is of this target, started normally, with the fixture job copied
  over from the pristine copy, and no SA job was ever saved.

A process that breaks the clean state is a residual (D4): the run does not start,
there is no postflight or cleanup, and the process is recorded, not closed to make the
state clean (F5).

### Run order and authorization points

**Proposed:** SA 2026.1.0529.7 first, then SA 2024.1.0508.5 (decision D1). Each row is one
authorization point (A1, A2): the maintainer's go-ahead for that row, given between
runs. If the maintainer does not accept R1's setup risk (D12), R1 is not run and only
R2 is authorized.

| Run | What | Server started with | Expected | Abandon after |
| --- | --- | --- | --- | --- |
| A1 R1 | `--phase public-api --probe 34 --probe 35 --probe 36 --probe 37` | the standard arguments, the public-phase dry run's admission and `InteractionMode` arguments, and `--Briosa:Worker:ExecutionWatchdogTimeout=00:02:00`, as in session 3; harness `--step-timeout-seconds 150` | 15 to 25 min | 45 min |
| A2 R2 | `--phase worker --probe 34` | no server | 5 to 10 min | 30 min |

"Standard arguments" are those of [Phase 1](#phase-1-public-api), step 3:
`--Briosa:Desktop:Mode=Disabled`, the loopback port, and the activated-SDK
attestation pair. Use the connected-SA pair only when allowing fallback.
References are predefined evidence aliases (see
[Licensed session](#licensed-session-only-after-the-session-time-go-ahead)). R1 and
R2 follow Phase 1 and Phase 2 with the session 4 selection, with two differences:
each starts from the clean state above instead of Phase 1's step 1, and each ends
with [Session 4 postflight](#session-4-postflight) instead of Phase 1's step 6, so no
generic `stop-sdk` is run. Phase 1's and Phase 2's step 2 is the
[state check](#running-the-state-check) wrapper with `-Phase Preflight`. R1 runs
Phase 1's step 3 (it starts the server) and step 4 (`external-connect`, which starts
and connects the SDK) as usual; a license prompt during step 4 has its own branch in
[License prompt first](#license-prompt-first).

R1's harness command (Phase 1's step 5):

```powershell
& $probe --phase public-api --confirm-licensed-sa2026 `
  --probe 34 --probe 35 --probe 36 --probe 37 `
  --fixtures <manifest> `
  --output-directory <new folder for R1> `
  --address http://127.0.0.1:50051 --harness-revision <sha> `
  --step-timeout-seconds 150
```

R2's harness command (Phase 2's step 3):

```powershell
& $probe --phase worker --confirm-licensed-sa2026 `
  --probe 34 `
  --fixtures <manifest> `
  --output-directory <new folder for R2> `
  --worker-path <extracted package>\Briosa.Worker.exe `
  --harness-revision <sha>
```

Neither plan changes SA Interaction Mode, so neither command takes
`--restore-sa-interaction-mode`. After every run, follow
[Session 4 postflight](#session-4-postflight) before the next run's preflight.

### License prompt first

If SpatialAnalyzer shows a license prompt at any time, this rule comes before every
other instruction in this section, including the abandon rule, the fallback rules
and postflight:

1. Do not dismiss the prompt, and copy nothing from it.
2. **During R1's Phase 1 step 4** (`Briosa.LifecycleClient --scenario
   external-connect`): leave the prompt open. Start no probe run and no cleanup
   command: no `stop-sdk`, no stop of the server. Do not press Ctrl+C in the lifecycle
   client's window: let the client end at its own bound (`--timeout-seconds 90`, so
   about 90 s after it started). Then take read-only observations only
   (`--observe-processes --observe-seconds 0` with a new output folder), and go to the
   license exception of [Session 4 postflight](#session-4-postflight). R1's probes
   are recorded as not run (license prompt). Plainly, what can still happen without
   anyone acting: Start or Connect may still run after the prompt appears, and
   in the session 4 build a successful `ConnectEx` can be followed by one
   `Get Working Directory` readiness read. A fault, or a stage that reaches its own timeout (for example a hanging
   `ConnectEx` at the default 10 s worker startup timeout, or the readiness read at its
   default 30 s), can make the server terminate its worker and that worker's process
   tree immediately, not only after 60 s: 60 s is the default total allowance from
   Connect to its typed outcome, cleanup included, not a grace period. The server,
   which this branch leaves running, keeps supervising its worker and may retire it
   later, after the client has exited. The operator cannot prevent this without
   changing the lifecycle client; the maintainer accepts it by authorizing R1 (D12).
3. **During a harness run** (`--phase`): at a checkpoint, answer
   `license-prompt-abort`; at any other time, including during probe 34, which has
   no checkpoints, create the signal file `checkpoints\license-prompt-abort.signal`
   inside that run's `--output-directory` folder with this command, `<output-directory>`
   replaced by that folder. It creates the empty file and prints one fixed line, never
   a path:

   ```powershell
   & {
       $signal = '<output-directory>\checkpoints\license-prompt-abort.signal'
       try {
           if (-not (Test-Path -LiteralPath $signal -PathType Leaf)) {
               $null = New-Item -ItemType File -Path $signal -ErrorAction Stop
           }
           'License signal: created.'
       }
       catch {
           'License signal: not confirmed.'
       }
   }
   ```

   The harness prints this location when it starts and creates the folder. Only the
   file's existence is read. Start nothing else. If the command prints
   `License signal: not confirmed.`, the signal is not confirmed: leave the prompt
   open, start nothing else, and take read-only observations only.
4. **At any other time**, including postflight: start nothing, and take read-only
   observations only.
5. Follow the license exception of [Session 4 postflight](#session-4-postflight).

**What the signal does, and what it cannot do.** The cutoff is the harness's next
check of the one latched signal, not the instant the file is created. The harness
checks it before it starts its transport, immediately before it launches the worker,
before each public call, after each frame to the worker is serialized and
immediately before its first byte is written to the pipe, immediately before any
fallback termination of its worker, and when it is disposed. An action whose check
had already passed can still occur. The harness also polls during startup and
while a step is pending. Once it detects either signal, it waits at most 30
seconds for pending work, subject to any earlier timeout. It keeps a reply
that arrives in time. Otherwise the step has unknown completion, recorded as
`license-prompt-while-pending` or `operator-stop-while-pending`. The server
can still finish the call or retire its worker. The harness itself sends,
launches and terminates nothing further. For a license prompt the
run's record names `license-prompt-operator-abort` as its stop reason, keeping any
reason it took precedence over (for example an unknown outcome still being handled,
or a Ctrl+C) as `superseded_stop_reason`.

Two product behaviours then end a worker the harness left: when the harness
disposes its transport it closes its end of the control pipe, and the product's
worker host treats a closed pipe as the end of its work, exiting with code 3 and
disposing its SDK connection while its parent is still alive (observed in review
with the production worker host and a fake SDK); and the worker's parent monitor
ends it when the harness exits. So postflight observes what is actually left
instead of assuming it.

### Operator answers in session 4

Checkpoint answers are a closed vocabulary; nothing else is accepted, so no dialog
text, name, path, process id or license text can reach a record (see
[Operator checkpoints](#operator-checkpoints)). Never copy text from a dialog into a
checkpoint, the session notes or the evidence. A license prompt is answered
`license-prompt-abort` (see [License prompt first](#license-prompt-first)).

### Abandon rule (proposed)

Unless the license rule applies: when a run's "Abandon after" time passes, stop the
harness with Ctrl+C. It then sends nothing more on that run's token. The interrupted
step is recorded with its outcome unknown and is never replayed; in the worker phase
the harness then ends the worker it launched, that process only; and it writes its
records. Then follow [Session 4 postflight](#session-4-postflight), which never
closes a residual to recover, and record the run as abandoned; F1 applies. Never
extend a time box during the run.

### Fallback rules (proposed)

Each rule is decided before the session, so no timed step waits on a question. The
[license rule](#license-prompt-first) comes before all of them.

| # | Situation | Rule |
| --- | --- | --- |
| F1 | A probe run (R1, R2) stops, for any reason | The run is over. Its remaining probes are recorded as not run, and nothing from it is run again under the same authorization. Follow [Session 4 postflight](#session-4-postflight), then go on to the next authorization point. A later run of any of its probes needs a fresh maintainer authorization, a resolved license state, and a clean preflight; the maintainer decides then, with the stopped run's record, whether a shared step with unknown completion may be sent again. |
| F2 | A probe 34 to 37 **probe** step ends with a determinate failure (an MP failure, a refused setter, a failed getter) | Nothing to do: that outcome is the answer, and the run continues. A **count check** (`c34-*`, `c35-*`) accepts only success or an MP failure, so a refused setter or a failed getter there stops the run as an unexpected disposition, which is recorded; F1 then applies. |
| F3 | A dialog opens during a probe 34 to 37 step | Dismiss it at once with OK, so that no quick budget expires, and answer `dialog-dismissed` at the step's checkpoint (probes 35 to 37), or note the step id in the session notes (probe 34). Never record the dialog's text. A license prompt is never dismissed: [License prompt first](#license-prompt-first) applies. |
| F4 | A manual fixture is missing | Do not create it during the session. The harness records the steps as `fixture-missing`. |
| F5 | A state check fails, or a process observation does not show the clean state (in preflight) or ends with a residual or with `residual_known` false (in postflight) | **In preflight** (the run has not started): take the read-only follow-up and record it as [Running the state check](#running-the-state-check) says; do not start the run, do not enter [Session 4 postflight](#session-4-postflight) or any cleanup, and return to the maintainer, who decides between runs. **In postflight** (only after a run that started): record it the same way, stop nothing, and go on with postflight. |
| F6 | An operator checkpoint is not answered within 300 s, or its request file cannot be written | The harness stops, as it does today, and keeps the step's own outcome in the record; F1 applies. |
| F7 | SA crashes or hangs | Stop this target's session at that point and record what ran. The other target starts only at its own authorization point, after the maintainer has seen the record. |

### Session 4 postflight

Postflight follows only a run that started: R1 from its Phase 1 step 3 (the server
start) on, R2 from its harness command on. A failed preflight has no postflight (F5).

**License exception, first.** If a license prompt was reported or appears during
postflight, leave SA, the server, and workers untouched. Take read-only observations
(`--observe-processes`), record unresolved processes, and defer closing or
restarting SA to the maintainer between runs. Nothing below applies until the
maintainer has decided.

Never run a generic `Briosa.LifecycleClient ... --scenario stop-sdk` in session 4: it
stops whatever generation the server reports. Otherwise, after each run:

1. **Stop the server this run started, and nothing else.** This is the only step
   that asks the operator to stop a Briosa server, and only after R1: press Ctrl+C in
   R1's own server console window (the server Phase 1's step 3 started), and in no
   other window. The server's own shutdown stops its worker and the SDK generation that
   Phase 1's step 4 started. After R2 there is no server to stop: the harness hosted
   its worker and ended it, or after a license prompt left it (see
   [License prompt first](#license-prompt-first)). Step 3 exits SpatialAnalyzer; it
   stops no Briosa server.
2. Run the [state check](#running-the-state-check) with `-Phase Postflight` while SA
   is still open, and keep its two lines. After a `failed` status, record the
   follow-up snapshot as that section says, stop nothing, and go on to step 3.
3. Close SA without saving (File > Exit > No).
4. Run `--observe-processes --observe-seconds 300` (proposed) with a new output
   folder. It needs no server and no SA. It stops as soon as a complete snapshot
   shows no SDK, worker or server process, and otherwise lists what is left as
   residual.
5. **A residual is unresolved** (decision D4). The session never stops one; whether a
   residual is stopped is the maintainer's decision between runs, and if it is, the
   evidence records its label, the time and that decision.
6. The next run starts only from the [clean state](#before-the-session-once-per-target),
   which the operator checks and never produces by closing a Briosa or SDK process.

Postflight passes when the observation record ends with a complete snapshot and says
`residual: none`. A record whose final snapshot is incomplete or failed cannot pass
postflight; run the observation again. Every unresolved residual, and every process
stopped by the maintainer's decision, is listed in the evidence.

### Recording and posting

Each command writes a JSON record and a markdown draft into its own output folder:
`probe-277-<phase>-2026.1.0529.7.*` (schema 6) and `process-observation-2026.1.0529.7.*`
(schema 3). None holds a returned value, a path, a process id, license data, or free
text: checkpoint answers are a closed vocabulary, and any diagnostic code, version,
revision, field name or enum value from the server, the worker or a log that is not
on the reviewed list, in its strict shape, or defined by this build is recorded as
`withheld`. A folder or file that cannot be written ends a command with a fixed
message that names no path, and any other unexpected failure prints one fixed line
with the exception's type name only. The raw records stay with the operator. Commit
one reviewed summary, filled in from
[the session 4 evidence template](evidence/probe-session-4-template.md), as
`evidence/probe-session-4-2026.1.0529.7-<date>.md`.

Post afterwards, per target, each observation stated as this target's own:

- **#245:** probe 34's table (elements or unknown, received frame bytes, protobuf
  bytes, delivered, rejected or unavailable) for both phases, the bytes per element
  per list kind, the job's representative counts, and which rungs the worker
  rejected.
- **#402:** probes 35 to 37 per target, Start and Stop Robot/Machine Interface as
  not run (refused by admission: exclusive workflow), and the tutorials as not run in
  session 4 (D9).
- **#252:** only what postflight observed, read-only: which SDK or Briosa processes
  snapshots still listed after SA closed, with their last-listed and first-absent
  snapshot bounds. The ownership scenarios are in
  https://github.com/spatialanalyzer/briosa/pull/428.

### Decisions for the maintainer (proposed until agreed)

| # | Decision | Recommendation |
| --- | --- | --- |
| D1 | Order of targets | SA 2026 first, then SA 2024; each target's session is complete before the other starts. |
| D2 | Exclusive use of the machine | A maintainer reservation, confirmed before authorizing the session and recorded in the evidence: no other client uses a Briosa worker, a loopback Briosa server or SpatialAnalyzer on the machine while the session lasts. The preflight process check only shows that no known Briosa or SDK process runs at that moment. |
| D3 | Time boxes | As in the run table; the abandon rule applies. |
| D4 | Residual SDK or Briosa processes | Recorded as unresolved, by observation only. The session never stops one; whether one is stopped is the maintainer's decision between runs, recorded with its label and time. |
| D5 | Which manual fixtures to prepare | A large point group (20,000 or more points), a scan cloud (1,000,000 or more points) and a callout view on each target. A TCP fixture and a robot only if the maintainer can prepare them; otherwise probes 36 and 37 are not run. |
| D6 | Start and Stop Robot/Machine Interface | Record them as not run: their generated RPCs exist, but the server's admission refuses them (exclusive workflow). No worker-phase bypass in this session. |
| D7 | The ladder | 100, 500, 2,000, 10,000 and 20,000 points (32,600 points created in `B277`). |
| D8 | The response budget under test | Settled: the 1 MiB worker response budget from #411 is on `main` and is what the session measures. |
| D9 | The tutorials | Not run in session 4. Each language example starts its own Briosa server, and this session has no residual check between programs, no empty-job preflight, and no timeout or license-prompt rule for a running example. |
| D10 | The probe build | `0.10.1-probe-s4` from this pull request's merge commit. |
| D11 | Who operates | As in session 3: Claude through computer use while the maintainer watches, never asking a question or making a judgement while a step's clock runs; every timed action is one of the agreed rules. This is not itself permission to operate a desktop: each run still needs its own go-ahead, as AGENTS.md requires. |
| D12 | A license prompt during R1's setup | Accepted by authorizing R1. If a license prompt appears during Phase 1's step 4, the lifecycle client is left to end at its own bound. Start or Connect may still run, and in the session 4 build a successful `ConnectEx` can be followed by one `Get Working Directory` readiness read. A fault or a stage timeout can make the server terminate its worker and that worker's process tree immediately, not only after 60 s: 60 s is the default total allowance from Connect to its outcome, not a grace period. The server, left running, keeps supervising its worker and may retire it later (see [License prompt first](#license-prompt-first)). If the maintainer does not accept this, R1 is not run and only R2 is: that leaves probe 34's worker phase (element counts and private frame bytes), and records probe 34's public phase (protobuf message bytes) and probes 35 to 37 as not run. |

## Licensed session 5 (#546)

[#546](https://github.com/spatialanalyzer/briosa/issues/546) prepares probes 38 to
50. Each asks how SpatialAnalyzer reacts to what a shipped mapping sends. The
question is SpatialAnalyzer's reaction, not whether the mapping is as described:
every public step is the shipped sequence for its request, and every worker step
starts from that sequence.

**Status: ran on 2026-12-11 with partial coverage.** The session 5 entry under
[Recorded sessions](#recorded-sessions) links to the record, which gives the harness
revisions, settings, departures and unrun cases. The instructions below describe
the current plan. Nothing in this section may run against a licensed
SpatialAnalyzer until the maintainer authorizes a session, and again at each
authorization point below (AGENTS.md validation level 5). Every rule marked
**Proposed** is a recommendation until the maintainer agrees to it on #546; change
it to **Agreed** with the date before the session starts.

Probe 50 is not prepared on either target; see
[Not prepared in session 5](#not-prepared-in-session-5).

This target is observed on its own. Nothing recorded on SA `2024.1.0508.5` applies here,
and nothing recorded here applies there.

### Session 5 probes

All are opt-in: they run only when `--probe` names them, and the default plan never
contains them. A probe's new objects are created in `B277` by its own probe steps,
so the default plan's setup is unchanged. The one exception is the projection
surface of probes 38 and 46: when the manifest's `projection_surface` has `construct`
true, two setup steps make it in the fixture job (see
[Session 5 fixtures](#session-5-fixtures)), and a plan holds them only when it
selects probe 38 or 46. Without `construct`, or with it false, the key names a
surface that already exists, and no step makes it. A step whose manual fixture
the manifest omits is recorded as `fixture-missing`: it is never sent, and it is
never a pass.
The harness compares returned values in memory and records only the resulting flag
or count. It never records a value, a name from the job, or a path.

| # | Question | Phase | Steps | Manual fixture | Records |
| --- | --- | --- | --- | --- | --- |
| 38 | Does the left-handed copy reverse Y with `Y Axis`? Does the parallel projection move along Y with `+Y Axis`? | public | `p38-frame`, `p38-copy-y`, `c38-frame`, `c38-copy`; with the surface: `p38-active-collection`, `p38-project-y`, `c38-project-names`, `c38-project-point`, preceded by the setup steps `s-plane-PS38` and `s-surface-S38` when the harness makes the surface | `projection_surface`, which names an existing surface, or with `construct` true the surface the harness makes (projection steps only) | MP codes; `reversed_axis` (`x`, `y`, `z`, `none`, `other` or `ambiguous`) and `origin_unchanged`; `match_count`, `source_name_kept` and `moved_along` |
| 39 | Does Generate General Mesh work with the sizes omitted and with explicit 0.05 and 0.25? Both requests now send those defaults. Server 0.13.0 sent zeros for omitted sizes. A new zero comparison requires explicit zeros. | public | `p39-grid`, `p39-cloud`, `c39-cloud`, `p39-sizes-absent`, `c39-sizes-absent`, `p39-sizes-given`, `c39-sizes-given` | none | MP code per step; the mesh count (`match_count`) |
| 40 | Does Generate General Mesh read or write the JSON file it names? | public | `p40-grid`, `p40-cloud`, `c40-cloud`, `p40-file-absent`, `p40-file-existing` | none | MP code; `json_file_exists_after` and `json_file_created_or_changed` |
| 41 | The ZXZ and ZYZ decompositions read both Rz angles through one getter label. Do the two outputs differ? | public | `p41-zxz`, `p41-zyz` | none | per decomposition: `first_rz_matches`, `middle_matches`, `second_rz_matches`, `rz_outputs_equal`, `reconstructs_input`, `translation_zero` |
| 42 | Does the link parameters getter accept the letter case SA returns for `Active Joint Component`? | public; its own run | `p42-link-get` | `robot_link` | MP code and output retrieval, or `result-mapping-failed` |
| 43 | Get Last Instrument Index reads two outputs labelled `Instrument ID`. Which one holds what? | public | `c43-active-collection`, `p43-last-index` | `usmn_instruments` (existing) | `active_collection_matches_fixture`; `index_is_last`, `index_is_other`, `instrument_is_last`, `instrument_is_other`, `outputs_equal` |
| 44 | Does an empty list with the highlight flag false clear the highlights? | public; operator answers | `p44-objects-highlight`, `p44-objects-clear`, `p44-relationships-highlight`, `p44-relationships-clear` | none | MP code and disposition; exactly one of `highlight-shown` and `highlight-not-shown` |
| 45 | Is SA's own auto-vectors group prefix followed by a space? | public | `p45-relationship`, `c45-auto-vectors` | none | `match_count`, `prefix_then_space`, `prefix_then_name` |
| 46 | Does a skipped setter give the same result as its documented default given explicitly? | public | `p46-vg46a`, `p46-vg46b`, `p46-suffix-absent`, `p46-suffix-default`, `p46-line`; with the surface (existing, or made by the setup steps above): `p46-point-suffix-absent`, `c46-point-suffix-absent`, `p46-point-suffix-default`, `c46-point-suffix-default`; with the picture: `c46-callouts-before`, `p46-scale-absent`, `p46-scale-default`, `c46-callouts-after` | `projection_surface`, `picture_callout` | MP codes; `equals_skipped_setter_result`; callout counts |
| 47 | How does Set Relationship Associated Data treat a skipped list setter, a list with no items, or only some lists sent, on a geometry relationship? | worker | `p47-cloud`, `p47-relationship`, `c47-initial`; for each of the 15 cases: `p47-<case>`, `c47-<case>` | none | outcome kind; per list `<list>_count` and `<list>_match_control`; `variation_succeeded`; on a read-back whose outputs were not all retrieved, `<output>_unavailable_reason` for each output that was not |
| 48 | Extract Geometry from Point Clouds with the bounding points, the seed points or the geometry type skipped | worker | `p48-grid`, `p48-cloud`, `p48-seed`, `p48-shipped`, `c48-shipped`, `p48-omit-bounding`, `c48-omit-bounding`, `p48-omit-seed`, `c48-omit-seed`, `p48-omit-type`, `c48-omit-type` | none | outcome kind; the relationship count (`match_count`) |
| 49 | Does Generate Geometry Relationship Summary work when the list entry carries its item type instead of `Any`? | worker | `p49-geometry`, `p49-shipped`, `p49-relationship`; with the feature check: `p49-feature-shipped`, `p49-feature-typed` | `feature_check` (feature check steps only) | outcome kind, MP code and output retrieval |
| 50 | Does Delete Event work when the event is named with type `Any`? | not prepared | none | none | none |

- **Probe 38.** The harness frame `F38` has the identity transform. `p38-copy-y`
  now sends `Y Axis`. Session 5 used `+Y Axis` for the copy and the projection.
  The parallel projection still sends `+Y Axis`. The checks `c38-frame` and
  `c38-copy` read both working transforms, and the harness names the axis the copy
  reverses. It tries both layouts of the 16 values; if the two readings name
  different axes, it records `ambiguous` and does not choose. The projection request
  names no collection for its new group, so `p38-active-collection` first makes
  `B277` the active collection. That step must succeed with MP code 2; anything else
  stops the run, and the projection is never sent. `B277` stays active for the rest
  of the run, and every later step names `B277` explicitly. Probe 43 reads the
  active collection, so it runs before this step. `p38-project-y` projects `G1::P5` (50, 50, 20)
  along Y onto the projection surface into group `P38PROJ`. `c38-project-point` reads
  `P38PROJ::P5`, which assumes that SA keeps the source point's name;
  `c38-project-names` records whether it did. This probe runs only the parallel
  projection. The radial operation needs separate evidence.
- **The projection surface (probes 38 and 46).** When the manifest's
  `projection_surface` has `construct` true, the harness makes the surface; nobody
  prepares it by hand. `s-plane-PS38` constructs a plane centered at (50, 200, 0)
  with normal +Y and 400 on a side, in the collection the manifest gives, named after
  the manifest's name followed by ` plane`. `s-surface-S38` then converts that plane
  into a surface with the manifest's collection and name. Both are setup steps:
  anything but success stops the run, so no projection or intersection step names a
  surface that was not made. A plan holds them only when it selects probe 38 or 46,
  so P2 and the default plan never make the surface. When probe 38 is selected, they
  run between `c38-copy` and `p38-active-collection`. A `--probe 46` selection holds
  both of them and no probe 38 step: they run after the shared setup steps and
  before `p46-vg46a`. Without `construct`, or with it false, the manifest names a
  surface that already exists in the fixture job: neither step is planned, and the
  projection and intersection steps use that surface. Without `projection_surface`,
  neither step is planned and the steps that use the surface are recorded as not run.
- **Probes 39 and 40.** Each builds a 51 by 51 point grid over 1 by 1 on z = 0,
  0.02 apart (2,601 points, `G39` and `G40`), and its cloud. Both explicit sizes are
  larger than the spacing. Every mesh step sends `Use Scan Direction For Point Normal`
  false, because the harness cloud has no scan direction (**Proposed**, E8). The mesh
  count matches the mesh's name with any object type.
- **Probe 40's files.** Right before the first JSON step, the harness creates a new
  folder under the operator's temporary folder, named `briosa-probe-40-` followed by
  a random part. It refuses a folder that already exists. `p40-file-absent` names a
  file that does not exist. `p40-file-existing` names a file that the harness writes
  (`{}`) just before the step. The harness compares hashes in memory. If it cannot
  prepare a file, the step is not sent and the run stops with
  `json-file-not-prepared`. The folder's path is never printed or recorded.
- **Probe 41.** The decompositions take a transform, not a frame. The harness sends
  a transform with zero translation and the rotation Rz(20°) R(50°) Rz(75°), where R
  turns about X for ZXZ and about Y for ZYZ. The first and last angles differ, so
  equal Rz outputs mean that one value was read twice. `reconstructs_input` says
  whether the returned angles rebuild the rotation as sent, transposed, or in radians.
- **Probe 42.** Only the getter is prepared; see
  [Not prepared in session 5](#not-prepared-in-session-5). The shipped getter takes a
  machine id and a link name, so it uses the new key `robot_link`, not
  `robot_machine`. The shipped parser of `Active Joint Component` accepts upper case
  only. If SA returns another case, the server reports `result-mapping-failed` with
  a completed disposition. The harness records that as an unknown outcome, and the
  run stops. That is an answer, and `p42-link-get` is its run's only probe step, so
  nothing else is lost. The harness refuses a selection that names probe 42 with any
  other probe, before anything starts, with exit code 2.
- **Probe 43.** The harness expects the manifest instrument with the higher
  `instrument_id` to be the job's last added instrument (**Proposed**, E6). If it is
  not, `index_is_last` and `index_is_other` can both be false, and the record shows
  that. Get Last Instrument Index reads the active collection, so
  `c43-active-collection` first compares the active collection's name in memory
  with the manifest instruments' collection and records
  `active_collection_matches_fixture`. Unless that check succeeds with `true`, the
  instrument comparison is inconclusive. When `p43-last-index` then returns both
  outputs, it records `fixture_comparison` = `inconclusive` and `outputs_equal`
  only, and none of its hypotheses is evaluated. When `p43-last-index` itself
  fails, it records no observations and no such marker, and the record lists both
  hypotheses as not matched, as it does for any failed step. That is not an answer.
  Read a probe 43 hypothesis as an answer only when the check recorded `true` and
  `p43-last-index` succeeded with both outputs. Probe 43 runs first in P1, before
  probe 38 changes the active collection, and the plan refuses it after any step
  that does.
- **Probe 44.** No shipped getter reads highlight state. Every probe 44 step is a
  checkpoint. The operator answers `none`, `dialog-seen` or `dialog-dismissed` as at
  any checkpoint, followed by exactly one of `highlight-shown` and
  `highlight-not-shown` for the harness object: plane `PA` for Highlight Objects, relationship `R1` for Highlight
  Relationships. For example: `none highlight-shown`. An answer with neither word or
  both is refused like any other refused answer, and the harness keeps waiting;
  `license-prompt-abort` alone stays valid. Highlight Point takes no list and is not
  part of the probe. The two clear steps send the request that clears all
  highlights: an empty list with the flag false. In session 5 that request called
  the list setter with no items, and both clear steps were rejected before they
  started ([record](evidence/probe-session-5-2026.1.0529.7-2026-12-11.md)). Since
  [#555](https://github.com/spatialanalyzer/briosa/issues/555) the request skips the
  list setter, so the two clear steps send the flag alone.
- **Probe 45.** `p45-relationship` relates `G1` to `G3` in `R45` with its
  auto-vectors group updated, so SA creates the group and names it. It must succeed
  with MP code 2; anything else stops the run, so the prefix is classified only
  after the group was made. `c45-auto-vectors` selects the vector groups in `B277`,
  which the session proved new, whose name contains `R45`, and compares each name
  with `Auto Vectors:` in memory. Only a successful list return has a count. On this
  target, a wildcard selection that matched nothing has returned MP code 3 with no
  list, so if SA puts the group in another collection, the record has no count and
  the spacing question stays undetermined. At the time of session 5, the Set
  operation defaulted to `"Auto Vectors:"`. It now sends `"Auto Vectors: "` with
  one trailing space when `non_geom_rel_vg_default_prefix` is omitted.
  The plan refuses any step that sets the prefix before probe 45, and no session 5
  step sets it. An earlier change in the same SA instance would change the answer,
  so P1 starts from a fresh SA, as the clean state requires.
- **Probe 46.** `VG46A` and `VG46B` are built from `R1`. The suffix comparison
  removes each source vector group's name from the start of the new group names. The
  intersection steps use line `L46` through `G1::P1` and `G1::P3`; its axis meets the
  projection surface. The documented defaults are an empty suffix for both suffix inputs
  and 100 percent for the picture scale. No shipped getter reads a callout's scale,
  so the picture steps record MP codes and callout counts only. The two picture
  steps and the two callout counts are checkpoints, answered as any other.
- **Probe 47.** Set Relationship Associated Data acts on geometry relationships, so
  `p47-relationship` makes `R47`, a plane fit of `G1` (Make Geometry Fit Only
  Relationship); `R1` is a points-to-points relationship. `p47-cloud` first makes
  `C47`, the cloud the cases name. Both must succeed with MP code 2; anything else
  stops the run before any case names an object that was not made. `c47-initial`
  reads `R47`'s associations before anything is set. Each case then sends one Set
  step, `p47-<case>`, and reads the associations back with `c47-<case>`. For each
  retrieved list, the harness records its count and whether it matches the list
  in the shipped request (`<list>_match_control`). It compares the entries in
  memory and never records them. The `variation_succeeded` flag describes the
  preceding Set step. It is false for `c47-initial`, which has no preceding Set.
  The observed state alone cannot establish whether a change was rolled back.
  The run continues after a read-back ends in `MpFailed` or
  `OutputRetrievalFailed`. An `MpFailed` read-back has no counts or flags.
  Check the preceding Set step's own outcome. If an `OutputRetrievalFailed`
  read-back includes all five output states, it records `variation_succeeded`,
  the counts and comparisons for the lists retrieved and a reason for each
  unavailable output (see below). Any other read-back outcome, such as a rejected
  `Relationship Name` setter or unknown completion, stops the run. Whether SA
  accepts the shipped sequence on a geometry relationship is itself one of
  the questions. No case is a control that must succeed. The cases share
  `R47`, so each starts from what the cases before it left. They run in this order:
  - `shipped`: all four lists, the shipped sequence, with the ignore-empty flag true;
  - `omit-individual-points-ignore`, `empty-individual-points-ignore`,
    `omit-individual-points-keep` and `empty-individual-points-keep`, then the same
    four for `point-groups`: that one list setter skipped (`omit`) or sent with no
    items (`empty`), with the ignore-empty flag true (`ignore`) or false (`keep`);
    the other lists are sent as shipped;
  - `only-point-groups`, `only-individual-points`, `only-point-clouds`,
    `only-objects`, `only-point-groups-objects` and `only-point-groups-again`: only
    the named lists sent, every other list setter skipped in the same step, with the
    flag true. The last sends `Point Groups` alone again, after the case that sent
    `Point Groups` and `Objects`.

  The `only-*` cases and the empty `Individual Points` are probe 47's own
  variations; see the variation rules under [Design](#design).

  **Why a list was not retrieved.** A public Get reports a refused list getter
  and an undecodable list as `sdk-output-retrieval-failed`. A getter that throws
  produces `sdk-output-getter-faulted`. Read the MP result code separately.
  Codes 2 and 4 both allow output retrieval. The worker's private result
  distinguishes the causes. An `OutputRetrievalFailed` read-back records each as
  `<output>_unavailable_reason`, where `<output>` is `relationship_type`,
  `individual_points`, `point_groups`, `point_clouds` or `objects`. The value is one
  of five fixed words, never text from SA:

  | Reason | Meaning |
  |---|---|
  | `getter-refused` | The list getter returned false. |
  | `value-malformed` | The list getter returned true with a value the worker could not decode as that list. |
  | `sdk-call-faulted` | The getter threw. |
  | `encoding-rejected` | The worker read a value it could not send to the harness. |
  | `unspecified` | No more specific cause. A refused `Relationship Type` records this, because only list getters separate the first two causes. |

  A retrieved list without entries records `<list>_count` = `0`. When the
  worker withholds the output states the record has no counts or reasons.
  Use the worker built from the same revision as the harness. Worker protocol
  version 27 distinguished getter faults and encoding failures but could not
  distinguish a refused list getter from an undecodable list. Version 28
  rejects a version 27 peer before any step runs.

  These reasons have not been observed in a licensed session. This target's
  session 5 record was made before them and holds only per-output retrieval
  statuses, so it does not say which cause a failed list getter had. Neither
  `getter-refused` nor `value-malformed` shows by itself that a list has no entries,
  and Briosa keeps reporting both as a failed Get until a licensed observation
  settles it. To collect that observation, run the worker phase with `--probe 47`
  alone on a scratch job and read, for every `c47-<case>`, the reason of each list
  beside what the preceding `p47-<case>` sent. What that run cannot show:
  - whether a list that records a reason holds entries in SA. The harness has no
    other reader for the associations, so that needs an independent reading of the
    relationship in SA, at least after `c47-initial` and one `only-*` case;
  - what a `value-malformed` value was: no list at all, or a list with an entry the
    worker could not read;
  - `Point Clouds` or `Objects` skipped or sent empty beside the other lists, which
    no case does.
- **Probe 48.** A 51 by 51 grid on z = 0 over 100 by 100 (`G48`), its cloud `C48`,
  and a seed point `G48S::S1` at (50, 50, 0). The control extracts a plane into
  `R48C` with the bounding points `G1::P1`, `P2`, `P4` and `P3` and that seed. Each
  later step skips one setter and writes its own relationship (`R48B`, `R48S`,
  `R48G`), which its check counts.
- **Probe 49.** Generate Geometry Relationship Summary covers geometry
  relationships, and `R1` is a points-to-points relationship, so `p49-geometry`
  first makes `R49`, a plane fit of `G1`. It must succeed with MP code 2; anything
  else stops the run before a summary names it. `p49-shipped` and
  `p49-relationship` name `R49`; the feature check steps do not depend on it. This
  probe uses the one new variation kind: one list entry gets an
  item type in place of the shipped `Any`. Each step names its entry with no item
  type, which the shipped sequence sends as `Any`; a request that names the type
  sends that type instead. The plan accepts it only on Generate
  Geometry Relationship Summary's `Relationship Ref List`, for one entry, with the
  type Relationship or Feature Check. It is the step's one variation, and the dry run
  prints it as `entry 1 typed Relationship (shipped: Any)`. Each step writes its own
  summary table, named `B277 P49 ...`.

### Not prepared in session 5

| Item | Reason |
| --- | --- |
| Probe 50: Delete Event with the event named with type `Any` | No shipped operation creates an event with a name the harness chooses; SA names the events it creates. So no setup step can create the one event the destructive step may delete, and the proof the radial delete has (one disposable target created earlier in the same session, and an untouched sentinel) cannot be made. The harness refuses `--probe 50`. |
| Probe 42: set back the values just read, then read again | The request would have to be built from a result read during the run. The harness builds every request before the run starts. |
| Probe 46: whether the picture scale skipped equals 100 percent | No shipped getter reads a callout's scale. The steps still run and record MP codes and callout counts. |

### Session 5 fixtures

The fixtures of probes 1 to 4 and of session 4 are unchanged. Probe 43 uses the
existing `usmn_instruments`. Session 5 adds four optional manifest keys. Leave out
any key you do not give, and its steps are recorded as not run. Prepare the
fixtures in the same disposable fixture job, never in `B277`. The projection
surface can be the exception: with `construct` true the harness makes it, and its
key only names it.

| Key | Fixture | Used by |
| --- | --- | --- |
| `projection_surface` | `{ "collection", "name", "construct" }`. `construct` is optional and, when given, must be `true` or `false`; the harness refuses any other value when it reads the manifest. Without `construct`, or with `false`: an existing SA surface object (the harness names it with object type Surface) that lies in the plane y = 200 and covers at least x from -50 to 150 and z from -50 to 50, in the job's working coordinates; no step makes it. With `true`: the collection and name under which the harness makes the projection surface in the disposable fixture job: a plane in y = 200 with normal +Y, 400 on a side and centered at (50, 200, 0) in the job's working coordinates, named `<name> plane`, and the surface made from it, named `<name>`, both in that collection. Both names must be unused in the disposable fixture job. In either form the collection cannot be `B277`. | probe 38's projection steps and probe 46's intersection steps |
| `robot_link` | `{ "collection", "machine_id", "link_name" }` of a robot or machine model in the job and one of its links | probe 42 |
| `picture_callout` | `{ "view": { "collection", "name" }, "picture": { "collection", "name" } }` of an existing callout view and a picture in the job; the view may be the one `callout_view` names | probe 46's picture steps |
| `feature_check` | `{ "collection", "name" }` of a feature check in the job | probe 49's feature check steps |

With either form, the +Y line from `G1::P5` meets the surface at (50, 200, 20), and
the axis of `L46` meets it at (0, 200, 0). The harness makes the surface only with
`construct` true and only in a plan that selects probe 38 or 46, and the job is
never saved, so with `construct` true each P1 starts from a job without it. With the existing-surface form, the surface must be in the job before P1 starts. The session 5 runs use the
constructing form, `"construct": true` (E5). A manifest written before `construct`
existed, whose `projection_surface` names a surface the operator prepared, keeps
that meaning: no step makes anything under its name.

**Probe 43's fixture rule (Proposed, E6).** The USMN instrument with the higher
`instrument_id` is the last instrument added to the fixture job. A robot is an
instrument too, so add any robot before the two USMN instruments. Save the job with
the instruments' collection active: probe 43's getter reads the active collection.

The values never appear in any output. The dry run with `--fixtures` lists each
missing key as `FIXTURE MISSING`. The session 5 part of a manifest:

```json
{
  "projection_surface": { "collection": "B277M", "name": "Surface Y200", "construct": true },
  "robot_link": { "collection": "B277M", "machine_id": 2, "link_name": "Link 1" },
  "picture_callout": {
    "view": { "collection": "B277M", "name": "Callouts" },
    "picture": { "collection": "B277M", "name": "Picture 1" }
  },
  "feature_check": { "collection": "B277M", "name": "Check 1" }
}
```

### Before session 5 (once per target)

1. Build the package and the harness from the reviewed merge commit, as for session
   4, with the label in E2. Record the merge SHA and the package's SHA-256 in the
   evidence. Pass `--harness-revision <sha>` to every harness command.
2. Write the fixture manifest, then check it with the dry runs of exactly the three
   selections the runs use. Each must exit `0` and print no `FIXTURE MISSING` line
   that you did not expect. Check that the first public dry run shows the form you
   meant: with `projection_surface` and `construct` true, it lists the setup steps
   `s-plane-PS38` and `s-surface-S38`; without `construct`, or with it false, it
   lists neither. The probe 42 dry run never lists them:

   ```powershell
   & $probe --phase public-api --dry-run --fixtures <manifest> --probe 38 --probe 39 --probe 40 --probe 41 --probe 43 --probe 44 --probe 45 --probe 46
   & $probe --phase worker --dry-run --fixtures <manifest> --probe 47 --probe 48 --probe 49
   & $probe --phase public-api --dry-run --fixtures <manifest> --probe 42
   ```

3. Confirm on #546 that every **Proposed** rule and decision in this section is
   agreed. Agree the go-ahead for each run separately.

Every run starts from session 4's [clean state](#before-the-session-once-per-target),
which the operator checks and never produces by closing or terminating a process.

### Session 5 runs and authorization points

**Proposed:** SA 2026.1.0529.7 first, then SA 2024.1.0508.5 (E1). On each target the
runs go P1, W1, P2 (E3). Each row is one authorization point: the maintainer's
go-ahead for that run, given between runs. Probe 50 is not prepared, so no run
depends on a destructive step. P2 runs last because its one probe step can end in an
unknown outcome, which stops its run.

| Run | What | Server started with | Steps | Expected | Abandon after |
| --- | --- | --- | --- | --- | --- |
| P1 | `--phase public-api --probe 38 --probe 39 --probe 40 --probe 41 --probe 43 --probe 44 --probe 45 --probe 46` | the standard arguments, `--Briosa:Security:Operations:Profile=device`, `--Briosa:SpatialAnalyzer:InteractionMode=Unchanged` and `--Briosa:Worker:ExecutionWatchdogTimeout=00:02:00`; harness `--step-timeout-seconds 150` | 82 | 20 to 35 min | 60 min |
| W1 | `--phase worker --probe 47 --probe 48 --probe 49` | no server | 75 | 5 to 15 min | 30 min |
| P2 | `--phase public-api --probe 42` | as P1 | 38 | 5 to 10 min | 20 min |

The step counts are those of the dry runs with a manifest that gives every session 5
key, with `projection_surface` in the constructing form (`"construct": true`) that
the session 5 runs use. With `projection_surface` naming an existing surface (no
`construct`, or `false`), P1 has 2 fewer steps: the two setup steps are not planned.
Without `projection_surface`, P1 has 10 fewer steps: the two setup steps are not
planned, and the eight projection and intersection steps are recorded as not run.
W1 and P2 are the same in every form.

The two admission arguments are the ones the public dry runs print. "Standard
arguments" are those of [Phase 1](#phase-1-public-api), step 3, as in session 4.
P1 and P2 follow Phase 1, and W1 follows Phase 2, with the same two differences as
session 4's R1 and R2: each starts from the clean state instead of Phase 1's step 1,
and each ends with session 4's [postflight](#session-4-postflight) instead of Phase
1's step 6.

P1's harness command (Phase 1's step 5):

```powershell
& $probe --phase public-api --confirm-licensed-sa2026 `
  --probe 38 --probe 39 --probe 40 --probe 41 --probe 43 --probe 44 --probe 45 --probe 46 `
  --fixtures <manifest> `
  --output-directory <new folder for P1> `
  --address http://127.0.0.1:50051 --harness-revision <sha> `
  --step-timeout-seconds 150
```

W1's harness command (Phase 2's step 3):

```powershell
& $probe --phase worker --confirm-licensed-sa2026 `
  --probe 47 --probe 48 --probe 49 `
  --fixtures <manifest> `
  --output-directory <new folder for W1> `
  --worker-path <extracted package>\Briosa.Worker.exe `
  --harness-revision <sha>
```

P2's harness command (Phase 1's step 5):

```powershell
& $probe --phase public-api --confirm-licensed-sa2026 `
  --probe 42 `
  --fixtures <manifest> `
  --output-directory <new folder for P2> `
  --address http://127.0.0.1:50051 --harness-revision <sha> `
  --step-timeout-seconds 150
```

No plan changes SA Interaction Mode, so no command takes
`--restore-sa-interaction-mode`. After every run, follow session 4's
[postflight](#session-4-postflight) before the next run's preflight. After P1,
delete the folders named `briosa-probe-40-*` in the operator's temporary folder
without opening their files (**Proposed**, E7).

### Session 5 rules reused from session 4

**Proposed:** session 5 uses these session 4 rules as written, with P1 and P2 in
place of R1, W1 in place of R2, and #546 in place of #402:

- the exclusive-use reservation (D2) and the [clean state](#before-the-session-once-per-target);
- the [state check wrapper](#running-the-state-check) and the
  [read-only process observation](#read-only-process-observation);
- [License prompt first](#license-prompt-first): P1 and P2 take R1's branch during
  Phase 1's step 4, and the setup risk of D12 applies to them as it does to R1. In
  the build session 5 uses, the readiness read that can follow a successful
  `ConnectEx` is one `Make a System String` with `String Content` = `SA Version`,
  not session 4's `Get Working Directory`; the rest of what may still run is as
  that rule says;
- [Operator answers](#operator-answers-in-session-4), with probe 44's two words
  added: `highlight-shown` and `highlight-not-shown`. After a probe 44 step, the
  answer names exactly one of them, unless it is `license-prompt-abort`;
- the [abandon rule](#abandon-rule-proposed);
- the [fallback rules](#fallback-rules-proposed) F1 to F7. In F2, read "a probe 38 to
  49 probe step", and count checks `c38-*` to `c49-*`. F2 has exceptions in session
  5, the steps later steps rely on: `p38-active-collection`, `p45-relationship`,
  `p47-cloud`, `p47-relationship` and `p49-geometry` must succeed with MP code 2,
  `p48-shipped` must succeed, and `s-plane-PS38` and `s-surface-S38`, when planned,
  must succeed. Their failure is not an answer: it stops the run, which is recorded,
  and F1 applies. No probe 47 case is such a step. The probe 47 read-backs `c47-*` are a second exception to F2: one that ends in `MpFailed` or `OutputRetrievalFailed` is an answer and the run goes on, while a rejected setter or an unknown completion stops the run. In F3, the checkpoints are those
  of probes 42, 44 and 46;
- [postflight](#session-4-postflight): after P1 and P2, stop the server that run
  started, as after R1; after W1 there is no server to stop, as after R2.

### Session 5 recording and posting

Each run writes `probe-277-<phase>-2026.1.0529.7.*` into its own output folder. The JSON
record is schema 7: it adds the `replace-list-entry-item-type` variant kind with its
`entry_index` and `item_type`, and per step `json_file` (whether the harness wrote
the file before the step). A probe 47 step that skips several setters keeps the
`omit-argument` kind with the first skipped label as its `argument`; its `sequence`
names every skipped setter, and the Markdown summary lists them all. The rules of
session 4's [recording](#recording-and-posting) apply. Commit one reviewed summary, filled in from
[the session 5 evidence template](evidence/probe-session-5-template.md), as
`evidence/probe-session-5-2026.1.0529.7-<date>.md`, and post the per-probe results on
#546, each as this target's own observation.

### Session 5 decisions for the maintainer (proposed until agreed)

| # | Decision | Recommendation |
| --- | --- | --- |
| E1 | Order of targets | SA 2026 first, then SA 2024, as in session 4. Each target's session is complete before the other starts. |
| E2 | The probe build label | `0.13.0-probe-s5`, or the current release line with `-probe-s5`, from this pull request's merge commit. The records keep only a release version or a `-probe-s<n>` build. |
| E3 | Run order on each target | P1, W1, P2. |
| E4 | Time boxes and timeouts | As in the run table. The server watchdog of 2 minutes and the harness step timeout of 150 s are session 4's. |
| E5 | Which optional fixtures to prepare | Give `projection_surface` with `"construct": true` (the harness makes the surface; both names unused in the fixture job) and prepare `picture_callout` on both targets: they complete probes 38 and 46. `robot_link` if a robot model can be added. `feature_check` only if a feature check can be prepared. Steps without their fixture are recorded as not run. |
| E6 | Probe 43's fixture rule | The USMN instrument with the higher `instrument_id` is the last instrument added to the fixture job, and the job is saved with the instruments' collection active. |
| E7 | Probe 40's folder | Created by the harness under the operator's temporary folder; deleted by the operator after P1, without opening its files. |
| E8 | Mesh settings | `Use Scan Direction For Point Normal` false on every mesh step, and a grid spacing of 0.02. |
| E9 | Probe 50 | Not prepared. A later session needs a shipped way to create an event with a name the harness chooses, or an agreed different containment proof. |
| E10 | Probe 42's set-back step | Not prepared. Decide whether a later harness may build one request from a result it read in the same run. |
| E11 | Who operates | As in session 4 (D11). Each run still needs its own go-ahead. |

## Licensed session 6 (#573)

[#573](https://github.com/spatialanalyzer/briosa/issues/573) covers probes 51 to
57. Each collects what one open decision needs, starting from what session 5
recorded on this target:

| Probes | Decision | Session 5 on this target |
| --- | --- | --- |
| 51 | [#551](https://github.com/spatialanalyzer/briosa/issues/551): which axis name the left-handed frame copy and the radial projection need | the signed Y frame copy failed with MP code 3; the parallel projection with the signed Y choice worked; the radial projection was not probed |
| 52 | [#554](https://github.com/spatialanalyzer/briosa/issues/554): how the ZXZ and ZYZ decompositions can return their second Z rotation | both decompositions returned the first Rz again as the second |
| 53 | [#555](https://github.com/spatialanalyzer/briosa/issues/555): whether a clear with the list setter skipped clears the highlights | both clears with an empty list were rejected before they started, and the highlights stayed |
| 54, 55 | [#558](https://github.com/spatialanalyzer/briosa/issues/558): whether frame-set export and import can be limited to the eight frame layouts | not probed |
| 56 | [#556](https://github.com/spatialanalyzer/briosa/issues/556) and the initial associated-data read | the initial read returned a relationship type and one list. The reasons for the other three unavailable lists were not recorded. |
| 57 | [#543](https://github.com/spatialanalyzer/briosa/issues/543): whether the single-object runtime select returns the selected object with its own type, under a concrete filter and under the any-type filter | not probed. The failure #543 records was observed on SA `2024.1.0508.5` and is not an observation of this target |

The [13 December 2026 record](evidence/probe-session-6-2026.1.0529.7-2026-12-13.md) lists completed
checks, stops and approved changes to the plan on the tested build.
The procedures below describe how to run the checks.
Only the maintainer can authorize a licensed
session (AGENTS.md validation level 5). Record the date and scope of that
approval and the agreed rules in the evidence template. Items marked
**Proposed** apply only as agreed for this session. Before each run, check
that the approval covers its target, steps and operating rules. Keep every
checkpoint. Stop on a license prompt, a blocking dialog or a hang. Leave
elevation prompts to the maintainer.

This target is observed on its own. Nothing recorded on SA `2024.1.0508.5` applies here,
and nothing recorded here applies there.

**What counts as an answer.** Only a measurement that succeeded and can tell the
possible answers apart supports a conclusion. A step that was never sent, failed
or was rejected, or whose observation is missing, changed or inconclusive, answers
nothing: the record keeps what actually happened, and the question stays open. The
words that are never answers are listed under
[Not answered by session 6](#not-answered-by-session-6).

### Session 6 probes

All are opt-in: they run only when `--probe` names them, and the default plan never
contains them. Session 6 needs no manual fixture and no new manifest key: every
object and every file a probe uses is made by its own steps, in the harness
collection `B277` of the disposable fixture job and in a folder the harness creates.
The harness compares returned values and file content in memory and records only
the resulting flag, category or count. It never records a value, a name from the job, a path,
a file name, file content or a hash.

| # | Question | Phase | Steps | Manual fixture | Records |
| --- | --- | --- | --- | --- | --- |
| 51 | For X, Y and Z: does the left-handed frame copy work with the signed axis name, and with the unsigned name of the same axis? The same for the radial projection: does it work, and where does it put the point? One of the two names is the one the build ships and the other is the variation; see below. | worker | `p51-frame`, `c51-frame`; for `<a>` = `x`, `y`, `z`: `p51-copy-signed-<a>`, `c51-copy-signed-<a>`, `p51-copy-unsigned-<a>`, `c51-copy-unsigned-<a>`; the setup steps `s-plane-PS51` and `s-surface-S51`; `p51-active-collection`, `p51-parallel-y`, `c51-parallel-y`; for each `<a>`: `p51-radial-signed-<a>`, `c51-radial-signed-<a>`, `p51-radial-unsigned-<a>`, `c51-radial-unsigned-<a>`. In each pair the step that sends the shipped name runs first | none | which step of each pair is the shipped sequence (`variant.kind`); outcome kind and MP code of every copy and projection; `reversed_axis` and `origin_unchanged`; `projection` |
| 52 | Do the public angles rebuild the known rotation and its inverse? Do the matrix check and the first Z angle from the inverse agree? | public | for `<s>` = `zxz`, `zyz` and `<r>` = `first`, `second`: `p52-<s>-<r>`, `p52-<s>-<r>-inverse` | none | `angles_readable`, `second_rz_retrieval`, `convention`, `matrix_candidate`, `matrix_second_matches_sent`; `inverse_angles_rebuild_inverse`, `complement_candidate`, `complement_rule`, `complement_agrees_with_matrix`; and probe 41's flags |
| 53 | What does a highlight step with its list setter skipped and the flag false do: clear every highlight, clear only the items of the last list a call named, or nothing? For objects and for relationships. | worker; the operator reports | `p53-relationship`; for `<k>` = `objects`, `relationships`: `p53-<k>-highlight-first`, `p53-<k>-highlight-second`, `p53-<k>-omit-clear`, `p53-<k>-rehighlight`, `p53-<k>-named-clear-one`, `p53-<k>-empty-clear`, `p53-<k>-named-clear-all` | none | which of the two clears without names is the shipped sequence (`variant.kind`); outcome kind, MP code and disposition of every step; `operator_highlights_shown` (`0`, `1-first`, `1-second` or `2`); `highlights_before`; for a clearing step `clear_effect` and, when it is `not-evaluated`, `clear_not_evaluated_because` |
| 54 | Do frame-set export and import work with a frame layout, and with one layout that is not a frame layout, each reading only a file written in its own layout? | public; the operator answers | `p54-import-harness-frames`, `c54-harness-frames`, `c54-harness-frame-<i>` (`<i>` = `1`, `2`), `p54-export-frame-layout`, `p54-export-other-layout`, `p54-reimport-frame-layout`, `c54-reimport-frame-layout`, `c54-reimport-frame-layout-frame-<i>`, `p54-import-harness-other`, `c54-import-harness-other`, `c54-import-harness-other-frame-<i>`, `p54-reimport-other-layout`, `c54-reimport-other-layout`, `c54-reimport-other-layout-frame-<i>` | none | MP codes; `frame_count`; per file `data_file_exists_after`, `data_file_created_or_changed`, `data_file_content_lines`; per export `data_file_written_by_step`, `data_file_fields`, `data_file_positions`, `data_file_frame_names` and, for the other layout's export, `data_file_equals_control`; per frame read `frame_reading`, `frame_is`, `frame_position_known`, `frame_position`, `frame_rotation`, `frame_data` |
| 55 | Which of the 44 layouts export the frame set to a file, and which read their own export back as the same three frames? | public; its own run | `p55-import-harness-frames`, `c55-harness-frames`, `c55-harness-frame-<i>`; for each layout `<nn>` (`36` to `43`, then `01` to `35` and `44`): `p55-export-<nn>`, `p55-import-<nn>`, `c55-count-<nn>`, `c55-frame-<i>-<nn>` | none | as probe 54, per layout; `data_file_fields` only for layouts `36` and `01` |
| 56 | What does each getter report on the first read of a new plane fit? | worker, alone | `p56-plane`, `p56-read` | none | MP codes and one category per getter |
| 57 | Does the single-object runtime select return the harness plane the operator selected, with the plane's own type, when the filter is that type and when it is the any-type filter? | public, alone; the operator selects | `p57-select-concrete`, `p57-select-any` | none | outcome kind, MP code and disposition of each step; `selected_identity_matches`, `returned_type_matches` |

A read or an import that depends on what an earlier step made is sent only after
that step succeeded in the same run. An import of an exported file is sent only
when its export succeeded with MP code 2 and was seen to write the file, and only
while the file is still the one that observation saw: right before the import the
harness compares its presence, size and SHA-256 in memory. A frame is read only
after its frame set's count was three and, for a frame set a later import made,
only after both control reads returned the expected pair in order.
Otherwise the step is never sent and is recorded as `prerequisite-not-met`, which
is not a pass and not an answer to its own question. The dry run prints each rule
on its step, as `sent only after success of` or as
`sent only after <step> recorded <flag> = <value>`. A file that changed between
its export's observation and its import stops the run with
`data-file-changed-since-produced` before the import is sent.

The harness opens each import file for shared reading only. It checks the size
and hash on that handle, then holds it through the call and its observation so
the file cannot be written, deleted or replaced. For files it creates itself the
reference is the exact bytes it intended to write. If the file cannot be opened
this way, the import is withheld. If the file appears changed or unreadable
afterwards, the run stops before the count and frame reads. An unknown outcome
still requires recovery. Leave the files alone even after the harness exits,
until you have confirmed that no call is still pending.

An importer that needs exclusive access or opens the file for writing may be
unable to read it while this handle is open. The importer's sharing mode is
unknown. A failed import alone cannot distinguish a sharing conflict from a
format problem. Record that direction as inconclusive. The harness holds the
handle until the call ends. Do not retry the step.

- **Probe 51, the variation.** For each operation and axis there are two steps.
  `p51-…-signed-<a>` sends the axis argument as the signed name, with a plus sign;
  `p51-…-unsigned-<a>` sends the unsigned name of the same axis. Both go through the
  same setter with the same label. A step id names what the step sends, whatever
  the build ships, so the ids mean the same in every record.

  Which of the two is the shipped sequence depends on the build, separately for
  the frame copy and for the radial projection. The harness reads it from the
  command the shipped builder of its own revision makes, which is the package's
  revision (step 1 of [Before session 6](#before-session-6-once-per-target)), and
  never assumes it. The step that sends the shipped name is the shipped sequence,
  unchanged. It runs first and is the control. The other step is that sequence with
  one change, the axis name, and is the varied step. Its variation kind is
  `unsigned-axis-name` where the build ships the signed name, and `signed-axis-name`
  where the build ships the unsigned name. These are the two variation kinds
  session 6 adds. #551 records that the value catalog gives the unsigned names for
  these arguments, and the shipped worker has the encoder for each family. The
  pairing is made the same way for a later build that ships the other name for the
  frame copy or the projection: the control and the varied step change places, and
  nothing else in the plan changes.

  Tell the two apart in the dry run before the run, and write in the evidence which
  name the build shipped for each operation:

  - the shipped step's purpose ends in `(the shipped sequence)`, and its record has
    `variant.kind` `shipped`;
  - the varied step's purpose says which name the shipped sequence sends, and its
    axis setter line reads
    `unsigned axis name (shipped: the same axis with a plus sign)` or
    `signed axis name with a plus sign (shipped: the unsigned name of the same axis)`.

  The control's outcome does not hold the varied step back: both steps are sent,
  and each is followed by its own read only when it succeeded. The plan accepts
  either variation only on these two operations, only on their axis argument
  (`Axis to reverse` and `Axis`), only for a positive axis, only to the name the
  shipped sequence does not send, and only after the shipped step of the same
  operation and axis as its control. If a shipped sequence sends neither a positive
  signed name nor an unsigned name of the step's axis, no plan is built.
- **Probe 51, the frame copy.** `p51-frame` makes the harness frame `F51` with the
  identity transform, and `c51-frame` reads it. Both must succeed, or the run
  stops. For each axis the signed step makes `F51S<A>` and the unsigned step makes
  `F51U<A>` (`<A>` = `X`, `Y`, `Z`), so no step can find another step's copy. Each
  `c51-copy-*` reads its copy's working transform and names the axis it reverses
  relative to `F51`, as probe 38 did: `x`, `y`, `z`, `none`, `other` or
  `ambiguous`.
- **Probe 51, the radial projection.** Two setup steps, planned only with probe
  51, make the plane `PS51` through (100, 100, 100) with the normal along
  (1, 1, 1), 1000 on a side, and the surface `S51` from it. The surface is
  x + y + z = 300 in the job's working coordinates, chosen so that the fixture
  point `G1::P5` at (50, 50, 20) lands at a different place for each of the six
  projections:

  | Projection | Lands at | `projection` |
  | --- | --- | --- |
  | parallel to X, Y, Z | (230, 50, 20), (50, 230, 20), (50, 50, 200) | `parallel-x`, `parallel-y`, `parallel-z` |
  | radial from X | (50, 178.571, 71.429) | `radial-x` |
  | radial from Y | (178.571, 50, 71.429) | `radial-y` |
  | radial from Z | (140, 140, 20) | `radial-z` |

  `p51-active-collection` makes `B277` the active collection, because a projection
  request names no collection for its new group. `p51-parallel-y` is the shipped
  parallel projection, unchanged, which session 5 saw work on this target. Its read
  `c51-parallel-y` must find the point at the `parallel-y` place within 0.001, or
  the run stops: the surface is then not where the comparison assumes. Each radial
  step puts its point in a group of its own (`P51RS<A>` signed, `P51RU<A>`
  unsigned), and its read records `projection`: one of the six names above,
  `source` (the point did not move), `other`, `ambiguous` or `unreadable`.
  "Radial from an axis" is read here as moving the point straight away from that
  axis. That reading is the harness's assumption, not a documented fact: a
  projection recorded as `other` landed at none of the computed places, and says
  nothing about which axis SA used.

  The read asks for the point by the source point's name in the step's own group.
  When a radial step succeeded and its read then failed, the record shows only
  that no point of that name was found there: the projection made no point or
  made one under another name, and the record cannot tell which. That read has no
  `projection` flag, and it is not an answer about where a radial projection puts
  its point.
- **Probe 52.** The two known rotations are Rz(33°)·R(47°)·Rz(112°) (`first`) and
  Rz(−140°)·R(110°)·Rz(25°) (`second`), with R about X for ZXZ and about Y for ZYZ,
  and no translation. Their two Z angles differ and the middle angle is away from
  0° and 180°, so a repeated first angle cannot pass for the right second one.
  Every step is the shipped sequence. A result that lacks any of its six outputs
  (the three translations, the two Z rotations and the middle angle) is unreadable
  (`angles_readable` `false`): an output the result does not hold is never read as
  zero. A forward step `p52-<s>-<r>` records:
  - `convention`: which reading of the first two returned angles rebuilds the sent
    matrix: `as-sent` or `transposed` (the 16 values row by row as sent, or
    transposed), each in degrees, or `as-sent-radians` or `transposed-radians`; or
    `none` or `ambiguous`. Every other comparison of the step, and of its inverse
    step, is made under that one reading, with the angles brought to degrees
    first. Read as sent, the expected angles are the ones the rotation was built
    from; read transposed, they are those of its inverse. With `none` or
    `ambiguous` no angle flag is recorded;
  - `second_rz_retrieval`: `distinct` (the returned second Rz rebuilds the
    rotation), `repeats-first` (it equals the first Rz and does not), `other-value`
    or `inconclusive`;
  - `matrix_candidate`: `verified` when the second angle computed in memory from the
    request's own matrix rebuilds the reading's rotation together with the two
    returned angles; `matrix_second_matches_sent` then says whether that angle is
    the one the reading expects for the rotation that was sent.

  On both forward and inverse steps, `shipped_outputs_rebuild_input`
  compares all three **public** angles with that step's own input. For the
  [corrected public result](../operations/transform-utilities.md#licensed-reconstruction-check)
  require `as-sent` in both directions. On older builds the inverse step
  did not record this check. A distinct public angle does not identify
  which angle the SDK getter supplied.

  The inverse step sends the inverse of the same rotation. Its own first two
  returned angles must rebuild that inverse under the forward step's reading
  (`inverse_angles_rebuild_inverse`): a first angle next to a middle angle that is
  not the inverse's own verifies nothing. `complement_candidate` is `verified` when,
  in addition, exactly one of two fixed rules applied to the inverse's returned
  first Rz rebuilds the original rotation, each rule only with the middle angle
  that belongs to it: `negated-first` with the negated middle angle, and
  `supplement-of-first` (180° minus it) with the same middle angle. It is
  `not-verified` when neither does. `complement_rule` names the rule, and
  `complement_agrees_with_matrix` compares it with the matrix candidate. With no
  verified forward step it records `no-control`, and with an input that is not that
  rotation's inverse, `invalid-comparison`.
  The exact-target evidence gives both outputs the label `Euler Rz` and a getter
  that takes the label only, so the shipped sequence has no second way to ask.
  A forward result of `repeats-first` failed to return that rotation's second
  Z angle.
  `inconclusive`, `other-value`, a `convention` of `none` or `ambiguous`,
  `no-control` and `invalid-comparison` leave the comparison open. A hypothesis printed as
  not matched next to one of those is not an answer either. The matrix candidate is
  computed from the request, so it checks the arithmetic against the convention SA
  returned and is not a second SA output. The complement candidate comes from a
  second SA call, so it is an SA observation of the missing angle.
- **Probe 53.** No shipped getter reads highlight state, so the operator's report
  is the only measurement. `p53-relationship` makes `R53`, a plane fit of `G1`, and
  must succeed with MP code 2. The object steps name the planes `PA` (the first
  item) and `PB` (the second); the relationship steps name `R1` (the first) and
  `R53` (the second). For each kind the seven steps run in this order:

  | Step | Sends | Report |
  | --- | --- | --- |
  | `p53-<k>-highlight-first` | shipped: the first item alone, flag true | must be `highlights-1-first`, or the run stops |
  | `p53-<k>-highlight-second` | shipped: the second item alone, flag true | must be `highlights-2`, or the run stops |
  | `p53-<k>-omit-clear` | shipped: the request that clears all highlights; the list setter is not called, flag false | what is shown |
  | `p53-<k>-rehighlight` | shipped: both items, flag true | must be `highlights-2`, or the run stops |
  | `p53-<k>-named-clear-one` | shipped: the first item, flag false | what is shown |
  | `p53-<k>-empty-clear` | the varied step: the list setter is called with no items, flag false (the sequence session 5 saw rejected) | what is shown |
  | `p53-<k>-named-clear-all` | shipped: both items, flag false | what is shown |

  Which of the two clears without names is the shipped sequence depends on the
  build. Before [#555](https://github.com/spatialanalyzer/briosa/issues/555) the
  request that clears all highlights called the list setter with no items: that
  was `p53-<k>-empty-clear`, and `p53-<k>-omit-clear` was the varied step
  (`variant.kind` `omit-argument`). Since #555 that request skips the list setter:
  it is `p53-<k>-omit-clear`, and `p53-<k>-empty-clear` is the varied step
  (`variant.kind` `empty-list-argument`), the named clear of both items with its
  list emptied. Each step sends the same setter calls with either build, so compare
  records by what each step sent. The dry run prints `= EMPTY LIST` for the list
  of the varied step and no list line for `p53-<k>-omit-clear`.

  The two highlights before `p53-<k>-omit-clear` are made by two calls that each
  name one item, so the last list any call named holds the second item only. That
  lets this step tell three behaviours apart: a skipped setter that clears every
  highlight (`highlights-0`), one that acts on the last list again and clears only
  the second item (`highlights-1-first`), and one that changes nothing
  (`highlights-2`). A control whose required report is not given stops the run with
  `operator-observation-not-as-required`, so this step is never sent on
  highlights nobody saw.

  A count alone is never a hypothesis. Every step after the first of its kind
  records `highlights_before`, the report after the step before it (`unknown` when
  there is none). Every clearing step
  records `clear_effect`, worked out in memory from the report before it and the
  report after it: `cleared-all-shown`, `cleared-first-kept-second`,
  `cleared-second-kept-first`, `no-change` or `other`. The effect is `not-evaluated`,
  with the reason in `clear_not_evaluated_because`, and none of the step's
  hypotheses is evaluated, when:

  - the step did not succeed with MP code 2 (`step-did-not-succeed`): a step that
    failed or was rejected cleared nothing the record can claim, whatever is shown
    afterwards;
  - the report before it is missing (`before-state-unknown`), or its own report is
    (`no-operator-count`);
  - nothing was shown before it (`no-visible-before-state`): no highlight after a
    step that began with none shows nothing. This is `p53-<k>-named-clear-all`
    when an earlier step already cleared everything, and `p53-<k>-empty-clear`
    when the named clear of one item cleared both.

  The named clear of one item is the control that shows a clear of one item can be
  seen and told from a clear of the other. See
  [Reporting highlights](#reporting-highlights-probe-53) for the operator's part.
- **Probe 54.** No shipped operation constructs a frame set, so the harness writes
  a file of three frames (a name, a position and three fixed rotation angles on
  each line, separated by spaces; the second frame is turned a quarter turn about
  Z and the other two are unturned) and `p54-import-harness-frames` imports it with
  the first frame layout into `FS54`. That import must succeed with MP code 2 and
  `c54-harness-frames` must count 3 frames, or the run stops. Whether SA accepts
  this file form is not known before the session; see
  [Not answered by session 6](#not-answered-by-session-6).

  `c54-harness-frame-<i>` then reads two frames of `FS54` by index with the shipped
  `Get Transform for i-th Frame in Frame Set` and compares each with the known
  frames in memory. These two reads are the control of every later frame read:
  they show that an import of a known file gives the known frames back, and how
  this getter returns them. Unless the second control records
  `control_pair_verified` as `true`, later frame reads are skipped
  (`prerequisite-not-met`). The exports, imports and counts still run.

  The control `p54-export-frame-layout` exports `FS54` in the first frame layout
  and must be seen to write its file (`data_file_written_by_step` `true`), or the
  run stops. `p54-export-other-layout` exports the same frame set in the first
  layout that is not a frame layout (positions only). The harness reads each
  exported file once, in memory, and records whether its fields are the known
  frames' (`data_file_fields`), not only how many lines it has: three lines that
  are not the three frames are `not-as-expected`. The other layout's export also
  records whether its bytes equal the control export. Then three imports, each of
  a file written in the layout the import names, each into a frame set of its own,
  each counted only after it succeeded, with two frames of each read only after
  the count was three: the control export in its own layout (`FS54R`), a harness
  file of three positions in the other layout (`FS54H`), and the other layout's own
  export (`FS54Q`). No step imports a file with another layout than the one that
  wrote it: nothing known says what such an import should give, so its result
  could not be checked. The steps that send the other layout have a checkpoint
  after them.

  What an export step records about its file:

  - `data_file_written_by_step`: `true` only when the step succeeded with MP code 2
    and the file, absent before, is there afterwards with a line of content;
    `false` when the step succeeded and no such file is there; `not-attributed`
    when the step did not succeed, whatever is on disk, in which case none of the
    step's hypotheses is evaluated; `unverified` when the file is larger than the
    limit or cannot be read. Only a file recorded as `true` is a control, and only
    such a file is ever imported;
  - `data_file_fields`, for the two layouts whose form the harness knows on its
    own: `as-expected` when the file has one line for each known frame and no
    other line with content, and every line holds its frame's position and, in the
    frame layout, its angles; else `not-as-expected`. `data_file_positions` is
    `as-sent`, or `scaled` when every position is the known one times one positive
    factor, as a length unit that differs between the file and the job gives.
    `data_file_frame_names` says whether the frame layout's names are the ones
    sent (`as-sent` or `other`);
  - `data_file_equals_control`: `true` or `false` for a file the step wrote, when
    the control export was written; `no-control` when it was not; `not-compared`
    for a file the step did not write; `unreadable` for one that could not be read.

  What a frame read records, flags only:

  - `frame_reading`: `as-sent` when the position is in the fourth column of the 16
    values read row by row, `transposed` when it is in the fourth row, else
    `ambiguous` or `none`;
  - `frame_is` (`first`, `second`, `third` or `none`): which known frame is at that
    position; `frame_position_known`; and `frame_position` (`as-sent`, `scaled` or
    `not-as-expected`);
  - `frame_rotation`: `as-expected`, `identity-instead` (a turned frame came back
    unturned), `inverse`, `not-as-expected`, or `not-compared` when the position is
    no known frame's;
  - `frame_data`: `as-expected` only when the position and the rotation both are;
    `unreadable` when the result holds no transform of 16 values.

  Indices 1 and 2 should return the first and second frames if indexing starts at
  1, or the second and third if it starts at 0. Both pairs include the turned
  frame. The second control records `control_pair_verified` as `true` only for
  one of those ordered pairs with two MP code 2 successes and both `frame_data`
  values `as-expected`. Duplicate or reversed readings leave the control
  inconclusive. Keep the individual observations. For `FS54H`, read from a file
  of positions only, every frame is expected unturned.
- **Probe 55.** The same bootstrap makes `FS55`, with the same two control reads
  `c55-harness-frame-<i>`. For each of the 44 layouts, the eight frame layouts
  first: `p55-export-<nn>` exports to a file of its own; `p55-import-<nn>` imports
  that file in the same layout into `FS55I<nn>`, only after the export succeeded
  and was seen to write it, and only while the file is unchanged; `c55-count-<nn>`
  counts the frames only after the import succeeded; and `c55-frame-<i>-<nn>` reads
  two frames only after the count was three. A layout whose export wrote no file
  has no import: no step reads another layout's file with it, so for that layout
  the import direction stays unanswered. The export of layout `36` is the control
  the other exports' bytes are compared with. When it failed or wrote nothing it
  is no control (`data_file_equals_control` is then `no-control`), and it is never
  imported. `data_file_fields` is recorded only for layouts `36` and `01`; for
  every other layout the content of the export is checked only through its own
  import and the two frames read back. `<nn>` is the layout's number in the public
  `AsciiFileFormat` enum. The eight frame layouts are the domain this target's value catalog records for frame-set files (numbers 36 to 43). Probe 55 has no
  checkpoint; run it only after probe 54 completed (G3).

### Associated data on a new plane (probe 56)

S6-W2 can run independently of the other probes. Use a fresh scratch job
and the matching worker (private protocol 28). The 28 steps comprise the
26 setup steps, a plane fit to the harness point group (`p56-plane`) and a
single associated-data read (`p56-read`). Only MP code 2 on the fit allows
the read. This follows probe 47's initial read on a new fixture. It never
calls Set Relationship Associated Data.

Check the step disposition and MP code separately. For the read require MP code
2, `relationship_type` marked `retrieved` and one category for each of
`individual_points`, `point_groups`, `point_clouds` and `objects`.

- `retrieved-empty` and `retrieved-nonempty` describe decoded lists. A getter
  that returns true and leaves the initial empty array unchanged also yields
  `retrieved-empty`. This observation alone cannot show whether the SDK wrote
  an empty list.
- `getter-refused` means the SDK returned false. `value-malformed` means the
  getter returned true but the worker could not decode the result. For
  example, a null result and an unreadable entry yield the same category.
  Leave the contents unresolved. Any further probe needs separate approval.
- `sdk-call-faulted`, `encoding-rejected`, `unspecified` and missing observations
  leave the question open. An `unreadable-output-shape` cannot be interpreted.

A read can report `OutputRetrievalFailed` and still supply useful categories.
A refused getter alone cannot establish that its list contains no entries.
Record only the categories as getter evidence. Do not include values, list
sizes or names. Never repeat the read to resolve an ambiguous outcome.

### Single-object runtime select (probe 57)

In the [completed S6-P3 run](evidence/probe-session-6-2026.1.0529.7-2026-12-13.md#single-object-selection-57)
the selected plane and its type matched under both filters. See
[the single-object operation](../operations/runtime-selected-object-name.md)
for the scope of [#543](https://github.com/spatialanalyzer/briosa/issues/543).

Use a build whose dry run prints `GetObjectNameArg` for
`Resultant Collection Object Name`. A build that prints
`GetCollectionObjectNameArg` there still has the earlier binding,
so S6-P3 is not run on it.

S6-P3 is a public run of its own on a fresh scratch job: the shared setup steps,
then `p57-select-concrete` (the filter is the plane type) and `p57-select-any`
(the any-type filter). Both send the shipped `Make a Collection Object Name -
Runtime Select` sequence, never the list operation. The maintainer makes exactly
two selections, one per step, each of the harness plane `PA` in `B277`, which
`s-plane-PA` made in the same run. The run uses no frame-set file, so its
harness names no folder to delete.

For each of the two steps:

1. Checkpoint before: confirm that the correct scratch job is open and that
   `B277::PA` is visible. Answer `none` only when SA responds, no prompt or
   dialog is open and you are ready to select the plane.
2. SA then asks for one object. Its prompt names the probe, the filter and the
   plane. Select only `B277::PA` and complete the selection promptly. The
   harness allows `--operator-timeout-seconds` (default 300) for each selection.
   The default interactive watchdog is 30 minutes. Stop immediately if SA is
   blocked. The session record does not identify the selection gesture
   used on this release.
3. Checkpoint after: answer `none` only if SA responds and no prompt or dialog is open.

At either checkpoint, stop for any open prompt or dialog.
For a license prompt, use `license-prompt-abort.signal` or answer
`license-prompt-abort` at a checkpoint. Follow
[License prompt first](#license-prompt-first) and leave SA untouched.

For any other unexpected prompt, any other dialog, a missing plane or a step
that does not return, touch nothing and create the
[stop file](#stopping-a-run-without-touching-spatialanalyzer).
Nothing is dismissed, nothing is selected for the operator, and no step
is sent again. Another attempt needs a new approval and a new scratch job.

For each step keep the outcome kind, MP code, any reported disposition and
the checkpoint answers. gRPC OK supplies no disposition. Leave that entry
empty. The harness compares the reply in memory and records two flags.

- `selected_identity_matches` is `true` only when the result names collection
  `B277` and object `PA` exactly.
- `returned_type_matches` is `true` only when the result itself states the plane
  type. A different concrete type gives `false`. The filter is never used as
  the answer. If the getter omits the type or reports `Any`, the server returns
  `DataLoss` and the step has no flags.

Nothing else of the reply is recorded: no name, no prompt, no size and no count.
A step that failed or did not return has no flags.

The check passes only when the run completed, all four checkpoints recorded
`none` and both steps recorded MP code 2 and both flags `true`. If the run
stops, retain the evidence already collected for each filter and record the
stop, even if both replies matched.

Read each filter from its own step. An MP failure, a refused argument or a
failed output retrieval counts as an observation for that filter. The run can
continue after the checkpoint if there is no stop. A worker refusal before
dispatch stops the run. Leave any unsent filter untested. Exit code `0` shows
that the run completed, not that the check passed.

### Not answered by session 6

| Probe | Question | Why |
| --- | --- | --- |
| 51 | Whether a failed copy or projection left an object behind | Its read is sent only after the step succeeded; nothing looks for the object of a failed step. |
| 51 | Whether a radial projection whose read failed made a point | The read asks for the source point's name in the step's own group. When it fails after a projection that succeeded, the projection made no point or made one under another name, and the record cannot tell which. |
| 51 | What a radial projection recorded as `other` did | `other` only says the point is at none of the seven computed places. |
| 51 | The negative axis choices | Only a positive signed name has an unsigned name for the same direction, so no negative name is sent. |
| 51 | Which name a different build ships | "Shipped" and "varied" are those of the build under test. A record made with another build can have them the other way round for the same step id; compare records by what each step sent. |
| 52 | Whether another retrieval of the second `Euler Rz` exists | The probe checks the second Z angle in the public result. It cannot tell whether the SDK supplied that angle or Briosa calculated it. The exact-target evidence gives no way to read an output by position. A `repeats-first` observation cannot rule out another retrieval method. |
| 52 | Rotations with equal Z angles, or a middle angle of 0° or 180° | They cannot tell a repeated angle from a right one, so none is sent. |
| 53 | Highlight state apart from the operator's report | No shipped getter reads it. A state nobody could see is not recorded; see [Reporting highlights](#reporting-highlights-probe-53). |
| 53 | What a clearing step did when it failed, was rejected, or began with nothing shown | Its `clear_effect` is `not-evaluated`. Nothing shown afterwards is attributed to a step that did not succeed, and nothing can be seen to clear when nothing was shown. |
| 53 | Whether a skipped setter uses a list older than the last one, or the list of the other kind | The last list before `p53-<k>-omit-clear` names the second item of the same kind only. Any other memory shows as `other` or `no-change`, which names no cause. |
| 53 | A list with no items and the flag true | No step sends it, and the plan refuses a step that would. The one variation sends no items with the flag false. |
| 53 | Highlight Point | It takes no list. |
| 54, 55 | Anything, if the harness's own frame-set file is not imported with 3 frames | The run stops there. A failed import leaves the format inconclusive because the importer may require exclusive access. Record the observed result and stop without retrying. |
| 54, 55 | What a layout does with a file written in another layout | No such import is sent. A frame layout's file is not a file of another layout, and nothing known says what reading it as one should give. |
| 54, 55 | Whether a frame read back is right, when a control read of the harness's own frame set was not `as-expected` | Then no later frame is read (`prerequisite-not-met`): how the getter returns a known frame is itself unknown, so a later read could not be judged. |
| 54, 55 | Length units, and rotations other than the ones sent | A position that is the known one times one positive factor is recorded as `scaled`; no unit is named. Only a quarter turn about Z and two unturned frames are sent. |
| 54, 55 | What an exported file contains beyond the verdicts | Only whether the file exists, its count of lines with content, whether the step wrote it, whether its fields are the known frames' (layouts `36` and `01`), and whether its bytes equal the control export. A file over the size limit, or one that cannot be read, is `unverified` and is never imported. |
| 55 | Whether a layout can import its own kind of file, when its export wrote none | That import is never sent (`prerequisite-not-met`), and probe 55 imports nothing else with that layout. Only the first other layout also reads a harness file of positions (probe 54). |
| 55 | Whether the export of a layout other than `36` and `01` holds the right fields | The harness knows no independent form for it. Its only evidence is the import of that file in the same layout and the two frames read back. |
| 55 | Other delimiters, the format header, appending | Every export uses spaces, no format header, six decimals and no append. |
| 56 | Contents of an unavailable list or behavior after a setter | A getter that leaves its empty input buffer untouched can also yield `retrieved-empty`. A malformed value leaves list contents unresolved. The run makes no association updates. |
| 57 | Any other object type, another object, or the list operation | Only the harness plane is selected, once per filter. A failed step shows that this request failed on this job, not what the operation returns for another type. |

`inconclusive`, `other-value`, `no-control`, `invalid-comparison`, `other`,
`not-evaluated`, `not-attributed`, `unverified`, `not-compared` and
`prerequisite-not-met` are never answers, and neither is `not-as-expected` on a
control. A step that failed shows that this request failed on this fixture. It does
not show that the operation cannot work, and what is on disk or on screen after a
failed step is not attributed to it.

### Session 6 fixtures and files

No manifest key is added, and no manual fixture is prepared. The fixtures of probes
1 to 4 that the selected phase creates are unchanged. Session 6's own objects, all
in `B277` and all made by probe or setup steps: `F51`, `F51S<A>`, `F51U<A>`, `PS51`,
`S51`, the point groups `P51PY`, `P51RS<A>` and `P51RU<A>`, `R53`, `R56` and the frame sets
`FS54`, `FS54R`, `FS54H`, `FS54Q`, `FS55` and `FS55I<nn>`. The job is never saved.

When the first frame-set step of a public run is about to be sent, the harness
creates one folder under the operator's temporary folder, named `briosa-probe-54-`
followed by random characters, for that run's files: the files it writes itself and
the files SA exports. A dry run creates nothing. The harness never overwrites: a
folder or file that already exists where none should stops the run with
`data-file-not-prepared` before the step is sent. An exported file is read once, in
memory, and never when it is larger than 1 MiB: the size is checked before
anything is read or hashed, and such a file is never imported. No path, file name,
content or hash reaches a record.

When the run ends, the harness prints the exact name of the one folder it made
(`Frame-set files: this run made the folder …`). After SA is closed in postflight,
delete exactly that folder, without opening its files, and nothing else: never by
a wildcard, and never another run's folder (**Proposed**, G6). Keep the folder's
name out of the evidence and the session notes. To keep a run's files apart from
everything else on the machine, the operator may set `TEMP` and `TMP` to a new,
empty folder made for that run, in the PowerShell window that starts the harness
and before the harness command; the evidence then says only that a dedicated
folder was used, never where it is.

### Stopping a run without touching SpatialAnalyzer

**Proposed.** Only the two requested plane selections in S6-P3 are allowed,
each while its own call is pending. The maintainer selects the plane after
the before-checkpoint and before the call returns. At a checkpoint no prompt
is expected. Nobody dismisses a dialog for the harness.

For a license prompt, follow [License prompt first](#license-prompt-first).
Create `checkpoints\license-prompt-abort.signal` or, at a checkpoint, answer
`license-prompt-abort`. Use just one method. The harness checks the generic
stop file before reading a checkpoint answer. Combining that file with a
license answer can record a generic operator stop instead.

For any other unexpected prompt or dialog, or if a step does not return,
the operator follows these steps.

1. does not click, type, dismiss or close anything in SA, and copies no text from
   it into any file or note;
2. creates the empty stop file `checkpoints\operator-stop.signal` inside that run's
   `--output-directory` folder with this command, `<output-directory>` replaced by
   that folder. It creates the empty file and prints one fixed line, never a path:

   ```powershell
   & {
       $signal = '<output-directory>\checkpoints\operator-stop.signal'
       try {
           if (-not (Test-Path -LiteralPath $signal -PathType Leaf)) {
               $null = New-Item -ItemType File -Path $signal -ErrorAction Stop
           }
           'Operator stop: signalled.'
       }
       catch {
           'Operator stop: not confirmed.'
       }
   }
   ```

3. waits for the harness to end by itself and print its records, starts nothing
   else, and tells the maintainer.

The harness prints this location when it starts and creates the folder. Only the
file's existence is read. If the command prints `Operator stop: not confirmed.`,
the stop is not confirmed: still touch nothing in SA, start nothing else, and tell
the maintainer; the run then ends at its own bounds (the step's deadline, an
unanswered checkpoint, or the abandon rule).

**What the stop does, and what it cannot do.** The harness looks for the file
before it starts its transport, about once a second while the transport starts
(the connection and its readiness read) and while a step is pending, before each
step is sent and while a checkpoint waits. Keep watching through shutdown.
The harness checks again before sending a worker frame, before any fallback
termination and after transport disposal. If the signal arrives while a graceful
stop is pending, the harness waits within its existing shutdown bounds and
records the operator stop. A shutdown request already sent cannot be recalled.
Once it sees the signal it sends, starts and terminates nothing more, including
a graceful stop, and asks no further checkpoint.

A start that was in progress is waited for at most 30 s,
and no step is sent whether it returns or not; what the start had already sent is
not recalled. A step that was about to be sent is recorded as refused and was not
sent. A step already in flight is not recalled and is never
sent again. The harness waits for it for at most 30 s: if it returns in that time,
its own outcome is recorded as it is, so a completed step stays completed; if it
does not, its completion is recorded as unknown, with the code
`operator-stop-while-pending`. Either way the run's stop reason is
`operator-stop-signal`, the reason it took precedence over (for example
`outcome-unknown-do-not-replay`) is kept as `superseded_stop_reason`, and every
later step is recorded as not run. Nothing is replayed. A stop first seen during
shutdown can leave all step outcomes intact and still end the run as stopped.
Report a license prompt only when the license signal or answer was given.

After an operator stop the run is over (F1), and the license exception of
[Session 4 postflight](#session-4-postflight) applies whatever was on screen:
leave SA, the server and the workers untouched, take read-only observations only
(`--observe-processes --observe-seconds 0` with a new output folder), record
unresolved processes, and leave everything else, including what happens to an open
dialog, to the maintainer between runs. The evidence records the step id, the stop
reason and the step's recorded disposition, never anything a dialog said.

### Reporting highlights (probe 53)

Every probe 53 highlight step has a checkpoint after it. Answer `none` followed by
exactly one of `highlights-0`, `highlights-1-first`, `highlights-1-second` and
`highlights-2`: which of the step's two harness items show a highlight in SA at
that moment (neither, only the first, only the second, or both). For the object
steps the first item is the plane `PA` and the second is `PB`, both in `B277`; for
the relationship steps the first is the relationship `R1` and the second is `R53`,
both in `B277`. For example: `none highlights-1-first`.

- Look where session 5's operator saw the highlight of `PA` and of `R1` on this
  target. Only look: do not select, click or hover an item to check it, so that
  the check cannot change what is shown.
- Report only the step's own two items. During the relationship steps, a plane
  that is still highlighted is not reported; note it in the session notes by step
  id.
- If you cannot tell for either item, do not guess. Leave the checkpoint
  unanswered: it times out, the run stops with the step's own outcome kept (F6),
  and nothing is recorded as seen.
- An answer without a highlight word, with two of them, with a bare count that
  does not say which item, with any other detail word, or with a highlight word at
  any other checkpoint is refused like any other refused answer, and the harness
  keeps waiting. `license-prompt-abort` alone stays valid. `dialog-seen` and
  `dialog-dismissed` are refused at every session 6 checkpoint: see
  [Stopping a run without touching SpatialAnalyzer](#stopping-a-run-without-touching-spatialanalyzer).

### Before session 6 (once per target)

1. Build the package and the harness from the reviewed merge commit, as for session
   4, with the label in G2. Record the merge SHA and the package's SHA-256 in the
   evidence. Pass `--harness-revision <sha>` to every harness command.
2. Check the manifest with the dry runs of exactly the five selections the runs
   use. Each must exit `0` and print no `FIXTURE MISSING` line for a session 6 step:

   ```powershell
   & $probe --phase public-api --dry-run --fixtures <manifest> --probe 52 --probe 54
   & $probe --phase worker --dry-run --fixtures <manifest> --probe 51 --probe 53
   & $probe --phase worker --dry-run --fixtures <manifest> --probe 56
   & $probe --phase public-api --dry-run --fixtures <manifest> --probe 55
   & $probe --phase public-api --dry-run --fixtures <manifest> --probe 57
   ```

3. Record the original SDK registration: read which release the SDK application
   class points at, before anything is changed, and write the release and when it
   was read in the evidence, never a path. When the session ends, read it again
   and record the final state as the evidence template says: `unchanged`,
   `restored and verified`, or `unresolved`. The harness never reads or changes the
   registration, and a registration that is `unresolved` is the maintainer's to
   decide between sessions.
4. Record the maintainer's session authorization, including which targets and
   runs it covers. For S6-W1, check that the operator is available for probe 53.

Every run starts from session 4's [clean state](#before-the-session-once-per-target),
which the operator checks and never produces by closing or terminating a process.

### Session 6 run order and scope

**Proposed:** SA 2026.1.0529.7 first, then SA 2024.1.0508.5 (G1). On each target the
suggested order is S6-P1, S6-W1, S6-W2, then S6-P2 if needed (G3 and G7). Use one new
scratch job at a time and stay within the approved scope. S6-P1 sends shipped
sequences only. If the import succeeds, check whether the frames read back as
sent. A failed import leaves the format inconclusive. S6-W1 holds the eight varied steps.
S6-W2 needs no earlier run. S6-P2
runs last: it sends 36 layouts that are not frame layouts without a checkpoint,
any of which can end in an unknown outcome, which stops its run. S6-P3 needs no
earlier run and has a scratch job of its own; see
[Single-object runtime select](#single-object-runtime-select-probe-57) for when
it can run.

| Run | What | Server started with | Steps | Expected | Abandon after |
| --- | --- | --- | --- | --- | --- |
| S6-P1 | `--phase public-api --probe 52 --probe 54` | the standard arguments, `--Briosa:Security:Operations:Profile=device`, `--Briosa:SpatialAnalyzer:InteractionMode=Unchanged` and `--Briosa:Worker:ExecutionWatchdogTimeout=00:02:00`; harness `--step-timeout-seconds 150` | 63 | 10 to 20 min | 40 min |
| S6-W1 | `--phase worker --probe 51 --probe 53` | no server | 72 | 15 to 30 min | 60 min |
| S6-W2 | `--phase worker --probe 56` | no server | 28 | 15 to 30 min | 60 min |
| S6-P2 | `--phase public-api --probe 55` | as S6-P1 | 261 | 10 to 30 min | 60 min |
| S6-P3 | `--phase public-api --probe 57` | the standard arguments, `--Briosa:Security:Operations:Profile=standard`, `--Briosa:Security:Operations:Overrides:construction_operations:make_collection_object_name_runtime_select=allow`, `--Briosa:SpatialAnalyzer:InteractionMode=Unchanged` and `--Briosa:Worker:ExecutionWatchdogTimeout=00:02:00`; harness `--step-timeout-seconds 150` | 39 | 5 to 15 min | 30 min |

The step counts are those of the dry runs, and no manifest key changes them. The
admission arguments are the ones each public dry run prints. S6-P3 uses the
`standard` profile with one `allow` override for the single-object selector.
Use only that run's admission arguments. "Standard
arguments" are those of [Phase 1](#phase-1-public-api), step 3, as in session 4.
S6-P1, S6-P2 and S6-P3 follow Phase 1, and S6-W1 and S6-W2 follow Phase 2, with the same two
differences as session 4's R1 and R2: each starts from the clean state instead of
Phase 1's step 1, and each ends with session 4's
[postflight](#session-4-postflight) instead of Phase 1's step 6. Where Phase 1 or
Phase 2 tells the operator to dismiss a dialog, session 6 does not: see
[Stopping a run without touching SpatialAnalyzer](#stopping-a-run-without-touching-spatialanalyzer).

S6-P1's harness command (Phase 1's step 5):

```powershell
& $probe --phase public-api --confirm-licensed-sa2026 `
  --probe 52 --probe 54 `
  --fixtures <manifest> `
  --output-directory <new folder for S6-P1> `
  --address http://127.0.0.1:50051 --harness-revision <sha> `
  --step-timeout-seconds 150
```

S6-W1's harness command (historical only) included the signed radial trial. The harness
now rejects that selection for a licensed run. Keep this example only to
interpret the session record.

```powershell
& $probe --phase worker --confirm-licensed-sa2026 `
  --probe 51 --probe 53 `
  --fixtures <manifest> `
  --output-directory <new folder for S6-W1> `
  --worker-path <extracted package>\Briosa.Worker.exe `
  --harness-revision <sha>
```

S6-W2's harness command (Phase 2's step 3):

```powershell
& $probe --phase worker --confirm-licensed-sa2026 `
  --probe 56 `
  --fixtures <manifest> `
  --output-directory <new folder for S6-W2> `
  --worker-path <extracted package>\Briosa.Worker.exe `
  --harness-revision <sha>
```

S6-P2's harness command (Phase 1's step 5):

```powershell
& $probe --phase public-api --confirm-licensed-sa2026 `
  --probe 55 `
  --fixtures <manifest> `
  --output-directory <new folder for S6-P2> `
  --address http://127.0.0.1:50051 --harness-revision <sha> `
  --step-timeout-seconds 150
```

S6-P3's harness command (Phase 1's step 5):

```powershell
& $probe --phase public-api --confirm-licensed-sa2026 `
  --probe 57 `
  --fixtures <manifest> `
  --output-directory <new folder for S6-P3> `
  --address http://127.0.0.1:50051 --harness-revision <sha> `
  --step-timeout-seconds 150
```

No plan changes SA Interaction Mode, so no command takes
`--restore-sa-interaction-mode`. After every run, follow session 4's
[postflight](#session-4-postflight) before the next run's preflight, and after each
public run delete the one folder that run's harness named, as
[Session 6 fixtures and files](#session-6-fixtures-and-files) says.

### Session 6 rules reused from session 4

For session 6, apply the following session 4 rules with S6-P1, S6-P2
and S6-P3 in place of R1, S6-W1 and S6-W2 in place of R2, and #573 in place of #402.

- In the clean state, F1 and F7, the recorded session approval covers each
  named run on its approved target. Each authorization point remains a check
  before the next run. The maintainer reviews each earlier record and decides
  what to do with every residual before the next run starts. A stopped run
  cannot be repeated under that approval. A shared step with unknown completion
  requires a new decision from the maintainer before any later run can send it.
  Review the stopped run's record with the maintainer first (F1).

- the exclusive-use reservation (D2) and the [clean state](#before-the-session-once-per-target);
- the [state check wrapper](#running-the-state-check) and the
  [read-only process observation](#read-only-process-observation);
- [License prompt first](#license-prompt-first), with the readiness read session 5
  names (one `Make a System String` with `String Content` = `SA Version`): S6-P1,
  S6-P2 and S6-P3 take R1's branch during Phase 1's step 4, and the setup risk of D12 applies
  to them as it does to R1;
- [Operator answers](#operator-answers-in-session-4), with two changes: probe 53's
  four words are added as [Reporting highlights](#reporting-highlights-probe-53)
  says, and `dialog-seen` and `dialog-dismissed` are not answers in session 6;
- the [abandon rule](#abandon-rule-proposed);
- the [fallback rules](#fallback-rules-proposed) F1, F2 and F4 to F7. In F2, read
  "a probe 51 to 57 probe step", and count checks `c51-*` to `c55-*`. F2 has
  exceptions in session 6, the steps later steps rely on. `p51-frame`,
  `p51-active-collection`, `p53-relationship`, `p54-import-harness-frames`,
  `p55-import-harness-frames` and `p56-plane` must succeed with MP code 2.
  The `p56-read` control requires MP code 2, the relationship type and all five
  getter categories as described above. `c51-frame`,
  `p51-parallel-y`, `c51-parallel-y`, `c54-harness-frames`, `c55-harness-frames`,
  `p54-export-frame-layout`, `s-plane-PS51` and `s-surface-S51` must succeed, and
  each `c…` of these and the export must also show what it requires. The six
  highlight controls must succeed and be answered as required
  (`highlights-1-first` after each `highlight-first` step, `highlights-2` after
  each `highlight-second` and `rehighlight` step). A failure of any of these is
  not an answer: it stops the run, which is recorded, and F1 applies. F3 is not
  used in session 6: no dialog is dismissed during any run, S6-P2 included, and
  [Stopping a run without touching SpatialAnalyzer](#stopping-a-run-without-touching-spatialanalyzer)
  takes its place;
- [postflight](#session-4-postflight): after S6-P1, S6-P2 and S6-P3, stop the server that
  run started, as after R1; after S6-W1 and S6-W2 there is no server to stop, as after R2.
  After an operator stop, postflight's license exception applies instead.

A step whose completion is unknown stops its run with
`outcome-unknown-do-not-replay`, as in every session. Record every later step of
that run as not run. The session approval alone never permits a repeat. Apply F1
before a later named run that shares the step.

### Session 6 recording and posting

Each run writes `probe-277-<phase>-2026.1.0529.7.*` into its own output folder. The JSON
record is schema 8: it adds the `unsigned-axis-name` and `signed-axis-name` variant
kinds, the `prerequisite-not-met` step classification, the stop reasons
`operator-stop-signal` and `data-file-changed-since-produced`, and per step
`data_file` (the file's role, whether its fields are checked and whether it is
compared with the control export, never its name), `only_after_success_of`,
`only_after_observation`, `derives_flags` and `required_operator_detail`. The rules
of session 4's [recording](#recording-and-posting) apply. Commit one reviewed
summary, filled in from
[the session 6 evidence template](evidence/probe-session-6-template.md), as
`evidence/probe-session-6-2026.1.0529.7-<date>.md`, and post the per-probe results on #573,
each as this target's own observation. Keep three things apart for every step, as
the record does: whether the step executed (outcome kind and disposition), what was
retrieved (MP code and outputs), and what was observed afterwards (the flags, counts
and operator answers). The evidence holds no local path, file name or folder name.

### Session 6 decisions for the maintainer (proposed until agreed)

| # | Decision | Recommendation |
| --- | --- | --- |
| G1 | Order of targets | SA 2026 first, then SA 2024, as in sessions 4 and 5. Each target's session is complete before the other starts. |
| G2 | The probe build label | The current release line with `-probe-s6`, from this pull request's merge commit. The records keep only a release version or a `-probe-s<n>` build. |
| G3 | Run order on each target | S6-P1, S6-W1, S6-W2, S6-P2. S6-W2 is independent and may run alone. Run S6-P2 only after S6-P1 completed. If the harness's frame-set file is not accepted, S6-P2 would stop at the same step. |
| G4 | Time boxes and timeouts | The 2-minute server watchdog and 150-second harness timeout apply to quick steps such as setup. For the two interactive selections in S6-P3 the default watchdog is 30 minutes and the operator deadline defaults to 300 seconds. |
| G5 | Probe 53's report | The operator's highlight word is the measurement; a state nobody could see is left unanswered, which stops the run (F6). |
| G6 | The frame-set folders | Created by the harness under the operator's temporary folder, or under a dedicated folder the operator made for that run; the one folder the harness names is deleted by the operator after SA is closed, without opening its files, and never by a wildcard. |
| G7 | Whether S6-P2 runs at all | Yes, if #558's restriction is still wanted: it is the only run that sends every layout. If S6-P1 already shows the other layout working in either direction, the restriction as proposed is not supported, and S6-P2 is needed only if a narrower one is wanted. |
| G8 | Who operates | G8 replaces D11 for this session. The operator designated by the maintainer follows the approved steps and checks one scratch job at a time. The maintainer handles elevation and decides what to do after a stop. |
| G9 | A dialog, a prompt or a hang during a run | Stop for any prompt except the requested S6-P3 plane selection while its call is pending. Stop for every dialog or hang. Leave SA untouched for the maintainer. For a license prompt, follow [License prompt first](#license-prompt-first). For all other stops, create the operator stop file. |

## Recording

Each phase writes `probe-277-<phase>-2026.1.0529.7.json` (structured, schema 8;
schema 2 added the `exclusions` object and the `excluded` step classification;
schema 3 added `interaction_mode` and, per step, the planned checkpoints, the
operator's checkpoint answers, the client deadline, and the elapsed time;
schema 4 adds `selection`, `server_interaction_mode_setting`, and
`ended_in_planned_stall`, per step `expected_stall`, `server_interaction_mode`, and
the `empty-list-argument` variant kind, and per outcome `recovery_guidance` and
`execution_state`; schema 5 adds `fixtures_missing` and `response_limits`, per step
`required_fixture`, `measures_response_size` and the `fixture-missing`
classification, and per outcome `response_size`. Schema 6 adds
`identity.connected_sa_evidence` for the evidence source and
`identity.connected_sa_runtime_version` for the recognized four-part release.
Schema 7 adds the `replace-list-entry-item-type` variant kind with `entry_index`
and `item_type`, and per step `json_file`. Schema 8 adds the `unsigned-axis-name`
and `signed-axis-name` variant kinds, the `prerequisite-not-met` classification, and per step `data_file`,
`only_after_success_of`, `only_after_observation`, `derives_flags` and
`required_operator_detail`. The new stop reasons are `operator-stop-signal`
and `data-file-changed-since-produced`.)
and a markdown draft in the style of
[`string-setters-2026-09-28.md`](evidence/string-setters-2026-09-28.md). Review
the draft, add follow-up tasks, and commit it under `docs/testing/evidence/`
as observations, not vendor guarantees. A record made with `--exclude-probe`
must carry the justification for each exclusion before it is committed. Never
transfer one target's observations to the other target.

## Frame and radial checks

Each check needs separate approval and a fresh disposable job.
In [session 7](evidence/probe-session-7-2026.1.0529.7-2026-12-15.md),
the point readings showed the requested reversal for all three copies
on this target. The monitor could not confirm normal server shutdown
after the frame results were recorded. An axis error dialog was visible
with the first shipped positive X radial trial pending. Its outcome is
unknown.
Do not repeat that trial to recover a result.

In session 6 the unsigned frame copies returned MP code 2
but the transforms did not identify the reversal. The signed copies failed.
The monitor reported `attention-required` while the parallel step was pending.
That step returned MP code 2. The trigger is unknown. The run stopped before
the point read and sent no radial request.

Review the two dry plans separately. The worker plan for probe 59 is now
historical only. The harness refuses to run it against an installation.
For the separate unsigned experiment, see [probe 61](#unsigned-radial-check).

```powershell
& $probe --phase public-api --dry-run --probe 58
& $probe --phase worker --dry-run --probe 59
```

| Probe | Steps | Server settings | Harness settings |
| --- | --- | --- | --- |
| 58 | 47 | `--Briosa:Security:Operations:Profile=standard`, `--Briosa:SpatialAnalyzer:InteractionMode=Unchanged`, `--Briosa:Worker:ExecutionWatchdogTimeout=00:02:00` | `--phase public-api --probe 58 --step-timeout-seconds 150` |
| 59 | 21 | No server | Historical only, `--phase worker --dry-run --probe 59` |

1. Check the exact target and reviewed revision against each plan. Neither
   plan includes probe 51, a signed frame copy, parallel projection, file
   operations or a sweep. Agree a time limit for each run before starting.
2. After approval, reserve exclusive use. Record the original SDK registration
   by release and time only. Verify that the SDK class is registered to the
   target before launching anything. If it differs, stop for the maintainer.
   A registration change needs separate approval. Leave elevation prompts
   to the maintainer.
3. Check the [clean state](#before-the-session-once-per-target) and run the
   [preflight check](#running-the-state-check) for each run. Use the matching
   package, harness revision, validated manifest and a new output directory.
   Both plans create their own geometry. The shared command-line check still
   requires the manifest's `ui_profile_file` to exist for a licensed run,
   even though neither plan loads the profile.
4. Use [Phase 1](#phase-1-public-api) steps 3–5 for 58 or
   [Phase 2](#phase-2-worker) step 3 for 59. Apply the table above in place
   of the earlier probe, admission and timing settings. Disregard the
   earlier instructions to dismiss dialogs. Omit
   `--restore-sa-interaction-mode` in both runs. Neither run calls for a
   selection or dialog.
5. Watch through shutdown. Leave prompts untouched. For a license prompt,
   follow [License prompt first](#license-prompt-first). For any other
   prompt, dialog, hang, monitor alert, time limit or operator stop, use
   the [operator stop file](#stopping-a-run-without-touching-spatialanalyzer).
   Record only the trigger category. If the monitor gives no cause, keep
   its status and mark the cause unknown.

After a stop, failed control or unknown completion, send no further MP
steps, including restoration or cleanup. Never replay. Once the harness
detects an operator or license signal, it sends no more requests and does
not terminate processes.
After either signal the harness waits up to 30 seconds for a pending step.
Keep a completed step's actual outcome. Do not infer cancellation from a
timeout.

What happens to a pending step depends on the phase.

- **58** uses a separate server. Its call can outlast the harness wait.
  The server's two-minute watchdog can retire the worker and leave the
  server degraded even after the harness has stopped.
- **59** in the session 7 build skips the graceful worker stop on every stopped run, including
  a startup refusal. If a worker call has an unknown outcome before a
  signal is detected, the transport attempts to terminate its own worker.
  Releasing the transport closes the control pipe. The worker can exit
  on pipe closure or when its parent exits, as described in
  [License prompt first](#license-prompt-first). Check what remains.

After a stop, observe only. Use `--observe-processes --observe-seconds 0`
with a new output directory. Record any residual processes and leave SA,
the server and workers untouched until the maintainer decides how to
proceed. This takes precedence over the normal shutdown steps.

On a normal finish follow [postflight](#session-4-postflight). For 58,
stop only this run's server in its own console before the state check.
For 59 there is no server to stop. Check state with SA open, discard the
job without saving, then observe for residual processes. A license prompt
at any stage takes precedence over this sequence. Recheck the SDK
registration at the end and record `unchanged`, `restored and verified`
or `unresolved`. Leave any unresolved state to the maintainer.

Both plans require a nonnegative collection count that can increase by
one before creating the collection. They verify the increase before
continuing setup.

**Probe 58** checks the starting frame before setup. The separate names must
agree with a complete frame reference. The server can supply the documented
frame type when the SDK omits it. An unnamed or unverifiable start stops the
run. Every switch requires a fresh identity check. A refused switch or failed
check stops the entire run. If a trial switch fails, the harness skips
all remaining axes and does not attempt restoration.

Probe 58 constructs P1, P2, P3 and P5 under identity and reads all four
there and under a proper half turn about Z. The second control must show
the expected change in coordinates before any copy. Both controls use
right-handed frames and leave Z unchanged. They do not test whether the
read path preserves negative Z. For example, a read that discarded the
sign of Z could make a half turn about Y look like an X reversal here.
This example is hypothetical.

For each shipped unsigned copy, read the four points only after successful
creation and a verified switch. The last read reports `frame_effect`. Only
the requested axis (`x`, `y` or `z`) with `origin_unchanged=true` counts
as a match in the readings. Identity, another axis, the control rotation
(`turned`) and other patterns leave the requested effect unconfirmed.
No classification alone establishes the copy's handedness inside SA.
On normal completion the last two steps restore the starting reference
from memory and verify it again. Check both before reporting restoration.

**Probe 59** sets the new collection active and leaves it active until the
job is discarded. It verifies the source and an oblique surface. The
gradient read must return the perpendicular foot and a finite, nonzero
normal in either direction. The request disables output lines. The source has three
different coordinates so that for every axis the radial endpoint differs
from the nearest point with that coordinate fixed.

For each axis compare the shipped positive signed name and its unsigned
variation in separate groups. Read each destination only after its own
success. Look for the original target name in that group. A failed read
cannot distinguish a missing point from one given a different name.
Compare `projection` with the requested radial location. The classifier
also distinguishes the other radial locations, three parallel locations,
the source and other geometry. A match supports the endpoint on this
fixture. It does not establish the general construction rule.

For both checks, record execution, result retrieval, MP code and output
retrieval separately. A control needs MP code 2. Only a successful trial
with `trial_succeeded=true` permits its dependent switch or read. A
determinate trial rejection can leave later trials eligible only if SA
returns without a dialog or other stop condition. A missing measurement
leaves `fixture_comparison` inconclusive. A skipped or failed read cannot
establish absence. A completed plan alone proves no geometry. Keep only
counts, categories and flags in observations. Keep results separate by
target.

## Public relationship read

[Probe 60](https://github.com/spatialanalyzer/briosa/issues/616) checks the
[opt-in read](../operations/relationship-associated-data.md) through the public
server. Probe 56 recorded a worker observation. It did not exercise this route.
The plan below has no licensed result yet.

Review the plan without launching or connecting to anything.

```powershell
& $probe --phase public-api --dry-run --probe 60
```

1. Obtain separate approval for this check on SpatialAnalyzer `2026.1.0529.7`.
   Reserve exclusive use and a fresh disposable job. Use a new output directory,
   the reviewed fixture manifest and the matching confirmation flag from the
   public phase instructions. Verify the server, tool and harness revisions.
   Start one matching server with `--Briosa:Security:Operations:Profile=standard`
   and `--Briosa:SpatialAnalyzer:InteractionMode=Unchanged`. Confirm the activated
   SDK, connected application and execution readiness on that server.
   The default server watchdog allows 30 seconds after dispatch for each of
   these operations. It can terminate the worker and leave the server
   degraded while the harness is still waiting or after it has stopped.
2. Confirm the active scratch job and responsiveness at each of the
   [operator checkpoints](#operator-checkpoints). The harness pauses before
   and after each of the nine steps, for 18 confirmations on a complete run.
   Monitor throughout startup, execution and shutdown. On a license
   prompt, create `checkpoints\license-prompt-abort.signal`. On any other
   unexpected prompt, dialog or hang, create `checkpoints\operator-stop.signal`.
   Do not dismiss a prompt. Once either signal is detected the harness sends,
   starts and terminates nothing further. It waits at most 30 seconds for
   pending work. A step still pending has unknown completion. Preserve the
   record, leave the application untouched and never repeat a stopped step.
3. Run only `--phase public-api --probe 60`. The nine calls count collections,
   create one collection, confirm the count rose by one, construct four
   coplanar points in one group, fit one plane to that group and read the
   relationship once with `allow_partial_results` set to `true`. The harness
   sends no association setter. Each control must succeed with MP code 2.
   Stop if any control fails or the read differs from the expected case.
4. Only after the harness passes, use the same server and scratch relationship
   for one packaged CLI `call` and one packaged MCP `briosa_query`. Set
   `allow_partial_results` to `true` in each request. Apply the same job,
   responsiveness and stop checks to each tool. Stop before the next call on
   any discrepancy. Do not retry a call to change its outcome.

For each read, require successful execution with MP code 2 and five ordered
retrievals. The type must be nonblank and the individual points must have
target names. Require exactly three refused getters for `point_groups`,
`point_clouds` and `objects`, all without data. A complete read leaves this
case unanswered. Both tools must report `output-getters-refused`. The CLI
must exit with code 0. MCP must name the three unavailable lists and set
`do_not_retry` to `true`.

Report the package identities, execution, MP code, getter categories and
limits for this target only. Keep raw tool replies, job data, names, counts
and the local records private. The harness compares the two counts in
memory and records each guard's decision. Discovery remains pending
until the evidence for this release has been reviewed.

## Unsigned radial check

[Probe 61](https://github.com/spatialanalyzer/briosa/issues/614) asks whether
the radial step accepts the unsigned axis names on SpatialAnalyzer `2026.1.0529.7`.
It has no licensed result yet. The signed X trial in session 7 has an unknown
outcome. Do not repeat it. Neither a frame copy nor a parallel projection
establishes a radial binding.

Review the plan offline.

```powershell
& $probe --phase worker --dry-run --probe 61
```

1. Obtain separate approval for this release, this plan and its time limit.
   Follow the worker preflight with the reviewed package and harness. Record
   their identities and confirm one matching SA instance, a fresh disposable
   job, exclusive use and no server or other SDK client. Never reuse a job
   from another probe. Leave the interaction mode unchanged.
2. Use only `--phase worker --probe 61` with the matching confirmation flag,
   worker path, fixture manifest, new output directory and harness revision.
   Confirm the active scratch job and responsiveness at both
   [operator checkpoints](#operator-checkpoints) for every step, including
   collection counts and destination reads. A complete run requires 30
   confirmations. Monitor startup, all fifteen steps and shutdown. For a license prompt
   create `checkpoints\license-prompt-abort.signal`. For any other unexpected
   prompt, dialog or hang create `checkpoints\operator-stop.signal`. Leave
   SpatialAnalyzer untouched. Never dismiss a dialog.
3. Require the collection count to increase by one. Check the source point
   and the perpendicular foot and normal of the oblique plane surface before
   the first trial. The plan uses a separate destination group for each axis.
   It sends `Z Axis`, `Y Axis` and `X Axis` in that order, using the radial
   step's `Axis` argument. It sends no signed name or parallel comparison.
4. For each trial require successful setters, `ExecuteStep` true, successful
   result retrieval and MP code 2. The flag `trial_succeeded=true` only
   permits the next read. Require the destination point to match the computed
   radial intersection for that axis. Its coordinate along the axis stays
   fixed and the other two scale together until the point reaches the plane.
   The check assumes the point keeps its source name. Failure to read that
   name cannot establish that no point was made.

Stop at the first failed control, missing prerequisite, unexpected answer,
signal or unknown completion. The default step timeout is 120 seconds.
After either signal the harness waits at most 30 seconds for pending work.
Keep any returned outcome. A step still pending has unknown completion.
No stopped step is repeated. On a stopped run the harness sends no worker
stop and does not force termination. Closing the pipe or exiting the parent
can still end the worker. Record residual processes and await the
maintainer's decision before any intervention.

Report each trial and its point read separately. Only a complete run with
all three radial matches supports these unsigned choices on this fixture
and release. Keep raw job data, names, coordinates and collection counts
private. The experiment cannot establish why the signed trial stopped.
Changing the shipped mapping needs separate compatibility review.

## Recorded sessions

| Date | Record |
| --- | --- |
| 2026-10-07 | [Licensed probe session on SA `2026.1.0529.7`](evidence/probe-277-2026.1.0529.7-2026-10-07.md). Both phases completed, with probes excluded through `--exclude-probe`. The record lists the open questions and follow-up issues. |
| 2026-10-25 | [Licensed probe session 2 on SA `2026.1.0529.7`](evidence/probe-session-2-2026.1.0529.7-2026-10-25.md). Both phases completed; probe 11 stalled public run 1 and was excluded from run 2. The record answers probes 2, 11, 17, 22, 24, and 25 and lists the follow-ups. |
| 2026-11-09 | [Licensed probe session 3 on SA `2026.1.0529.7`](evidence/probe-session-3-2026.1.0529.7-2026-11-09.md). Public run A stopped at `p30-vector-list` (`outcome-unknown-do-not-replay`); separately authorized rerun A2, public runs B and C, and worker run D completed. The record answers probes 26, 27, 29, 30, 31, 32, and 33 (probe 28 was not run) and lists the follow-ups. |
| 2026-11-26 | [Licensed probe session 4 on SA `2026.1.0529.7`](evidence/probe-session-4-2026.1.0529.7-2026-11-26.md). Public attempt 1 stopped at `p34-bspline` (`sa-modal-dialog-open`, watchdog) with one residual SDK process that later exited on its own; worker run R2 and public attempt 2 completed cleanly. Probe 34 measured the harness ladder and object lists under the 1 MiB worker budget; job-owned probe 34 steps, probes 35 to 37, both robot interface routes, and the tutorials were not run. |
| 2026-12-11 | [Licensed probe session 5 on SA `2026.1.0529.7`](evidence/probe-session-5-2026.1.0529.7-2026-12-11.md). Public run `P1-local` and worker run `W1-local` completed cleanly with no residual process. Records observations for probes 38, 39, 40, 41, 43, 44, 45, 46 (suffix and point-suffix steps), 47 (7 of 15 geometry-relationship cases), 48, and 49 (geometry-relationship summary steps); probe 42, probe 46's picture steps, probe 47's eight single-omission and empty-list cases, probe 49's feature check steps, and probe 50 were not run on this target. |
| 2026-12-13 | [Licensed probe session 6 on SA `2026.1.0529.7`](evidence/probe-session-6-2026.1.0529.7-2026-12-13.md). The two-filter selection passed on a fresh job. The record covers the frame-copy controls, Euler angles, highlight checks and relationship read, including stops and the untested projection and file layouts. |
| 2026-12-15 | [Licensed probe session 7 on SA `2026.1.0529.7`](evidence/probe-session-7-2026.1.0529.7-2026-12-15.md). The frame check (probe 58) verified each single-axis reversal. The monitor could not confirm server shutdown. The radial check (probe 59) stopped with an axis error dialog and an unknown outcome on the first shipped positive X trial. |
