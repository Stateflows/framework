# Stateflows Dashboard example

The **Review desk** is a standalone ASP.NET Core development app with a browser
control panel and the Svelte/Skeleton inspection dashboard. It uses a loopback
Orleans silo with in-memory state and reminders. It needs no database, external
telemetry collector, or visualizer lab host.

## Run

From the repository root, with the .NET SDK and Node.js installed:

```powershell
.\Examples\Stateflows.Examples.Dashboard\Start-Dashboard.ps1
```

The script installs frontend dependencies when needed and starts the Review Desk
and a local Vite server. Dashboard and shared visualizer edits update in the
browser without restarting the .NET host. Backend edits still require a restart.
Press Ctrl+C to stop both processes.

Open [the review desk](http://127.0.0.1:5189). Enter the printed token in the
desk and in the [inspection dashboard](http://127.0.0.1:5190/stateflows/inspection/).
The dashboard remembers an accepted token across refreshes in the same tab.
If a restart changes the token, enter the new one when prompted.
The dashboard link in the desk opens the same watch-mode page.
Keep both tabs open. The desk calls the same token-protected Minimal APIs as
the dashboard. This example is local-only; don't expose it through a proxy.
Behavior state and active debugger sessions are lost on restart.

## Walkthrough

1. Select **RetailReview** in the catalog. It has one version, so it opens
   directly. Expand **Awaiting approval**, then its `do` operation to open the
   embedded checklist activity and select its nodes from the tree or diagram.
2. Click **Initialize** in the desk. Open **Instances** in the dashboard and
   select the desk's instance ID. Its current state is **Awaiting approval**.
3. Toggle **Before event processing** and arm the guard breakpoint on the
   approval transition in the diagram. Click **Approve $125** in the desk, then
   switch back within eight seconds. **Continue** releases the event pause and
   leaves both breakpoints armed, so execution can stop again at the guard.
   Use **Step** to stop at the next supported operation in the same execution.
   **Pause details** can show the allowlisted `approvalLimit`; the eventual
   current state is **Approved**.
4. Select **WholesaleReview** to see two versions. Version 2 uses the same
   checklist implementation as RetailReview but has its own registration.
   Wholesale desk events target the current version by default. On a fresh ID,
   **Initialize** followed by **Approve $1,250** leads to **Manual review**.

In **Instances**, the header picker also accepts a new ID. Opening that ID does
not initialize it. Open **API client**, choose an endpoint in Scalar's sidebar,
and send the request. Scalar automatically uses the dashboard access token you
entered when connecting. The example uses only APIs mapped by the dashboard package.

### Visualizer showcases

Open **ReleaseCoordination** for a composite state with a history point and
parallel quality and security regions connected by a fork and join. Open
**IncidentTriage** for a junction that separates critical incidents from
routine ones, and a choice that routes routine incidents to the response team.
Both have final states.

To walk through a live instance, pick the behavior and enter a fresh ID under
**Instances**, then send these events from **API client**. For direct calls, the
generated event paths are `/stateflows-dashboard/stateMachines/{name}/{instance}/{event}`;
send the dashboard token as a bearer token. Use `{}` for `initialize` and
`{"event":{}}` for custom events without data.

| Sample | Commands |
| --- | --- |
| `ReleaseCoordination` | `initialize` → `startChecks` → `pauseRelease` → `resumeRelease` → `passQualityCheck` and `passSecurityCheck` (either order) → `publishRelease` |
| `IncidentTriage` | `initialize` → `classifyIncident` with `{"event":{"critical":false,"securityRelated":true}}` (set `critical` for emergency, or set both flags to `false` for operations) → `resolveIncident` |

### Other demo behaviors

The catalog also includes `Receipt`, `StatelessReceipt`, `ReviewAudit`,
`ReviewCounter`, and `ReviewAssistant` (an AI agent with a fixed local reply,
no credentials or model service). Their generated operations are listed in the
dashboard's API client. `Receipt` and `StatelessReceipt` have no generated
operation for sending input tokens, and `StatelessReceipt` has no instance rows.
A pause before writing `ReviewCounter.count` can show the permitted requested
value, not a claim that the write has committed.

`Program.cs` shows the dedicated dashboard registration and OpenTelemetry
instrumentation. The dashboard correlates pauses with trace IDs when available.
Trace collection starts paused; Resume records execution spans and snapshots of
events and event headers. Selecting an execution displays those snapshots.
The example uses the core no-op obfuscator, so values are not masked; replace
`IStateflowsObfuscator` before recording sensitive application traffic. The
transport HTTP request snapshot is excluded. Clear removes the host's traces
without changing Pause/Resume. Full replay is not implemented.
