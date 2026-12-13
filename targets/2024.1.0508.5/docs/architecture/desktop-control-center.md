# Windows Control Center

- Status: Accepted initial design; implementation tracked by #181 under #158.
- Decision date: 2026-09-15 (maintainer approved the proposal and implementation).

## Process boundaries

The exact-target product ships a .NET 10 WPF application behind the root
`Briosa.ControlCenter.exe` launcher, using
Windows Forms NotifyIcon for the notification area. It runs in the signed-in
user's desktop session. The public API host and SDK worker remain separate
processes. The controller never activates COM, executes MPs, or owns an SDK
adapter. Closing a window hides it; exiting the controller leaves the API host
running. API shutdown leaves SpatialAnalyzer open.

Each controller monitors one server instance. Interactive packaged API hosts
automatically start a hidden monitoring companion; `Briosa:Desktop:Mode=Disabled`
suppresses integration for CI and headless deployment. A controller-owned launch
selects Owned mode, suppresses a second companion, and starts only the API host.
SDK startup, attachment, and recovery remain explicit.

## Ownership and management

The server exposes a randomly named, current-user-only Windows named pipe.
Messages are versioned, length-prefixed, and bounded to 64 KiB. Every request
names the exact random server instance. Status is available to local monitors;
management additionally requires a 256-bit per-launch ownership credential.
The controller passes that credential through the child's environment, never
command-line arguments. The host removes the variables before launching workers
or companions. The credential is not logged, displayed, or exported.

The private adapter delegates SDK actions to the same existing lifecycle
coordinator used by the public gRPC services, with the same generation guards,
typed errors, identity gates, and recovery behavior. Public protobuf state is
serialized inside the private envelope. Routing desktop mutations through this
instance-bound channel avoids a check-then-call race if another host acquires a
previous host's public TCP port. Briosa Server 0.12.0 works with the existing
first-party 0.5.x clients.

A private StopServer request acknowledges the owner and invokes the host's
ordinary shutdown path. The existing supervisor closes admission and performs
bounded worker cleanup. The controller observes the exact owned process exit;
it does not infer shutdown from a lost pipe or force-kill processes by name.
The observation starts after the accepted reply and lasts the host graceful
shutdown bound from that reply's server information plus 5 seconds, or 45
seconds when the bound is absent, invalid, or beyond the local timer range. An
explicitly unbounded host is observed until the controller exits. The
controller reads the serialized state with a parser that ignores unknown fields,
so a later server's additions do not break it. A value it does not recognize in
a field it knows makes the whole reply not recognized, and the controller then
offers no action.
If shutdown cannot be confirmed, restart stops and reports the uncertainty.

Ownership receipts live under the current user's protected ControlCenter
directory. Reopening the matching distribution may reclaim controller authority
only by proving the original credential to that exact live instance. PID plus
creation time and executable identity are additional liveness checks, never
shutdown authority. External/client-owned servers have no controller credential;
their companion is read-only. This mechanism operates within Briosa's existing
trusted-local-process boundary and is not isolation from a malicious same-user
process or administrator.

## Observation and recovery

The controller polls cached/read-only state on a bounded interval. Only a current
running-host snapshot with both authoritative ready flags produces Ready.
Lost observation clears Ready and management controls and labels retained values
stale. Monitoring never sends an MP probe or creates another SDK client.

Connect delegates to the server's readiness path. Once the activated SDK matches,
the server runs one bounded probe to verify the execution channel and read the
connected SA version. Both identities can be verified with **Connection setup**
empty. The runtime observation of the connected SA version is unavailable until
the probe. Before then, discovery can already show a configured attestation.
A version recognized by the probe supersedes that attestation. The SA 2024
readiness probe passed a
[local licensed check](../testing/evidence/connected-sa-version-packaged-match-2026-12-02.md)
on a matching station on 2026-12-02 and stays **Provisional** until the vendor
confirms the format. A retryable
attachment fault leaves **Reconnect** available when the activated SDK matches
and the application can accept a connection. An attached generation rejected
by identity checks needs to be stopped before another attempt.

Recovery creates a disconnected SDK generation and never replays an MP.
Unknown command completion remains visible independently of restored
availability. A lifecycle timeout is reported as unconfirmed and is not
automatically retried.

## Activity and local data

