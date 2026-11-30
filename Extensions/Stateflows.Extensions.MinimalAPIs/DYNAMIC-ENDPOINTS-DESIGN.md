# Runtime updates to Stateflows Minimal API endpoints

Status: proposed design; not implemented. Analysis is based on the current working tree and ASP.NET Core 10.

## Goal and scope

Allow a running host to expose endpoints for newly available Stateflows behavior definitions without restarting or interrupting existing requests. Keep the existing startup mapping and its behavior unchanged unless runtime updates are explicitly enabled.

The first supported update should be **additive**: add a new behavior class and its endpoints, while existing classes, versions, routes, and runtime dependencies remain unchanged. Removing or replacing behavior definitions, updating an existing class to a different version, loading arbitrary assemblies, changing the dependency-injection container, and distributed transactions across hosts are out of scope for the first release.

An endpoint-only refresh and runtime behavior registration are distinct capabilities. The former can be prototyped independently; a complete feature needs both. A new route is not useful unless the corresponding behavior is registered, executable, and discoverable by the runtime.

## Current behavior

- [`MapStateflowsMinimalAPIsEndpoints`](DependencyInjection.cs) visits the registered definitions and maps discovery, standard, event, pin, payload, and custom endpoints using `MapMethods` and route groups. Configuration visitors are also run while mapping. The method documents that definitions must be registered before mapping.
- Endpoint generation is not just a list of paths. Visitors attach handlers, endpoint filters, authorization and other conventions, metadata, OpenAPI information, and HATEOAS links. For example, [`EndpointsBuilder`](Classes/EndpointsBuilder.cs) configures custom endpoint metadata and filters, and [`ActivityVisitor`](Visitors/ActivityVisitor.cs) combines compatible pins from all registered versions.
- Version-specific endpoints and HATEOAS links use the selected definition version; links also respect version-specific lifecycle availability. Like the endpoint version pre-check, a response snapshot is not atomic with a concurrent reset.
- The default ASP.NET Core 10 Minimal API route data source returns `NullChangeToken`; adding another `MapMethods` call after its endpoints have been consumed does not invalidate routing's cached matcher. Re-running the complete Stateflows mapping on the live builder would also add discovery and existing behavior routes again, risking ambiguous matches. See the [ASP.NET Core 10 route data source](https://github.com/dotnet/aspnetcore/blob/v10.0.0/src/Http/Routing/src/RouteEndpointDataSource.cs).
- The registries expose registration methods, but their implementation is not a concurrent runtime catalog. For example, [`ActivitiesRegister`](../../Core/Stateflows/Activities/Registration/ActivitiesRegister.cs) and [`StateMachinesRegister`](../../Core/Stateflows/StateMachines/Registration/StateMachinesRegister.cs) mutate ordinary dictionaries, track current versions separately, and enumerate them in visitors. Concurrent mutation and visitation or provider lookups are not safely coordinated.
- [`AddStateflows`](../../Core/Stateflows/DependencyInjection.cs) builds registrations and payload definitions during service configuration. Some services for a behavior kind are added only when that kind is configured. [`ActionsDependencyInjection.Build`](../../Core/Stateflows/Actions/ActionsDependencyInjection.cs) builds action models at startup; [`ActionsRegister`](../../Core/Stateflows/Actions/Registration/ActionsRegister.cs) also caches supported class types. Adding a definition to an existing register alone is therefore not a complete runtime registration protocol.
- [`PayloadsRegister`](../../Core/Stateflows/Payloads/PayloadsRegister.cs) rejects new payload definitions after its build step. Default-instance initialization and type mappings also have their own lifecycle. A first release should use existing payloads, registered services, and mappings; otherwise these facilities need explicit runtime-update support.
- Current endpoint generation still has a process-wide mutable `ApiRoutePrefix` in [`DependencyInjection`](DependencyInjection.cs), written by `SetApiRoutePrefix` in [`MinimalAPIsBuilder`](Classes/Configuration/MinimalAPIsBuilder.cs). Interceptors, custom endpoint registrations, and visitor HATEOAS dictionaries are now isolated per mapping or host. The remaining prefix can still cause links in another host to change.
- Local behavior providers declare `BehaviorClassesChanged` but their current implementations do not raise it on registration. The Orleans [`ClusterBehaviorProvider`](../../Runtimes/Stateflows.Runtimes.Orleans/Classes/Stateflows/ClusterBehaviorProvider.cs) does raise it for changes to discovered class names, but its discovery contains class/version capabilities, not the definition graph and endpoint metadata required by the mapping visitors. It cannot by itself drive complete endpoint generation for remote classes.

