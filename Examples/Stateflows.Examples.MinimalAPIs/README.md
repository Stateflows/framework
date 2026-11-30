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
| `activities/pipeline/{instance}` | Send typed or named events. Typed input `/input/sample` doubles values and publishes them at `/output/reading`; named payload tokens use `/input/notice` and `/output/notice`. Both outputs support one-shot and SSE watches. `/about` is custom. |
| `actions/logger/{instance}` | Send typed `logMessage` or named `notice`; the action logs to the host console. `actions/customAction/{instance}/about` demonstrates a typed action's custom endpoint after initialization. |
| `entities/profile/{instance}` | Initialize, get/set/delete scalars, send typed `renameProfile` and named `notice` mutations, get/stream `profileSummary`, and POST a parameterized `queries/getGreeting`. Address structured `contact/city`, list `tags/0`, and dictionary `contacts/home/city`; insert/update/delete collection elements. |

Typed and named events and requests use `{"event": ...}`. Even an empty typed
event uses `{"event": {}}`; the state machine, activity and entity
`/initialize` endpoints accept `{}`.
Typed activity input uses `{"tokens": [...]}`; named payload input uses
`{"event": {...}}`. Responses include `statusText`, optional `response`,
notifications, and HATEOAS links. GET fields/projections/queries normally do
not implicitly initialize; writes and ordinary events normally do. Override
this using `implicitInitialization`.

Open an output watch **before** sending a token, in another terminal or HTTP
client tab: one-shot watches wait for the next output; SSE remains open until
the client disconnects. `sendAsStream=true` admits input asynchronously and
returns `202`; it does not mean processing has completed or survived a restart.
The HTTP file includes both ordinary and streamed input. Entity projection
and notification streams similarly need a second client to send a mutation.

Use URL-encoded path segments for dictionary keys. Accessible structured fields
and collection elements have concrete routes, with parameters only for
collection keys and indices; POST to a list appends an element. Inaccessible
recursive branches produce no routes, while accessible recursion is rejected.
See the repository's entity section for access flags, aggregate permissions,
dictionary key encoding, and deletion rules.
