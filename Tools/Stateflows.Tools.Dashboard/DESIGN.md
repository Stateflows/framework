# Stateflows Dashboard: clean-slate design

**Scope:** Browse registered definitions, find existing instances, and debug a live instance. Start the dashboard implementation over; keep token authentication from the preview, not its screens, navigation, or session model. Use Svelte and Skeleton. The existing visualizer is a separate renderer: reuse it for state and activity diagrams without changing layout or transition routing. The Angular dashboard and visualizer lab are out of scope.

**On hold:** Token recording, full replay, historical state reconstruction, and exports from capture. A live pause snapshot is not a recording. Trace collection now includes obfuscated execution-input events and event headers, but does not implement full replay. The UML group overview, communication overlays, and telemetry overview remain outside this navigation scope.

**Frontend convention:** Use components from `@skeletonlabs/skeleton-svelte` wherever they fit. Load Skeleton's component stylesheet and use its default styles across the dashboard, including segmented controls and tree views. Do not add custom CSS or override component styles. For native HTML without a matching component, use Skeleton utilities and presets; use Tailwind utilities for page layout. The structure tree keeps its Stateflows-specific icons alongside text labels, and diagrams keep the shared visualizer's own rendering.

## Navigation

The dashboard shell uses the full viewport width with no centered maximum-width container. Give the diagram most of the available space. On narrow screens let users switch between panes without losing selection. Each view is addressable and supports browser back/forward. The route restores the registration and version breadcrumbs and the instance picker. Links never contain the access token or inspected values.

The landing page links to **Behaviors** and **Traces**. Traces provides an
opt-in, initially paused, bounded execution history. Opening one dashboard trace
shows a causal tree of nested execution attempts and operations, with a sequence
diagram for an execution and the matching definition for an operation. The
details pane follows the operation or a selected diagram element. Data arrives
live; incomplete observation, pause boundaries, and eviction must not be
presented as complete history. The sequence uses recorded delivery evidence,
not shared trace IDs or timestamp proximity, to distinguish a dispatch from an
observed receipt. Dashboard span and trace IDs are independent of OpenTelemetry;
missing parents remain explicit, and operation timing includes debugger pauses.
Sequence execution bars run from observed starts to endings on an
observation-order axis, not a duration scale. Overlapping activations on one
lifeline are offset; missing endings and collection interruptions remain
explicit. Bars, arrows, and participant headers are selectable by mouse or
keyboard and update the details pane. A selected activation or observed receipt
also selects its tree execution and reveals any collapsed ancestors. Participant
and unreceived-message selection does not imply an execution or causal link.
Keep the sequence viewport constrained to the available pane height and reserve
its horizontal scrollbar at the visible bottom. Group participant lifelines by
recorded, authorized runtime ownership. Groups begin expanded; collapsing
projects boundary communication onto one group lifeline, hides and counts
internal messages, and preserves original endpoints for inspection. Keep
collapse state through live updates and operation selection within a trace;
tree selection can reveal a hidden execution's group. Missing or conflicting
ownership must not be inferred from naming or execution-parent links.
Execution selection shows its obfuscated event contents and event headers in
the details pane, subject to value-read authorization. The no-op default
obfuscator does not mask data; host policies can inspect CLR member attributes.
The transport HTTP request snapshot is excluded. Clear removes the host's whole
trace store without changing Pause/Resume and requires live-control permission.
Dashboard command buttons use icons alongside their text labels.

| View | Breadcrumb example | Contents and navigation |
| --- | --- | --- |
| **1. Behaviors** | `Stateflows Dashboard` | Show a single list of **root** behaviors grouped by registered type, with one row per version. Each row shows the version badge and number of authorized instances, or indicates partial or unavailable discovery. Embedded registrations appear only at their hosting sites. An AI agent retains its registered type even though it uses the action execution model. Each row opens its version directly. |
| **2. Version workspace** | `Stateflows Dashboard › ReviewProcess v2` | The behavior breadcrumb combines the type icon, name, and version badge. A segmented control beside it switches between **Definition** and **Instances**. The former is read-only. The latter lists existing instances of this registration and version. Select an instance to open its own view. |
| **3. Instance workspace** | `Stateflows Dashboard › ReviewProcess v2` | The header combobox shows `order-1842`; there is no separate instance breadcrumb. Show the current instance state and live debugging controls. The behavior crumb returns to **Instances** for that version. Distinguish an unavailable snapshot, an instance that no longer exists, and a version change; never silently highlight another version's diagram. |

