# Microsoft Agent Framework example

Run `dotnet run --project Examples\Stateflows.Examples.MicrosoftAgentFramework`.
The example uses an in-process deterministic agent; no model service or credentials
are required. It demonstrates a state-machine transition exposed as a tool and an
activity calling separate agent behavior instances that share a named session
entity across two messages. The invoking node returns `AgenticMessage` tokens.

Use `AddAIAgentBehavior<TAgent>` to define the agent for the node, or provide
an agent factory. The builder registers a separate behavior for that embedding.
Input tokens are sent to a new behavior instance on each firing. The activity can
become idle while waiting for the response; returned messages continue through
the node's `AgenticMessage` flows. Each invocation starts a fresh session unless
the agent is configured with a shared parent or owner session entity. This
example uses non-streaming agent execution.
