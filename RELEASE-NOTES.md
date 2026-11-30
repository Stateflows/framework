# Release notes

## Embedded behavior instance selection

Activity behavior-call overloads and state-machine non-do action and activity
embedding overloads accept an asynchronous `instanceIdSelector`. It receives
the invoking context and returns the variable instance ID suffix; the parent
instance prefix and embedding-specific behavior registration remain unchanged.
For example:

```csharp
activity.AddActionBehavior<MyAction>(
    "call", node => node.AddFlow<Result>("next"), null,
    context => Task.FromResult(context.GetTokensOfType<Order>().Single().Id));
```

Without a selector, existing automatic IDs are unchanged. Repeating a suffix
selects the same behavior identity, but each invocation has its own output
correlation; a finalized activity is not automatically reset. A selector must
return a nonempty, non-whitespace suffix. Concurrent pending calls to the same
child from one caller are rejected rather than sharing its output correlation.
Selectors must choose suffixes that do not collide with other parent-instance
prefixes when combined with the `:` separator. Do-behavior IDs and lifecycle
semantics are unchanged.
Multiple exit, composite initialization, or composite finalization embeddings
of the same kind now receive distinct registration names.

## Agent behaviors in activities

Define agents in root activities with `AddAIAgentBehavior<TAgent>` or a factory;
each node registers its own agent behavior. By default, each firing creates a separate
agent behavior instance and routes its
`AgenticMessage` responses to the calling node. Without a configured shared
session entity or a stable instance selector each invocation starts a new
session; configure a parent or owner session entity, or select a stable instance,
to retain a conversation.
Name-based activity embedding overloads have been removed; define an agent,
action, or activity in place using a factory, builder, or implementation type.
Behavior-call nodes now use `NodeType.CallBehaviorAction`. Activity visitors
report the target class, registration origin, and declared implementation through
`EmbeddedBehaviorAddedAsync` and `EmbeddedBehaviorTypeAddedAsync`; output pins
report streaming configuration through `OutputPinConfigurationAddedAsync`.
Embedded definitions are visited independently, not recursively within callers.
The new node kind changes caller-node identifiers; pending calls persisted with
the former Action identifiers cannot resume against the changed definition.
The former direct-execution activity-agent and agentic-activity APIs have been
removed.

## Activity output delivery

Root activity output pins are token boundaries, not PublishEventActions. They
return tokens to an embedded caller at the child's first quiescence (including
an empty result), or to a `SendInputAsync` request in its `TokensOutput` response.
Without a caller, output tokens are discarded. Later events do not reopen a
completed call.

Use `AddOutputPin<T>(pin => pin.SetStreaming())` to deliver tokens to an embedded
caller immediately; the completion/control signal still waits for quiescence.
`AddActivityBehavior` and `AddActionBehavior` register a separate behavior for
each embedding, using an inline definition or implementation type, and invoke it
with the node's input tokens. Waiting for output is persisted state, not a
running task, so the calling activity can become idle and resume on an internal
streamed output event. System returns are admitted independently of user-input
resource and queue limits, and are correlated and ordered per invocation.

Output pins no longer accept publication scope, retention, or time-to-live
settings. Use explicit `AddPublishEventAction` nodes for notifications, retained
values, or output watchers/SSE; output pins alone do not notify subscribers.
The `AddPublishEventAction` callback now returns `Task<IEnumerable<TEvent>>`;
wrap a single event in a collection when migrating existing callbacks.

## Named payloads

The dynamically defined event API has been renamed to payloads. `StructuralEvent`
and related types, `AddEvents`, `Stateflows.Events`, and the old event JSON
definition API have no compatibility forwarders; use `Payload`, `AddPayloads`,
`Stateflows.Payloads`, and `JsonPayloadDefinition`.

Persisted Stateflows data written before the rename is not supported by the new
types. Clear or explicitly migrate persisted behavior contexts, streams, and
token queues before upgrading; old data may contain serialized names for the
removed types.

Activity initializer declarations using `ITypeMapper` alternatives now match the
mapped runtime event types, rather than only the mapper declaration type. This
corrects initialization for OneOf and UnionTypes alternatives and affects
expected-event reporting accordingly.