## Definition tab

For **actions and AI agents**, show registered configuration when available: implementation, invocation contract, declared input/output types, and configuration flags. Show unavailable fields explicitly; do not invent a process graph, inspect delegates, or expose credentials, prompts, or arbitrary service configuration.

For **state machines, activities, and entities**, use three coordinated panes:

```text
Stateflows Dashboard › State machines › ReviewProcess › v2    [ Definition ] [ Instances ]

Structure                   │ Diagram                                   │ Selected element
ReviewProcess               │                                           │ Approval guard
├─ Review                   │  Review ── Approve [eligible] ──► Done    │ Trigger: Approve
│  └─ do: ReviewPreparation│                                           │ Registered handler: Eligibility
│     ├─ Validate           │                                           │ Destination: Done
│     └─ Normalize          │                                           │
└─ Done                     │                                           │
```

| Type | Structure and diagram |
| --- | --- |
| **State machine** | States, regions, lifecycle operations, transitions and guards in their owning context; state diagram for the selected machine. |
| **Activity** | Scopes, nodes, pins and flows; activity diagram for the selected activity. |
| **Entity** | Fields, mutations, queries and projections; a schema diagram of the registered members. Show relationships only when the registration establishes them. |

**One selection across all three panes.** Selecting a tree item reveals and highlights its counterpart in the correct diagram; selecting a diagram element expands the relevant tree ancestors and selects its counterpart. The details pane follows either action. Use versioned registration and element IDs, not labels. Provide keyboard navigation in the tree. If an element has no graphical counterpart, keep it selectable in the tree and explain the gap; a diagram error must not block the tree or details.

**Behavioral groups.** Recursively expand children at the exact embedding points: a state's `do` operation, an activity node, or another hosting element identified by the registration. Opening a child changes the middle pane to that child's diagram or action configuration; the tree stays rooted at the original behavior. Diagram links at the hosting site do the same and select the child in the tree. Navigating back to the host reveals the hosting element. If two parents embed the same implementation, show two distinct registrations, each with its own entry and inspector. Do not guess a child version, treat a message peer as an embedded child, or infer runtime child identity from its name.

Entities registered at behavior scope appear directly under their registered parent class. This ownership metadata does not identify a parent version or a runtime child instance.

## Instances tab and current state

List all existing, authorized instances of the **selected registration and version**, including idle instances; do not substitute a list of recently observed IDs or a known-ID form. Show instance key (including a distinct default-instance label), status when available, and any freshness or coverage limits. Paginate the view; distinguish **no instances**, **discovery unavailable**, and **partial results**. Do not create or initialize an instance just to discover or inspect it.

Start with existing runtime and storage interfaces. `IStateflowsStorage.GetAllContextIdsAsync` and the current Minimal API implementation provide class-scoped persisted IDs; the IDs do not include a definition version. Resolve the version through a safe, non-initializing runtime status read when needed, with bounded work; never assign the selected version by assumption. If a provider cannot safely establish the version or enumerate its whole scope, surface that explicitly. For actions and AI agents configured as stateless, show no instance rows and explain that they do not maintain persisted instances. Do not list transient executions as instances or show a misleading generic empty state.

The instance workspace shows the latest supported runtime status with its observation time: active states for a state machine; execution or node status for an activity where exposed; invocation state for actions and AI agents; and authorized entity state where available. Do not present the last observed operation as the complete runtime state. While paused, read the debugger's detached snapshot rather than making a status request that could queue behind the pause.

The header opens Scalar's request/response editor in a dashboard-wide Skeleton floating panel with Skeleton tabs. Opening an instance client adds a tab; New client adds another independent client for the active tab's scope. Each tab keeps its registration, version, instance, request edits, responses, and sidebar state across tab switches and dashboard navigation. Closing the window hides it without discarding clients; the global API clients button reopens it from any view. Closing a tab disposes that client. Tabs last for the current page session, not across reloads. Use Scalar's own endpoint sidebar, filtered to the tab's registration and version, and prefill the instance ID without creating the instance. Successful calls refresh the runtime snapshot only when that same instance workspace is visible. The window remains usable while inspecting traces.

## Live debugging

