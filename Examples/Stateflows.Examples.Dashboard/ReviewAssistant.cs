using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Stateflows.Examples.Dashboard;

internal sealed class ReviewAssistant : AIAgent
{
    private const string Reply = "Review received.";

    protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken)
        => ValueTask.FromResult<AgentSession>(new Session());

    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(
        AgentSession session, JsonSerializerOptions? serializerOptions, CancellationToken cancellationToken)
        => ValueTask.FromResult(JsonSerializer.SerializeToElement(new { }));

    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(
        JsonElement sessionData, JsonSerializerOptions? serializerOptions, CancellationToken cancellationToken)
        => CreateSessionCoreAsync(cancellationToken);

    protected override Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session,
        AgentRunOptions? runOptions, CancellationToken cancellationToken)
        => Task.FromResult(new AgentResponse(new ChatMessage(ChatRole.Assistant, Reply)));

    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(IEnumerable<ChatMessage> messages,
        AgentSession? session, AgentRunOptions? runOptions, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var response = await RunCoreAsync(messages, session, runOptions, cancellationToken);
        foreach (var message in response.Messages)
            yield return new AgentResponseUpdate(message.Role, message.Text);
    }

    private sealed class Session : AgentSession;
}
