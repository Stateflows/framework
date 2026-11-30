---
name: stateflows
description: Help design, implement, test, and troubleshoot .NET applications using the Stateflows framework, including state machines, activities, actions, entities, and their runtime integration.
---

# Stateflows development

Use this skill when a task involves Stateflows. Stateflows is a .NET framework for
stateful behaviors, not a general-purpose workflow library with interchangeable APIs.

## Workflow

1. Inspect the user's project first: target framework, Stateflows package versions,
   registration, runtime, existing behaviors, and tests. Follow its established
   patterns and use the APIs available in its installed version.
2. Identify the behavior and its instance boundaries:
   - **State machine:** event-driven lifecycle with states, transitions, guards,
     and effects.
   - **Activity:** data flow through nodes, typed tokens, and flows.
   - **Action:** a unit of work, optionally consuming or producing tokens.
   - **Entity:** state exposed through fields, mutations, and projections.
   Behaviors can be composed; choose the smallest model that fits the request.
3. Implement and register the behavior with the application's Stateflows builder.
   Keep event, token, and behavior instance identifiers consistent between
   registration and callers. Check existing configuration before adding a runtime,
   storage provider, transport, or extension.
4. Exercise the behavior through the project's existing test and client patterns.
   Check operation results, observable state or output, and relevant rejection,
   failure, and isolation cases. Run focused tests and report what was verified.
5. If the installed version or API is unclear, inspect local package documentation
   or source and state the uncertainty. Do not invent overloads, namespaces,
   package names, or runtime guarantees.

## Concrete patterns

For example, the framework's integration tests register a named state machine
with an initial state and an event-triggered transition:

```csharp
builder.AddStateMachines(machines => machines
    .AddStateMachine("simple", machine => machine
        .AddInitialState("state1", state => state
            .AddTransition<SomeEvent>("state2"))
        .AddState("state2")));
```

`SomeEvent` is an application-defined event; `builder` is an
`IStateflowsBuilder`. The corresponding tests locate an instance with a
`StateMachineId`, send the event, and assert both the event status and current
state. Adapt this example to the project's API version rather than assuming it
is a complete host setup.

For activities, model actual token flows and use typed input and output tokens
where supported. For entities, use the framework's mutation and projection
mechanisms rather than sharing a mutable service object between behaviors.
When composing behaviors, verify whether work is awaited or dispatched
asynchronously; event acceptance does not necessarily mean background work
has completed.

## Runtime and production considerations

- Separate behavior definitions from runtime, persistence, hosting, and transport
  configuration. Preserve the application's existing choices.
- In-memory storage, reminders, and local clustering are useful for development
  but do not by themselves provide durable, production-ready execution.
- Consider idempotency, retries, cancellation, recovery, authorization, and
  observability when the requested behavior crosses process or service boundaries.
- Do not expose internal events or endpoints without checking the application's
  API and security requirements.

## References

Consult the documentation and examples appropriate to the user's version:

- [Stateflows documentation](https://www.stateflows.net) and
  [framework repository](https://github.com/Stateflows/framework).
- [Behavioral groups](https://github.com/Stateflows/framework/wiki/5.3.-Behavioral-Groups),
  [entities](https://github.com/Stateflows/framework/wiki/5.7.-Entities),
  and [payloads](https://github.com/Stateflows/framework/wiki/4.6.-Payloads).
- [Orleans runtime](https://github.com/Stateflows/framework/wiki/3.1.-Orleans-Runtime),
  [Minimal APIs](https://github.com/Stateflows/framework/wiki/6.4.-Minimal-APIs),
  and [OpenTelemetry](https://github.com/Stateflows/framework/wiki/6.6.-OpenTelemetry).
- In a matching framework checkout, see the integration tests under `Tests` and
  the order fulfillment and streaming telemetry projects under `Examples`.
  Examples on a development branch may use APIs newer than released packages.