```text
Stateflows Dashboard › State machines › ReviewProcess › v2 › order-1842
Paused before Approval guard · auto-resumes in 8s      [Step] [Continue] [Detach]

Structure                   │ Current state / paused location            │ Operation and allowed values
```

- Debugging is available in the **instance workspace**, not the catalog or version workspace. Arm any combination of supported breakpoints from the diagram, selected element details, or the before-event/invocation control. Each breakpoint can be toggled independently without detaching. Trigger the behavior, then use **Step** and **Continue** in the header or **Detach** in the status row. Pause details and authorized values are available from the status row.
- A breakpoint can be armed before the selected instance is initialized, without initializing it, or while it runs another version. A breakpoint only matches execution of the workspace's registration version. State entry/exit and transition evaluation/execution are breakpoint boundaries even without user-defined handlers. Activity nodes and flow activation are also boundaries; a presentation-only region or synthetic UML connector is not.
- **Step** releases the current pause and stops at the next supported boundary in the **same execution attempt**. Report when that attempt ends, times out, or cannot be safely correlated. Never stop a different delivery or parallel attempt as a substitute. **Continue** releases the current pause and leaves every breakpoint armed, including the one just hit. If a pause expires, that attempt runs without further stops; the breakpoints remain available for future attempts until the lease ends.
- State entry and exit can stop at the whole-state boundary or before an individual registered action. Step visits each action in execution order. A state `do` breakpoint stops immediately before the parent dispatches initialization or finalization to the hosted behavior, not inside the hosted behavior. Highlight the paused element or operation without changing the inspection selection.
- Use an authenticated SSE connection to push the current session snapshot and subsequent changes. Reconnect with the bearer header and receive the latest snapshot; this is not a history of debugger transitions. Keep breakpoint edits and execution commands on authenticated HTTP routes. The browser only updates the countdown locally; it does not poll debugger state.
- The open instance workspace sends an authenticated heartbeat every 30 seconds. Each heartbeat gives the existing session another two minutes without extending any execution pause. Reloading reconnects to the saved session and renews it if it is still active; closing the page stops renewal. Detaching or losing the lease clears the saved session ID.
- Support each behavior family at its real boundaries: state-machine guards/effects or lifecycle hooks, activity nodes or flow operations, action and AI-agent invocations, and awaited entity operations. An invocation boundary is not stepping inside an arbitrary delegate, model call or tool.
- Live control is off by default and initially for opted-in development hosts. Keep one controller per instance, leased, time-bounded pauses, and out-of-band commands bound to the current pause ID. Expiry, detach, or host shutdown releases execution. Audit control operations without logging values.
- The Instances tab is not an entry point for stateless invocations. How to attach to those invocations is outside this navigation design; do not create synthetic instance rows to offer debugging.
- Inspect only host-allowlisted, typed, bounded values available at the pause boundary. Use existing typed context access and entity operation observations where safe. Distinguish a requested value from a persisted value. Do not enumerate arbitrary keys, run getters or projections to populate the inspector, reflect over a live object, or put values in telemetry, logs, or URLs.
- Outside a pause, entity current-state reads are limited to separately opted-in, readable persisted scalar fields. They are individual observations, not an atomic snapshot.

## Implementation boundaries and acceptance

- **Hosting and authorization:** `UseStateflowsDashboard()` owns the generated behavior API group and its OpenAPI document. Scalar attaches the dashboard session credential automatically, only to same-origin requests to that API group. The credential is an operator credential; narrowing the sidebar is not authorization. Keep inspection's tenant, instance and controller access checks server-side, and filter embedded definitions as well as root entries.
- **Existing interfaces first:** Use definition visitors, behavior and family observers/interceptors, and exception hooks for safe metadata. Keep OpenTelemetry for trace correlation when available, not for authoritative discovery or live control. If a requirement needs a framework API change, document the exact gap and get explicit approval before changing any framework API.
- **Acceptance:** Verify root-only grouping, direct version navigation, version-scoped instance counts, and browser navigation. Verify both directions of tree/diagram selection across a nested group and separate registrations for shared implementations. Verify existing-instance discovery does not initialize anything. Exercise pause, same-attempt Step, Continue, and safe release on expiry in each supported family, including action-backed AI agents when installed. Verify that an unavailable provider or hook produces an explicit limitation rather than a fabricated result.
