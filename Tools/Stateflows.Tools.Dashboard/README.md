# Stateflows.Tools.Dashboard

Angular SPA dashboard for Stateflows, served by the host application via `UseStateflowsDashboard()`.

## Svelte inspection preview

To try the dashboard without the visualizer lab, run the
[standalone Review desk example](../../Examples/Stateflows.Examples.Dashboard/README.md)
from the repository root:

```powershell
.\Examples\Stateflows.Examples.Dashboard\Start-Dashboard.ps1
```

The separately registered Svelte + Skeleton dashboard follows [DESIGN.md](DESIGN.md).
It does not replace or remap the Angular dashboard. It lists root registrations by
type, selects definition versions, shows synchronized structure and diagrams, and
lists existing instances by version. An opted-in development host can debug an
instance with independently editable breakpoints, same-attempt Step, and
Continue that keeps all breakpoints armed. Live updates use authenticated SSE
instead of browser polling. Opt-in trace collection powers the Traces workspace
and captures obfuscated execution input and event headers. Token recording and
full replay remain on hold.

Build the dashboard and its bundled visualizer from the repository root:

```powershell
npm --prefix Tools\Stateflows.Tools.Dashboard\Dashboard.Svelte ci
npm --prefix Tools\Stateflows.Tools.Dashboard\Dashboard.Svelte run build
```

Run the development host with an explicit local token (at least 24 characters).
This bypasses the optional external definitions so the built-in examples can run
independently:

```powershell
$env:Inspection__Token = [guid]::NewGuid().ToString("N")
$env:Inspection__Token
dotnet run --project Tools\Stateflows.Tools.Visualizer.DevHost --launch-profile Visualizer "-p:LifecareProject=" -p:GeneratePackageOnBuild=false
```

Open `http://127.0.0.1:5167/stateflows/inspection`, enter the token, and select
`ReviewProcess`. Initialize an instance via `POST /api/demo/machine/{instance}/initialize`,
then find it under **Instances**. Arm a breakpoint and send
`POST /api/demo/machine/{instance}/approve` to try Step and Continue. The lab's
demo authentication is loopback-only; the original lab itself is not an
authenticated service and must not be exposed outside local development.
To build and run the experimental lab UI itself, see the
[visualizer lab guide](Dashboard.Svelte/visualizer-lab/README.md).

For host integration, call `AddDashboard()` and `AddDashboardInspection(options)`
inside `AddStateflows`, then call `app.UseStateflowsDashboard()`. Set
`Stateflows__Dashboard__AccessToken` to a random base64url or hexadecimal token
of at least 32 characters. Use HTTPS outside loopback and treat the token as an
operator credential: it grants access to the package's generated behavior APIs.
The host can require additional authorization through `AuthorizationPolicyName`
and the inspection read/live policies. A policy that needs a separate host
identity should explicitly name its authentication scheme. Set the tenant/behavior access callback
to control what inspection exposes.
For catalog filtering the callback receives a class with an empty instance key.
Live controls are only available in development and must be enabled explicitly.
Set `InspectionOptions.EnableTraceHeaders` to opt in to dashboard trace header
propagation without enabling recording or live debugging. A trusted integration
can supply `TraceHeaders.TraceId` (a nonempty GUID) to continue a trace and
`TraceHeaders.ExternalActorId` to identify its immediate sender. Resolve these
at the application boundary. `TraceHeaders.ParentSpanId` can link an incoming
execution to an existing dashboard span; it requires a trace ID. The dashboard's authenticated behavior endpoints
accept `x-stateflows-dashboard-trace-id`, `x-stateflows-dashboard-parent-span-id`
and `x-stateflows-dashboard-external-actor-id`
when propagation is enabled. Other
Stateflows API mappings can opt in using
`app.MapStateflowsMinimalAPIsEndpoints(api => api.UseDashboardTraceHeaders())`
where callers are trusted to supply those IDs. An external actor ID is at most
128 ASCII letters, digits, or `-_.:`. These headers do not authenticate a caller.
When an opted-in endpoint opens a notification watch, the dashboard captures
its external actor for that watch. Callback sends inherit the trace of the
delivered notification, not the request that opened the watch. Notifications
published on behalf of a parent or owner keep that publisher for routing and
carry the originating behavior separately in `TraceHeaders.PublishedBy`.
`EventHeaderNames.DeliveryId` identifies a
delivery independently of event identity and deduplication.
Set `EnableTraceCollection` as well as `EnableTraceHeaders` to enable the
trace list and workspace. Collection starts paused and can be
resumed or paused by a caller authorized for the live policy. Controls affect
the whole host, not only the current tenant or browser. Pausing mid-execution
leaves its captured execution incomplete. **Clear** deletes all traces in the
host's store without changing collection state. It requires the live policy,
not just read access, and is not restricted to the current tenant. In-flight
attempts captured before a local Clear cannot append further operation data.
The default store is in-memory and
per host; its `TraceEntryLimit` defaults to 50,000 entries. Old entries are
evicted first, and oversized entries are dropped. Captured event/header data is
limited to 64 KiB per execution and 64 MiB retained in the default store;
oversized captures keep execution metadata with an explicit unavailable status.
A limit cannot guarantee a
particular retention period under every workload. The dashboard warns when data
is lost. Traces can remain incomplete because of paused collection, unavailable
observations, authorization filtering, or multiple hosts. Execution and operation
spans nest using recorded dashboard-owned parent IDs, independently of
OpenTelemetry. Missing parents remain visible rather than being inferred.
Operation duration includes time spent at debugger boundaries. Execution details
show the event and event headers as captured before processing, not final state
or a replay recording.