Connection setup stores two independent, optional version/evidence-reference
pairs keyed by distribution path in the protected per-user directory. Editing
requires the selected host to be stopped. Saved pairs enter only future managed
host environments; empty pairs retain existing host configuration. A managed
host inherits environment variables from the tray process. Applying a change to
an inherited pair requires relaunching Control Center from the corrected
environment. References are removed from worker environments and excluded from
diagnostics/exports.
Observed versions take precedence over attestation for each identity, including
on a mismatch. If the probe succeeds and returns unrecognized text, the server
can use a matching connected SA fallback. A stale connected SA attestation
allows Connect so the probe can read the runtime version. Control Center directs
operators to correct SDK communication ownership after a runtime SA mismatch
and to review the optional fallback when the probe returns unrecognized text.
The controller never infers evidence from its own target or changes SDK
registration. Operators must recheck evidence when their SA environment changes.

The activity reader tails at most three files and 256 KiB per file, retains at
most 2,000 projected events, and accepts only schema-1 records for the selected
log instance and exact target. It handles partial writes and rotation. Unknown
events are omitted. Raw message text, exceptions, scopes, unknown properties, and
original records never enter the displayed or exported event model.

Support export explicitly projects version coordinates, manifest hash, safe
runtime state, stable codes, and recent curated events. It excludes the private
envelope, endpoint, paths, ownership receipts, configuration, environment,
credentials, raw exceptions, and command values, including unrecognized
version text from the readiness probe. Exports are operator-selected files;
no upload occurs. Existing server log retention continues to apply.

Preferences and ownership state are stored outside immutable product payloads
in `%LOCALAPPDATA%\Briosa\ControlCenter\2024.1.0508.5`. The directory grants access
to the current user and SYSTEM. Notifications are opt-out, transition-based,
deduplicated, and rate-limited. Start-at-login is deferred.

## Distribution and validation

### Desktop appearance

The maintainer requested consistency with Briosa Installer. The native Fluent
control styles, brand palette mapping, and vector measurement grid are adapted
from Briosa Installer's `BrandTheme.cs`, `MeasurementGrid.cs`, and `Styles.xaml`
(spatialanalyzer/briosa-installer#32), under Apache-2.0. Only application
namespaces/resource paths and target-local presentation details differ. The
artwork is brand v2 (Caliper b) from `spatialanalyzer/briosa-brand@v2.1.0`
(commit `705dbfc`), applied as in spatialanalyzer/briosa-installer#30: the app,
launcher, windows, and tray share the installer's void-tile ICO and its derivation
record. The header shows the brand's Control Center compact logo, added in brand
v2.1.0, with CONTROL CENTER set under BRIOSA at the wordmark's width. It is drawn
from the vendored SVG as native vector geometry at 172 logical pixels, so it stays
sharp at every display scale. The approved brand assets remain byte-exact, with
provenance and the Inter and Saira font licenses retained.

Control Center uses the installer's palette from the vendored brand v2
`colors.json`: void with a deeper sidebar in dark mode, and clean room with a white
sidebar and cards in light mode. Text uses the light and dark inks. Accents are link
blue with white text in light mode and cyan with void text in dark mode. A static
Scanline measurement grid with a vernier rule replaces the retired Layered Planes
background, and data grids use opaque surfaces. In Windows high contrast the grid
is removed and system colors take priority. The smoke harness checks the applied
tokens against `colors.json`, 4.5:1 text and 3:1 boundary contrast in both
palettes, the unscaled vector grid, and the vector header logo. Appearance can follow Windows or select
Light/Dark in Details & support; the choice persists outside the package. Compact
windows stack the status cards.

Extend the existing self-contained target-qualified ZIP with the controller and
desktop runtime. The existing installer verifies and stores the complete payload;
installation does not launch it. Updates remain separate immutable products.
The root launcher shares the host's core runtime; the WPF executable and its
desktop runtime are isolated under `desktop/` to avoid mixed framework DLLs.
An early per-instance announcement lets a monitor retain a failed startup,
including the documented exit code of a refused start;
a clean-exit marker removes automatic monitors after normal shutdown.
Inactive private instance records expire after seven days on subsequent launches.
An active controller can keep files in use; close it and stop its server before
repair/removal. Uninstall never stops an engineering application or SA.

Ordinary validation uses portable presentation/redaction tests, fake workers,
private-channel ownership tests, WPF layout/automation smoke checks, and packaged
process tests. No real-SA claim follows from those tests. Licensed integration
requires separately authorized exact-target evidence.