### Selecting an instance definition version

`/classes` and the per-family `/classes/{family}` discovery endpoints retain
their `type` and `name` fields and include a sorted, distinct `versions` array
aggregated from local and remote version-aware providers. An empty array means
version information is unavailable. Orleans remote metadata reflects the latest
cluster-discovery snapshot; discovery is not a guarantee of placement for every
advertised version in an incompatible deployment.

`IBehaviorClassEndpointsConfiguration.ConfigureVersions(int[], Action<...>)`
narrows endpoint rules to a definition-version set; nested sets are intersected
and callback scope is restored afterward. Endpoint generation applies rules
before merging compatible routes. Per-version renames create separate routes,
while different pipelines on a still-shared instance route require
`services.AddStateflowsMinimalAPIs()`. Its routing selector queries
`BehaviorInfo.DefinitionVersion` before native binding and middleware and retains
the selected endpoint's complete pipeline. Same-version collisions still fail
mapping. Instance-list endpoints cannot dispatch by instance version.
Orleans serves definition-only `BehaviorInfoRequest` projections without waiting
for an active activity firing, so shared streamed inputs remain responsive.
OpenAPI combines only branches included in each document into one operation,
using annotated `oneOf` schemas for distinct, mutually exclusive contracts and
retaining full per-version operations in `x-stateflows-version-operations`.
OpenAPI and HATEOAS describe the resulting route-version sets. A class-wide
version disable also removes those versions from class discovery (and removes
the class when none remain); individual endpoint disables do not.

The optional `x-stateflows-behavior-version` header is accepted both as an HTTP header on behavior endpoints and as an event header (`EventHeaderNames.BehaviorVersion`). Supply a single positive decimal integer identifying a registered definition. When an uninitialized instance is initialized, this selects its definition instead of the newest one. An existing pinned instance rejects an event specifying another version. Malformed, nonpositive, multiple, or unavailable versions are rejected (`EventStatus.Rejected`, HTTP 409).

Without the header, existing version-selection behavior is unchanged. A status request that disables implicit initialization may preview a requested definition without pinning the instance. A full reset clears the pin; a keep-version reset retains it. Stateless actions do not persist an instance version, so the header selects their definition per invocation rather than pinning it durably.

Streamed activity input routes enforce their supported versions at stream admission instead of issuing a blocking status request. A route/version mismatch on this path is rejected with HTTP 409; other version-specific routes return 404 when the route does not apply.

## Routing mechanism