The sequence diagram uses observation-order spacing, not an elapsed-time scale.
Execution bars connect observed starts and endings; overlapping executions on
the same lifeline use offset bars, including self-calls. Dashed bars identify
running or incomplete executions; an interrupted bar stops at the observed
collection pause. Bars, message arrows, and participant headers support mouse
and Enter/Space selection and show contextual details. Selecting a bar or
observed receipt selects and reveals its execution in the tree. Unreceived
messages and participants remain inspectable without inventing an execution.
Recorded execution durations are shown in details, not inferred from bar height.
The diagram scrolls inside the visible pane, with a horizontal scrollbar reserved
at its bottom even for a long history. Behavioral groups use authorized runtime
owner identities, not name prefixes, shared instance keys, or call relationships.
Groups start expanded. Collapsing replaces member lifelines with one group
lifeline, hides/counts internal messages, and preserves every observed incoming
and outgoing message. Their details retain the actual source and recipient.
Group collapse survives live arrivals and operation inspection within the same
trace. Selecting a hidden execution from the tree reveals its group. Older
traces without ownership metadata stay ungrouped; conflicting ownership is
reported rather than guessed.

Capture uses `StateflowsJsonConverter.SerializeObfuscatedPolymorphicObject` with
the DI-resolved `IStateflowsObfuscator`. The default `NoOpStateflowsObfuscator`
leaves values unchanged: it is **not a privacy policy**. Hosts can replace it:

```csharp
services.AddSingleton<IStateflowsObfuscator, CustomStateflowsObfuscator>();
```

`Obfuscate(object? value, MemberInfo? member)` receives CLR property/field
metadata for attribute-based policies, including nested members. Roots and
collection values have no CLR member. Return a replacement without mutating the
input. The converter also exposes `SerializeObfuscatedObject` without CLR type
metadata. Both methods take the obfuscator explicitly; existing serialization
methods are unchanged. No obfuscation attributes or masking policy are imposed.
Capture stores only obfuscated, detached JSON; failures never fall back to
unobfuscated data. The HTTP-context request snapshot header is excluded so raw
HTTP credentials, cookies, and body are not incidentally copied into traces.
Other event contents and headers can contain sensitive data; configure your
obfuscator before recording real application traffic. Viewing captured data
requires `CanReadValues` in addition to normal trace visibility.

Hosts may register their own singleton `IDashboardTraceStore` before
`AddDashboardInspection` to replace the in-memory store. A shared
implementation must provide thread-safe append, clear, snapshots, and change notifications
across hosts and apply its own retention policy. Collection controls remain
local to each host. No shared or persistent provider is included.
`AddOpenTelemetry()` can supply existing trace data for correlation; the example
host enables it with inspection. Runtime value inspection is off by default: the host
must allow the caller through `CanReadValues` and configure typed
`InspectionValueRule` entries. `EntityField` authorizes a regular read of a
registered readable scalar only when the instance is not paused. Pause values
are bounded and detached from the runtime.

`UseStateflowsDashboard()` maps the generated behavior APIs under
`/stateflows-dashboard` and publishes their protected OpenAPI document. No
application API mapping is required. Specialized inspection reads and debugger
controls remain under `/stateflows/inspection/api/v1`. Scalar uses the selected
registration and version to narrow the sidebar and automatically applies the
dashboard session token only to same-origin generated behavior API requests.
Filtering the sidebar does not change server-side authorization.
The API-client window stays open across dashboard navigation, including Traces.
Opening an instance API client adds a Skeleton tab; **New client** adds another
client for the active tab's scope. Tabs keep independent request/response state
until closed or the page is reloaded. Closing the window only hides it; the
global **API clients** button reopens it without losing tabs.

Run `npm run test:inspection` from `Dashboard.Svelte` with the Review Desk example running
and the same `Stateflows__Dashboard__AccessToken` available in the test shell. Run `npm run
test:browser` in the same environment with Playwright Chromium
installed, or set `INSPECTION_CHROMIUM` to a compatible Chromium executable.

## What is included

- C# extension methods:
  - `AddDashboard(...)`
  - `UseStateflowsDashboard(...)`
- Angular app scaffold under `Dashboard/`
- Runtime static-file serving at `/stateflows/dashboard`
- Manifest endpoint at `/stateflows/dashboard/manifest`

## Host registration

```csharp
builder.Services.AddStateflows(b => b
    // ... your stateflows setup
    .AddDashboard()
);

var app = builder.Build();

app.UseStateflowsDashboard();

app.Run();
```

## Build SPA

Run from `Tools/Stateflows.Tools.Dashboard/Dashboard`:

```powershell
npm install
npm run build
```

Build output is generated in:

- `Tools/Stateflows.Tools.Dashboard/Dashboard/dist/stateflows-dashboard`

## Publish SPA with host

Copy the built browser files into a `Dashboard/` folder in the host project output.

At runtime, `UseStateflowsDashboard()` serves:

- static files from `<entry-assembly-dir>/Dashboard`
- SPA fallback for client routes (`/stateflows/dashboard/{**slug}`)

## Notes

- The SPA expects the Stateflows Minimal APIs under `/stateflows`.
- If you customize API prefix in Minimal APIs, update `src/app/core/services/stateflows-api.service.ts`.
