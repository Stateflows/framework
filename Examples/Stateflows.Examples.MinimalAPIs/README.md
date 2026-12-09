# Minimal APIs for every behavior

This development-only host exposes a small state machine, activity, action and
entity together. It uses a single local Orleans silo with in-memory storage and
reminders: **everything is lost when the process stops**. There is no
authentication. Use only test data; do not deploy this host.

## Run

Requires the .NET 10 SDK. From the repository root:

```powershell
dotnet run --project .\Examples\Stateflows.Examples.MinimalAPIs\Stateflows.Examples.MinimalAPIs.csproj
```

The launch profile enables `Development` and listens on `http://localhost:5157`.
Open [Scalar](http://localhost:5157/scalar/v1) or the
[OpenAPI document](http://localhost:5157/openapi/v1.json). The adjacent
[`Stateflows.Examples.MinimalAPIs.http`](./Stateflows.Examples.MinimalAPIs.http)
contains requests grouped by behavior. Run each group in order, and use a fresh
instance ID or reset it before repeating an initialization.

The silo uses localhost ports `11117` and `30007`; override configuration keys
`Orleans:SiloPort` and `Orleans:GatewayPort` if needed. The `.http` file uses
`demo` for named instances. The `defaultWorkflow`, `defaultPipeline`, and
`defaultLogger` behaviors also have default instances whose routes omit the
instance segment. Builder-registered custom endpoints are attached to the
non-default `workflow` and `pipeline`; default definitions are registered first
because the current endpoint visitor uses the last visited default-instance flag.

## Shapes

All paths start with `/stateflows`. Discovery includes `GET /classes`,
`GET /classes/{behaviorType}`, `GET /`, and `GET /{behaviorType}/{class}`.
The behavior types are `stateMachines`, `activities`, `actions`, and `entities`.
Instance `/status` and `/notifications` endpoints return envelopes and can be
watched with `?stream=true`; status reads do not initialize by default. Named
instances can be reset with `DELETE` on their instance URL. State machines,
activities and actions also expose `/finalize`.

| Behavior | Examples |
|---|---|
| `stateMachines/workflow/{instance}` | Initialize, send typed `closeWorkflow` and `reopenWorkflow` events, send a `describeWorkflow` request with a response, and send the named `notice` event or `lookup` request. `/about` is a custom endpoint; `/open-only` is available only in the open state. |
| `activities/pipeline/{instance}` | Send typed or named events. Typed input `/input/sample` doubles values and publishes `Reading` notifications; request tokens and notifications in its input body. Named payload tokens use `/input/notice` and the name `notice`. `/about` is custom. |
| `actions/logger/{instance}` | Send typed `logMessage` or named `notice`; the action logs to the host console. `actions/customAction/{instance}/about` demonstrates a typed action's custom endpoint after initialization. |
| `entities/profile/{instance}` | Initialize, get/set/delete scalars, send typed `renameProfile` and named `notice` mutations, get/stream `profileSummary`, and POST a parameterized `queries/getGreeting`. Address structured `contact/city`, list `tags/0`, and dictionary `contacts/home/city`; insert/update/delete collection elements. |

### Exposing embedded entities

The `workflow` embeds its own `IProfile`, independent of the standalone
`entities/profile` and other workflow instances. Its root `AddEndpoints`
explicitly exposes name and nickname writes, nickname deletion, typed and named
payload mutations, a projection (including SSE), and a query under
`/stateMachines/workflow/{instance}/profile`. The name getter is root-scoped;
the nickname getter is exposed in the `open` state only. Close the workflow to
see that getter return 404 while the root-scoped endpoints remain available.
All require an initialized owner, and responses contain the owner's metadata.
Initializing the owner does not initialize its embedded profile: use
`?implicitInitialization=true` on its first read, or send a write or mutation
that initializes it.

The `pipeline` embeds a separate profile registered as `pipelineProfile`.
Its `/activities/pipeline/{instance}/pipelineProfile/name` and
`/pipelineProfile/renameProfile` endpoints demonstrate selection by registered
entity name rather than template type. The HTTP file exercises both examples.
Only explicitly exposed operations are mapped; the entity's access flags,
API exclusions and authorization still apply. The host calls
`AddStateflowsMinimalAPIs()` before building to enable scope selection.

Typed and named events and requests use `{"event": ...}`. Even an empty typed
event uses `{"event": {}}`; the state machine, activity and entity
`/initialize` endpoints accept `{}`.
Typed activity input uses `{"tokens": [...]}`; named payload input uses
`{"event": {...}}`. Responses include `statusText`, optional `response`,
notifications, and HATEOAS links. GET fields/projections/queries normally do
not implicitly initialize; writes and ordinary events normally do. Override
this using `implicitInitialization`.

Activity input can include `requestedTokens` and `requestedNotifications`,
using exact Stateflows names. An ordinary response includes selected token and
notification envelopes in separate arrays when nonempty. With `stream=true`,
each selected token or notification is an SSE event and the connection remains
open; processing errors are sent as `error` events. Output types excluded from
API mapping are not returned, and output type authorization applies.
`dispatchOnly=true` ignores both selections. `sendAsStream=true` also ignores
them and returns immediate admission, not completed output; admission does not
mean processing has completed or survived a restart. To observe asynchronously
admitted work, explicitly publish notifications and watch `/notifications`.
Entity projection and notification streams need a second client to send a mutation.

Each `requestedNotifications` entry can be a name string (all topics), or an
object such as `{"name":"Reading","topic":"pipeline:*"}`. Omitting `topic`
also selects all topics. The pipeline publishes `Reading` on
`pipeline:readings`; try the topic-specific request in the HTTP file. Patterns
use colon-separated parts: `*` matches zero or more parts, `+` one or more,
and each `#` matches one part. Matching is case-sensitive.
Topic-aware C# watches use `WatchAsync<T>("pipeline:*", handler)` or
`NotificationWatch` name/pattern selections. Live filtering occurs in the
client runtime; replay includes the latest retained match for each selection.
Custom legacy notification stores must implement `ITopicNotificationsStorage`
for replay with patterns other than `*`.

Use URL-encoded path segments for dictionary keys. Accessible structured fields
and collection elements have concrete routes, with parameters only for
collection keys and indices; POST to a list appends an element. Inaccessible
recursive branches produce no routes, while accessible recursion is rejected.
See the repository's entity section for access flags, aggregate permissions,
dictionary key encoding, and deletion rules.