ASP.NET Core supports changing endpoints through a custom [`EndpointDataSource`](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.routing.endpointdatasource) with a replaceable snapshot and an [`IChangeToken`](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.routing.endpointdatasource.getchangetoken) that signals invalidation. The composite data source listens to child tokens, and the routing matcher rebuilds from the changed endpoint collection. See [CompositeEndpointDataSource](https://github.com/dotnet/aspnetcore/blob/v10.0.0/src/Http/Routing/src/CompositeEndpointDataSource.cs) and [DataSourceDependentMatcher](https://github.com/dotnet/aspnetcore/blob/v10.0.0/src/Http/Routing/src/Matching/DataSourceDependentMatcher.cs).

Register **one stable Stateflows data source before startup**, alongside the application's other endpoint sources. On refresh, replace only that source's contents; do not mutate the live application's route builder or replace unrelated application endpoints. Keep discovery and generated behavior endpoints together in the Stateflows snapshot, so a rebuild replaces them rather than accumulating copies.

### Group support is essential

The current mapping accepts either an application or a route group. A dynamic source installed in a group must preserve parent prefixes and normal and final conventions, including authorization and endpoint filters. ASP.NET Core groups call `GetGroupedEndpoints`; the default implementation wraps already-built endpoints and is not necessarily equivalent to applying all group conventions while the original Minimal API endpoints are built.

Recommended approach: build each candidate with a fresh, isolated `IEndpointRouteBuilder` using the host's application services and `CreateApplicationBuilder`, retaining its generated child data sources as an immutable generation. The dynamic source delegates grouped materialization to those child sources with the supplied `RouteGroupContext`, rather than merely copying prebuilt endpoints. This lets the existing `MapGroup`/`MapMethods` machinery apply group conventions and binding/filter generation in their normal order. For root mapping, materialize from the same generation without an outer group. Never add child sources to the live route builder.

This approach must be proven with nested group prefixes, `RequireAuthorization`, group endpoint filters, `Finally` conventions, custom Stateflows filters, and OpenAPI metadata before it is treated as supported. Group conventions and interceptor callbacks may run during materialization; the implementation must define their invocation lifecycle and not assume that arbitrary user callbacks are pure or safe to replay. Refer to [RouteGroupBuilder](https://github.com/dotnet/aspnetcore/blob/v10.0.0/src/Http/Routing/src/RouteGroupBuilder.cs) and [EndpointDataSource.GetGroupedEndpoints](https://github.com/dotnet/aspnetcore/blob/v10.0.0/src/Http/Routing/src/EndpointDataSource.cs).

## Proposed architecture

### 1. Opt-in host registration

Retain the existing `MapStateflowsMinimalAPIsEndpoints` startup-only path. Add a separate, clearly named opt-in mapping API and an application-facing refresh/registration service. Exact public names and return types should be finalized during implementation; a conceptual usage is:

```csharp
// Illustrative API, not existing code.
app.MapDynamicStateflowsMinimalAPIsEndpoints(options => { /* existing endpoint configuration */ });

await dynamicStateflows.AddBehaviorAsync(definition, cancellationToken);
```

The mapping API installs a source for that particular application or route group and captures host-specific configuration. Registration is invoked through trusted application code initially; do not expose an unauthenticated management endpoint. The implementation must reject multiple incompatible mappings or explicitly give each mapping its own configuration, source, coordinator, and lifecycle.

All service registrations, middleware, authentication schemes, endpoint filters, and behavior kinds required later must be configured before the host builds its service provider. Configuration changes after startup are not automatically reflected in the provider.

### 2. Versioned definition catalog

Introduce an immutable, versioned catalog snapshot spanning the runtime definitions and all data needed to generate endpoints. A serialized writer prepares a candidate from the last committed snapshot. Readers, including runtime providers and visitors, read stable snapshots rather than dictionaries being modified in place.

For the initial additive contract:

1. Validate that the class name is new, its behavior kind and dependencies are already supported by the host, and it references only available payloads, types, services, and mappings.
2. Build and validate the behavior definition using the same finalization and validation required at startup. Stage all side effects, including custom endpoint declarations and initialization information, in candidate-owned state. A failed build must not modify the live catalog.
3. Generate an endpoint candidate from that exact catalog snapshot, not by revisiting the mutable live registers. Preserve existing behavior version selection and endpoint-generation rules. Existing definitions are carried forward unchanged.
4. Validate the candidate before exposing it, then publish the runtime catalog followed by the endpoint generation. Existing routes must continue to refer to definitions with unchanged semantics, and the new runtime definition must be available before its routes can match.

The first release should exclude new default-instance initialization unless the scheduler and initialization state are made safely updateable as part of this protocol. Do not silently skip initialization.

The existing register interfaces may help build or visit definitions, but their current implementations must not be mutated concurrently as a shortcut. Account for all runtime readers, lazy caches such as `SupportedClassTypes`, provider class/version discovery, type mappers, payload validation, and action model finalization. If an operation cannot be staged without mutating global state, it is not supported until that state is refactored or explicitly excluded.

**Consistency boundary:** catalog and ASP.NET routing are separate publications, not one atomic transaction. During a successful additive update, discovery or direct runtime access may see the new class before HTTP routing has refreshed. Requests already matched may finish on the previous generation. New requests may briefly see the old matcher after publication; callers requiring readiness should wait for an explicit completion/readiness check. No atomic cross-request, cross-cache, or cross-host cutover is promised.

### 3. Isolated endpoint generation

Refactor the current mapping into a reusable generator taking an explicit catalog snapshot, route builder, and per-mapping configuration. Startup mapping and dynamic candidate generation should share this generator so their routes and metadata do not drift.

- Replace mutable static prefix state with per-mapping values. Handler closures already capture their mapping's interceptor.
- Keep activity and state-machine HATEOAS dictionaries generation-owned. Endpoints and filters in an old generation must retain their own links; a failed candidate must not modify them.
- Snapshot the host-scoped custom endpoint callbacks per definition. Preserve their behavior-class and state/node scope, including default-instance rules; do not append duplicate callbacks on each rebuild.
- Use a fresh route builder and visitors per candidate. Preserve existing collision checks, including [`EndpointRouteRegistry`](Classes/EndpointRouteRegistry.cs), and check the complete candidate, not just the newly added routes.
- Apply configuration and interceptors consistently for both initial and later definitions. Preserve route prefixes, custom routes, filters, disabled endpoints, HTTP methods, authorization, payload schemas, tags, and HATEOAS links.
- Treat user-supplied callbacks and interceptors as trusted code. Define whether they are invoked again for a full rebuild and require them to be safe for that lifecycle. Surface exceptions; do not publish a partially built generation.

The current route collision checks do not constitute a complete ASP.NET Core ambiguity detector: application endpoints outside Stateflows can conflict. Validate duplicate endpoint names and known conflicts against the candidate and the host's other endpoints where feasible; retain existing compatibility rules deliberately. Routing constraints and externally managed sources make exhaustive ambiguity detection nontrivial. Do not claim that all conflicts can be rejected before publication.

### 4. Publication and change notification

The source owns a generation and a fresh change token. Serialize updates per mapping. Conceptually:

```text
prepare catalog candidate and isolated endpoint generation
materialize and validate candidate in the relevant group context(s)
if preparation fails: report error; retain the committed catalog and endpoints
publish compatible runtime catalog
under source lock: swap endpoint generation and token together
outside source lock: signal the old token
report completion or an explicit post-publication notification failure
```

`Endpoints` and `GetChangeToken` must be thread-safe and return stable values; follow the framework's subscribe/read pattern so a reader cannot miss a change. Use a fresh token for each generation, publish it before signaling the old one, and signal outside the lock to avoid callback reentrancy/deadlocks. Keep previously published generation objects and their captured metadata valid for in-flight requests; define ownership and disposal of data sources, change-token registrations, and cancellation token sources during refresh and host shutdown.

Materialize the actual grouped endpoints before commit to catch handler binding, convention, and metadata failures where possible. Capturing and validating the relevant `RouteGroupContext` safely is an implementation challenge: group conventions can be finalized during startup, may have side effects, and grouped materialization can happen again in framework callbacks. A prototype must establish a safe lifecycle; a preflight that omits outer conventions is insufficient. Coordinate with host-owned endpoint changes or document that independent concurrent changes are outside the validation guarantee.

Pre-publication validation cannot guarantee that every routing or observer callback will succeed: ASP.NET Core consumers rebuild after notification. If notification or matcher rebuilding fails after the swap, do not report an ordinary success or pretend that rolling back the source also rolled back all consumers. Log the exception with generation identifiers, mark the mapping unhealthy/not ready, and provide an explicit recovery/retry or host restart path. The exact recovery mechanism is a release-blocking implementation decision.

### 5. Discovery and OpenAPI

Make local providers and discovery read the committed catalog and emit a meaningful change signal only after the catalog commit. Avoid treating the current local `BehaviorClassesChanged` declarations as an implemented notification mechanism. A provider notification is a trigger or observation, not a substitute for the endpoint catalog.

Endpoint routing and API descriptions are different consumers. ASP.NET Core's [endpoint API description provider](https://github.com/dotnet/aspnetcore/blob/v10.0.0/src/Mvc/Mvc.ApiExplorer/src/EndpointMetadataApiDescriptionProvider.cs) reads endpoint metadata, while the [description collection provider](https://github.com/dotnet/aspnetcore/blob/v10.0.0/src/Mvc/Mvc.ApiExplorer/src/ApiDescriptionGroupCollectionProvider.cs) caches by action-descriptor version. Verify the actual .NET 10 invalidation path in an integration test. If changing the data source does not refresh the configured API explorer/OpenAPI pipeline, add an appropriate supported invalidation mechanism or document the limitation; do not assume that a routing change token alone refreshes every OpenAPI generator, output cache, or UI.

Orleans cluster discovery is eventually consistent and currently caches capabilities per silo lifetime. A remote class name alone does not provide its handler types, payload schemas, or visitors. Supporting remote-only definitions requires a separately designed trusted definition-distribution mechanism and per-host rollout/readiness; it is not part of this initial design.

## Alternatives

| Approach | Assessment |
| --- | --- |
| Call `MapStateflowsMinimalAPIsEndpoints` again | Reject: duplicates mappings and does not reliably invalidate the default route data source. |
| One catch-all route with a mutable dispatcher | Simpler routing updates, but loses per-route binding, filters, authorization, metadata, and OpenAPI fidelity unless these are rebuilt manually. Suitable only for a deliberately different API contract. |
| Dynamic data source with isolated generations | Recommended: uses endpoint routing's invalidation mechanism and reuses the existing generation pipeline, at the cost of a new snapshot/registration lifecycle. |
| Restart or roll out a new host | Simplest current operational option; preserves startup-only semantics, but does not meet the no-restart goal. |

## Delivery plan

1. **Routing proof of concept:** in a test host, register a mutable source before startup; publish isolated Minimal API generations after the first request. Prove change notification, root and nested groups, filters, authorization, metadata, in-flight requests, and failure behavior. This proves routing feasibility only, not runtime Stateflows registration.
2. **Generation isolation:** extract the shared generator, remove relevant static mutable endpoint state, and verify that initial output and existing tests remain equivalent. Add candidate build and preflight checks.
3. **Runtime catalog:** implement staged additive registration, immutable snapshots, runtime-reader consistency, provider/cache updates, and explicit handling of unsupported definitions and dependencies. Include action finalization and initialization constraints.
4. **Integration and operations:** connect the coordinator to the dynamic source; add readiness, logging, API-description invalidation where needed, disposal, and concurrency controls. Keep the feature opt-in.
5. **Future work:** consider replacements/removals, version upgrades, live payload/DI changes, and distributed definition delivery only after their compatibility and lifecycle semantics are separately specified.

## Acceptance tests

Use the existing host-level test patterns in [`ActivityPinMinimalApiTests`](../../Tests/Orleans.IntegrationTests/ActivityPinMinimalApiTests.cs) and [`MinimalApisSecurity`](../../Tests/Entity.IntegrationTests/Tests/MinimalApisSecurity.cs), plus focused source/catalog tests:

1. Start a host and issue a request to initialize routing. Add a new supported class; verify its endpoint was absent before and succeeds afterward, while an existing endpoint keeps working. Repeated refreshes do not duplicate discovery or behavior routes.
2. Exercise standard, custom, event/request, payload, typed activity pin, default-instance where supported, and HATEOAS behavior. Compare route, HTTP method, metadata, response, and link output to startup mapping. Verify existing version-selection and collision behavior.
3. Mount under nested route groups with authorization, endpoint filters and final conventions; verify unauthorized and authorized requests, group prefixes, custom filters, and handler binding both before and after refresh.
4. Force a candidate definition, callback, collision, or endpoint-build failure. Assert the error is surfaced and the previous catalog, routes, HATEOAS links, and discovery remain unchanged. Separately exercise post-publication notification failure and its unhealthy/recovery contract.
5. Run concurrent requests and serialized competing updates; check that each request sees a valid old or new generation, registrations are not lost, and old in-flight requests complete safely. Verify disposal and shutdown during an update.
6. Prime API explorer and OpenAPI before the update; after it, verify the new route, schema, security metadata, and existing routes are correct, including any documented cache invalidation.
7. Test unsupported new payloads, missing services, new behavior kinds, default-instance initialization, and version replacements: reject clearly rather than publishing unusable routes.
8. Test two independently configured hosts or mappings in one process to detect leaked prefixes, interceptors, callbacks, and links. Verify a non-Stateflows endpoint is unaffected.

## Open decisions

- What is the trusted source and public registration shape for runtime definitions?
- Which behavior kinds and existing dependencies must the first release support? In particular, is runtime default-instance initialization required?
- Must runtime OpenAPI refresh be guaranteed for a specific generator and any configured output cache?
- How should applications observe readiness and recover from a post-publication matcher or observer failure?
- Is remote-only Orleans definition distribution required, or is per-host local registration sufficient?
