# Briosa Control Center

The Windows package includes a notification-area companion and an on-demand
status window for SpatialAnalyzer 2026.1.0529.7.

For Server 0.14.0, prefer the .NET 0.8.0, JavaScript/TypeScript 0.8.0 or
Python 0.7.0 client for this SpatialAnalyzer release. These clients send
typed item references and require compatibility 4.1 or a later 4.x revision.
The .NET 0.7.0, JavaScript/TypeScript 0.7.0 and Python 0.6.0 clients also
work. They accept compatibility 4.0 or a later 4.x revision and can use
every value their object fields can express. See the
[upgrade guide](https://github.com/spatialanalyzer/briosa/blob/main/docs/development/contract-major-4.md)
for downloads, required inputs and rollback.

**Never repeat `ConstructTcpFixture` to recover its answer.** Object fields
cannot represent an item-only type such as TCP Fixture. With .NET 0.7.0,
JavaScript/TypeScript 0.7.0 or Python 0.6.0, the call can complete in
SpatialAnalyzer and still end with `DataLoss`. The newer clients can also
report a failure after the call completes. In every case the
fixture may already exist. Inspect the job before continuing. Do not repeat
the call after changing client or server versions.

For development builds, enable prerelease selection even when pinning
a server.

If you stay on Server 0.13.x or roll back to it, pin a client for this
SpatialAnalyzer release. Restore the server, worker and tools from one package.
Use [.NET 0.6.0](https://github.com/spatialanalyzer/briosa-dotnet/blob/c9235668a67d69c56d00354a42ef2e5ba141b0ce/README.md#breaking-changes-in-060),
[JavaScript/TypeScript 0.6.0](https://github.com/spatialanalyzer/briosa-js/blob/9a261b2402d01fb58a9428cf3aa016b6bedb95cb/README.md#changes-in-client-060)
or [Python 0.5.3](https://github.com/spatialanalyzer/briosa-py/releases/tag/v0.5.3).
Earlier 0.5.x clients remain supported. Rebuild .NET applications when moving
to 0.6.0 and check the supported Node.js versions before upgrading JavaScript.
CommonJS callers on JavaScript 0.5.3 must use dynamic `import()`.
Both client generations listed for Server 0.14.0 reject Server 0.13.x.

**Upgrade the Python client from 0.5.0 or 0.5.1 to 0.5.3.**
The earlier clients could silently send the wrong value for [eight enum choices](https://github.com/spatialanalyzer/briosa-py/blob/v0.5.3/targets/2026.1.0529.7/README.md#enum-corrections),
including `ObjectType.SURFACE`. Python 0.5.2 corrected those choices.
Python 0.5.3 keeps the corrections and improves startup diagnostics.
Check earlier results before deciding whether to repeat an operation.

With Server 0.13.1, .NET 0.5.2 and 0.6.0, JavaScript/TypeScript 0.6.0,
and Python 0.5.2 and 0.5.3 allow some inputs to be omitted.
Server 0.13.1 accepts `SetRelationshipAssociatedData` with one to four nonempty lists
and `ExtractGeometryFromPointClouds` without bounding points. With
Server 0.13.0, keep supplying all four lists to
`SetRelationshipAssociatedData`. Also supply bounding points to
`ExtractGeometryFromPointClouds`.

JavaScript/TypeScript 0.5.3 still requires all four lists and, for geometry
extraction, the bounding points.

Each server needs the worker from its own package. After an upgrade, enter
any fallback values again in **Connection setup**, which stores them
separately for each package directory.

## Open or start

- Start `Briosa.ControlCenter.exe` to start an owned API host in the background.
- Use `Briosa.ControlCenter.exe --show` to open the window first. Select **Start
  server** when needed. A matching running instance is reused for observation.
- An interactive packaged `Briosa.Server.exe` launch automatically starts a
  hidden monitor. This also applies to client-library launches. Its original
  launcher retains ownership, so the monitor cannot stop it or change its SDK.
- If the server refuses to start, the status names the reason, **Server startup
  failed · invalid configuration** or **Server startup failed · endpoint
  unavailable**, with the next step. A monitor shows the same reason for the
  server it watches. A server from an earlier release records no reason, so
  Control Center shows only that it stopped and where to look.
- Right-click the notification-area icon to open status, activity, copy the
  endpoint, or access actions permitted by ownership and current state.
- Windows may put the icon in the notification-area overflow. Its tooltip
  identifies the target and current status.

Closing the window hides it. **Exit tray application** leaves the API host running.
Reopen the same distribution to observe it again. **Stop server** stops the owned
API host and its worker; SpatialAnalyzer remains open.

## Become ready

Starting the API host does not start SpatialAnalyzer or its SDK. Open the
separately installed and licensed SpatialAnalyzer 2026.1.0529.7. In
**Overview**, select **Start server**, **Start SDK**, then **Connect**.
Briosa reads the activated SDK process version at runtime. Once the SDK version
matches, the readiness probe during **Connect** reads the connected
SpatialAnalyzer version and verifies that the SDK can run commands. When both
versions are verified and the probe succeeds, Control Center shows **Ready for
commands** with both **Connection setup** groups empty.

**Connection setup** has two independent optional fallbacks. Use the activated
SDK fields if Briosa cannot read the activated process version. Use the
connected SA fields if the readiness probe succeeds but returns version text
Briosa cannot recognize. With the server stopped, enter the version you verified
and a non-sensitive reference to your verification record, then save. Verify
which running SpatialAnalyzer instance owns SDK communication before entering
its version. Each fallback needs both a version and a reference, or neither.
Runtime version evidence takes precedence over saved evidence.

Evidence is stored privately per distribution and applied to future managed
server launches. It does not edit the installed package or another launcher's
server. Empty pairs preserve existing server/environment configuration. Recheck
saved evidence after changing SDK registration or the SA application. References
are not sent to the worker, logged, or exported.

If **Version mismatch** identifies an activated SDK mismatch verified at runtime,
stop the SDK and use the matching SA installation's
`SpatialAnalyzerSDK-register-server.bat` with administrator rights. This changes
COM registration for other SDK clients too. Briosa does not change it
automatically. Start a new SDK generation afterward.

If **Version mismatch** identifies a different connected SA release verified at
runtime, stop the SDK and make sure SpatialAnalyzer 2026.1.0529.7 is the first
eligible instance to open so it owns SDK communication. Start the SDK, then
connect again. The server can stay running.

If **Overview** shows **Version identity unavailable** for the connected SA
while the SDK is connected, check the server log for
`ConnectedSaVersionUnrecognized` (event 1204) for the current SDK generation.
That event confirms the probe succeeded but Briosa could not recognize the
version text. If you see it, independently verify which SpatialAnalyzer
instance owns SDK communication. If its release matches the target, stop the
server and save the version and its evidence reference in **Connection
setup**. If the probe failed or timed out, refresh **Overview** and follow its
recovery guidance.

For an operator-attested SDK or connected SA mismatch, stop the server and
correct the fallback at its source.

- For **Connection setup** or a server configuration file, clear or correct the
  version and reference there, then start the server again.
- For environment variables, clear or correct both variables in the launching
  environment. Choose **Exit tray application** and relaunch Control Center from
  the corrected environment before starting the server again. The tray process
  retains the environment it had when it started.

After changing fallback evidence, start the server again, start the SDK and
connect.

Only **Ready for commands** means that current execution readiness is established.
Inspect **Overview** for attachment, SDK/SA evidence sources and match states,
recovery requirements, and the latest observation time. **Status unavailable**
means retained details are stale; the controller does not keep showing Ready.

## Recovery and shutdown

- **Reconnect** retries a connection that failed before attachment when the SDK
  generation is still running, the activated SDK version matches, and recovery
  is unnecessary. Open SpatialAnalyzer 2026.1.0529.7 before selecting
  **Connect** or **Reconnect**. If attachment
  succeeded but the version checks blocked commands, follow the guidance in
  **Overview** before starting a new SDK generation.
- **Recover SDK** replaces a faulted generation without connecting or replaying.
  Correct competing-client/environment problems first, then connect explicitly.
- **Restart server** waits for confirmed owned-process shutdown before launching
  a replacement from the same distribution and startup configuration sources.
  Existing clients must establish a new runtime generation.
- A timed-out action is unconfirmed. Refresh before acting again; no lifecycle
  action or MP is automatically retried.
- Unknown command completion remains a separate incident even after readiness
  returns. Inspect SpatialAnalyzer before deciding whether a command should run
  again. Recovery does not undo or determine an earlier command's effects.

After the server accepts **Stop server**, Control Center waits for the owned
process to exit. The wait lasts the host graceful shutdown bound that the server
publishes (105 seconds at the defaults; see `HEALTH-AND-DISCOVERY.md`) plus 5
seconds. When a server publishes no usable bound, such as Server 0.10.0, Control
Center waits 45 seconds. When the host has no shutdown time limit, it waits until
the server exits or you exit Control Center. A wait that ends first leaves the
server as it is and reports the stop as unconfirmed.

The controller requests graceful shutdown and never kills an unowned process.
Windows logoff/shutdown may interrupt the session; do not treat that as confirmed
MP cancellation. Restart explicitly after establishing the intended environment.

## Activity and support

**Activity** renders curated metadata from the existing per-instance JSONL logs.
Use search, severity filters, pause, and **Jump to latest**. Select rows and use
Ctrl+C to copy them. Correlation IDs connect RPC observations with later execution
observations; an RPC timeout is not a terminal SDK outcome.

The viewer keeps a bounded recent history. Logs are best effort and can be lost
through crashes, quota limits, or provider failure. Missing logs do not establish
whether a command ran. File diagnostics can be disabled or inaccessible while
the API remains available.

Routine health reports while commands are unavailable appear as informational
readiness entries. Exceptions in health checks remain errors.

**Details & support** provides offline package diagnostics, endpoint copying,
notification preferences, an app theme selector, and a sanitized ZIP export.
Appearance matches Briosa Installer: select Windows, Light, or Dark; Windows
high-contrast settings take priority. Exports contain safe
version/state metadata and recent curated activity. They exclude endpoint
addresses, paths, configuration, credentials, raw exceptions, and MP values,
including unrecognized version text from the readiness probe.
Keep or delete exported files according to your own support-retention policy.

## Headless operation and packaging

Set `Briosa:Desktop:Mode` to `Disabled`, for example:

```powershell
./Briosa.Server.exe --Briosa:Desktop:Mode=Disabled
```

The equivalent environment variable is `Briosa__Desktop__Mode=Disabled`.
`Auto` is the default and only launches a companion when its executable is
present and the server runs in an interactive Windows session. `Owned` is
reserved for the controller's private launch handshake.

Use each Control Center with the server from its own package. Control Center
0.10.0 cannot read status from Server 0.10.1 or later, whose server information
carries fields it does not know, so it shows **Status unavailable**. Control
Center 0.10.1 and later ignore fields they do not know. When a field they know
carries a value they do not recognize, they show **Status not recognized** and
offer no action.

Keep the complete package together. Use the existing Briosa installer to acquire,
verify, repair, update, or remove it. If the installer does not list a release
yet, download and verify the ZIP from its release page. If a client starts
the server from that ZIP, select the extracted `Briosa.Server.exe` by
absolute path and allow `portable` scope. Clear any installation ID from the
client configuration when using an executable path.

Installation is inert. Each update remains a separate exact-target product,
and a running server is never replaced by an automatic update. Close the
controller and stop its owned server before removal.
Per-user preferences live outside the package under
`%LOCALAPPDATA%\Briosa\ControlCenter\2026.1.0529.7`; package removal preserves them.

The implementation has fake-worker and Windows package/UI coverage. The
[2026-09-15 local licensed check](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/testing/evidence/control-center-local-2026-09-15.md)
also exercised desktop connection and read-only commands against the exact target.
In a [2026-12-01 local licensed check](https://github.com/spatialanalyzer/briosa/blob/main/targets/2026.1.0529.7/docs/testing/evidence/connected-sa-version-packaged-match-2026-12-01.md),
a locally built package reached **Ready for commands** with nothing saved in
**Connection setup**. The SA 2026 readiness probe stays **Provisional** until the
vendor confirms the version text it reads.
Neither check establishes live fault-recovery behavior or compatibility with other SA releases.
