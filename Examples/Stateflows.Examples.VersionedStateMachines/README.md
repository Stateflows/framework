# Versioned state machines and Minimal APIs

Two definitions of the same `DocumentPublishing` behavior run side by side.
Version 2 adds a review step without changing how existing version 1 instances
behave. Generated event endpoints, custom endpoints and HATEOAS links follow the
instance's selected definition version.

## Run

Requires the .NET 10 SDK. From the repository root:

```powershell
dotnet run --project .\Examples\Stateflows.Examples.VersionedStateMachines\Stateflows.Examples.VersionedStateMachines.csproj
```

Open [Scalar](http://localhost:5158/scalar/v1), or execute the requests in
[Stateflows.Examples.VersionedStateMachines.http](Stateflows.Examples.VersionedStateMachines.http)
in order. The OpenAPI document is at `http://localhost:5158/openapi/v1.json`.
Change the instance variables before repeating the walkthrough.

This development-only, single-process example uses `AddLegacyRuntime()` and
in-memory storage. No database or Orleans silo is needed. All instances disappear
when the process stops. There is no authentication; do not expose this demo
publicly.

## Definitions

```text
v1: Draft --Submit--> ReadyToPublish --Publish--> Published

v2: Draft --Submit--> InReview --Approve--> ReadyToPublish --Publish--> Published
                       |
                       +--Reject--> Draft
```

`Published` is an ordinary stable state, not a UML final state, so custom
endpoints remain available for inspection.

Both versions are registered before startup in
[DocumentPublishing.cs](DocumentPublishing.cs). This demonstrates definition
versioning, not runtime registration or instance migration.

## Selecting a version

Discover supported versions with `GET /stateflows/classes` or
`GET /stateflows/classes/stateMachines`. Both return entries such as:

```json
[
  { "type": "StateMachine", "name": "DocumentPublishing", "versions": [1, 2] }
]
```

The existing `type` and `name` fields are unchanged; `versions` adds sorted,
distinct definition versions. Discovery combines local and remote provider
information and refreshes it per request. With Orleans, remote information
reflects the latest cluster-discovery snapshot. An empty array means a provider
does not report versions, not that every version is accepted. The same field is
available on `/classes/activities`, `/classes/actions`, and `/classes/entities`
under the configured API prefix.

The route prefix is `/stateflows/stateMachines/DocumentPublishing/{instance}`.
Send the first event, for example `POST .../submit` with body `{}`, with:

```http
x-stateflows-behavior-version: 1
```

Omit the header to initialize with the newest registered definition (2).
Subsequent events without the header use the persisted instance version.
A supplied header must match that version; a mismatch is rejected with HTTP 409
before the event executes. Invalid, nonpositive and unregistered values are
also rejected.

`GET .../status` defaults to **no implicit initialization**. A version header
previews that definition without pinning a new instance. Use the first event,
`POST .../initialize`, or `GET .../status?implicitInitialization=true` to
initialize it. Inspect `metadata.definitionVersion`, `metadata.currentStates`,
and `links` in responses.

## Custom and generated endpoints

| Route suffix | Version 1 | Version 2 |
|---|---|---|
| `/status` | Generated status and version-aware links | Same shared route |
| `/submit` | Moves Draft to ReadyToPublish | Moves Draft to InReview |
| `/publish` | Publishes from ReadyToPublish | Requires approval first |
| `/approve`, `/reject` | Not mapped for this version (404) | Accepted in InReview |
| `/summary` | Shared custom snapshot with metadata and links | Same custom registration |
| `/policy` | JSON string from the V1 handler | Structured review requirements from a different V2 handler |
| `/direct-publishing` | Version-1-only custom policy | 404 |
| `/review-policy` | 404 | Version-2-only custom policy |
| `/review-checklist` | 404 | Custom endpoint available only in InReview |

Custom endpoints require an initialized instance. The shared `/summary`
registration reuses the same callback and is mapped once. `/policy` uses
different handlers and response contracts under the same public path.
`services.AddStateflowsMinimalAPIs()` enables dispatch by the actual instance
definition version before body binding, authorization, CORS, rate limiting, and
endpoint filters. Each native endpoint pipeline remains isolated. The version
header constrains selection; it cannot redirect an existing instance to another
version. Different CLR event/request classes sharing an endpoint name use this
same mechanism. Overlapping definitions within one version remain mapping errors.
If tenant resolution depends on middleware (including authentication), run that
middleware before an explicit `app.UseRouting()` so the version lookup uses the
same tenant as execution.

OpenAPI publishes one operation per method/path. Distinct body and response
schemas use `oneOf`, with `x-stateflows-behavior-versions` on alternatives.
**Version-specific shapes must be mutually exclusive**: overlapping shapes
(such as a V2 body that only adds optional fields) do not satisfy `oneOf`.
Identical schemas are shared rather than duplicated. The
`x-stateflows-version-operations` extension retains each version's full generated
operation, including parameter and security differences and user transformers.
Only branches included in a particular OpenAPI document contribute to its union.
The example's `/policy` responses are disjoint: a string versus an object.

Each OpenAPI operation describes its supported definition versions. Instance
operations document the optional `x-stateflows-behavior-version` header with an
integer enum containing only the versions supporting that endpoint: `[1, 2]`
for `/summary` and `/submit`, `[1]` for `/direct-publishing`, and `[2]` for
`/review-policy`, `/review-checklist`, `/approve`, and `/reject`.
Parameter descriptions also explain the `instance` identifier,
`implicitInitialization` (whose default varies by endpoint), and `stream`
(server-sent events rather than a non-streaming response), wherever applicable.

Follow `links` rather than treating the OpenAPI union of all versions as the
available operations for a particular instance. InReview adds the checklist
link; approval or rejection removes it. A route not applicable to the instance's
version or active state returns 404. A valid route whose event is not currently
accepted, such as publishing before approval, returns 409.

Version pre-checks and response snapshots are not atomic with a concurrent reset.
The standard reset/finalize endpoints remain enabled for experimentation; a full
reset clears the version pin.

## Dispatch without waiting for processing

Generated event/request endpoints accept `dispatchOnly` (default `false`).
With `dispatchOnly=true`, they call `IBehavior.DispatchAsync` rather than
`SendAsync` or `RequestAsync`. Requests do not return their eventual response.
`requestedNotifications` and notification-watch attributes are ignored; no
notification subscription or SSE connection is created.

| Parameters | Response |
|---|---|
| `dispatchOnly=true&stream=false` (default) | Standard envelope containing the dispatch result and `metadata.id` |
| `dispatchOnly=true&stream=true` | Empty body |

`EventStatus.Dispatched` returns **202 Accepted** in either mode, meaning
dispatch started, not that processing or initialization succeeded. Other returned
statuses retain their normal HTTP mappings. The envelope contains no response
payload, notifications, fresh state snapshot, or HATEOAS links: fetching a snapshot
could wait behind the work just dispatched. Query `/status` separately when needed.

This applies to generated CLR/payload events and requests, lifecycle and status
operations, entity field/projection operations, and activity input pins. Discovery,
notification/output subscriptions, and arbitrary custom handlers are unchanged.
For activity input pins, `sendAsStream` still controls runtime scheduling;
`stream` only selects the dispatch-only HTTP response format.

Version safety and authorization still apply before dispatch. Shared or
version-constrained routes, and requests supplying a version header, may need an
instance-version lookup first. Orleans serves a nonblocking definition projection;
the legacy runtime's safe precheck may wait behind current work. Dispatch-only
does not bypass that check or allow an endpoint from another definition version.

## Version-scoped endpoint configuration

[Program.cs](Program.cs) uses `ConfigureVersions` to describe the version-2 approval endpoint:

```csharp
app.MapStateflowsMinimalAPIsEndpoints(api => api.ConfigureStateMachines(machines =>
    machines.ConfigureStateMachine(DocumentPublishing.Name, behavior => behavior
        .ConfigureVersions([2], version => version.ConfigureEventEndpoint<Approve>(endpoint =>
            endpoint.ConfigureHandler(handler => handler.WithDescription(
                "Approves a document using definition version 2.")))))));
```

The selector accepts positive version numbers and snapshots the array. Nested
selectors intersect their selections; leaving a callback restores its previous
scope. Rules without a selector still apply to every version. This works for
all four behavior families, generated events, payloads, activity pins, entity
fields, custom endpoints, and default/standard instance categories.

Rules run independently per definition. `UpdateRoute` can rename an endpoint
only for selected versions, while `Disable` removes only those versions from
that endpoint. OpenAPI and HATEOAS reflect each resulting route's supported
versions. With `AddStateflowsMinimalAPIs()`, different conventions on a shared
instance route remain isolated behind version dispatch. Without that registration,
different pipelines fail mapping with an actionable error. Instance-list routes
have no target instance and cannot dispatch this way; keep their conventions
compatible or rename them.

Calling `Disable()` directly on a version selection disables that whole
definition's HTTP endpoints and hides its version from `/classes` responses.
A class with no exposed versions is omitted. Disabling an individual event or
custom endpoint does not hide the definition. These are HTTP exposure rules,
not changes to runtime registrations: omitting the version header still selects
the newest registered definition, even if its HTTP endpoints are disabled.

## Tests

```powershell
dotnet test .\Tests\VersionedStateMachines.IntegrationTests\VersionedStateMachines.IntegrationTests.csproj
```

The tests host this actual example and verify both workflows, shared and
version-specific custom routes, state-scoped links, header rejection, and
non-pinning status previews.
