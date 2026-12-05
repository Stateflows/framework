using Stateflows.Activities.Context.Interfaces;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.Entities;
using Stateflows.MAF.AIAgents;

namespace Stateflows.Extensions.MicrosoftAgentFramework.AIAgents.Classes;

internal class AIAgentContext(IBehaviorContext functionContext, IInput input, IOutput output) : IAIAgentContext
{
    public Task SubscribeAsync<TNotification>(BehaviorId behaviorId)
        => functionContext.SubscribeAsync<TNotification>(behaviorId);
    public Task UnsubscribeAsync<TNotification>(BehaviorId behaviorId)
        => functionContext.UnsubscribeAsync<TNotification>(behaviorId);
    public IServiceProvider ServiceProvider => functionContext.ServiceProvider;

    BehaviorId IBehaviorContext.Id => ((IBehaviorContext)functionContext).Id;

    AIAgentId IAIAgentContext.Id => new(functionContext.Id);

    public IContextValues Values => functionContext.Values;

    public Task<SendResult> DispatchAsync<TEvent>(TEvent @event, IDictionary<string, object>? headers = null)
        => functionContext.DispatchAsync(@event, headers);

    public void PublishRange<TNotification>(IEnumerable<TNotification> notifications, IDictionary<string, object>? headers = null)
    {
        functionContext.PublishRange(notifications, headers);
    }

    public bool IsEmbedded => functionContext.IsEmbedded;

    // todo
    // public IEnumerable<object> GetTokens()
    //     => input.GetTokens();
    //
    // public bool HasTokensOfType<TToken>()
    //     => input.HasTokensOfType<TToken>();

    public IEnumerable<TToken> GetTokensOfType<TToken>()
        => input.GetTokensOfType<TToken>();

    public bool HasTokensOfType<TToken>()
        => input.HasTokensOfType<TToken>();

    public IEnumerable<Payload> GetPayloadTokens(string tokenName)
        => input.GetPayloadTokens(tokenName);

    public IEnumerable<Payload> GetPayloadTokens(IReadOnlyList<string> tokenNames)
        => input.GetPayloadTokens(tokenNames);

    public bool HasPayloadTokens(string tokenName)
        => input.HasPayloadTokens(tokenName);

    public bool HasPayloadTokens(IReadOnlyList<string> tokenNames)
        => input.HasPayloadTokens(tokenNames);

    public void Output<TToken>(TToken token)
    {
        output.Output(token);
    }

    public void OutputRange<TToken>(IEnumerable<TToken> tokens)
    {
        output.OutputRange(tokens);
    }

    public void PassTokensOfTypeOn<TToken>()
    {
        output.PassTokensOfTypeOn<TToken>();
    }

    public void PassAllTokensOn()
    {
        output.PassAllTokensOn();
    }

    public void PassPayloadTokensOn(IReadOnlyList<string> tokenNames)
        => output.PassPayloadTokensOn(tokenNames);

    public Task<bool> TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers = null)
        => functionContext.TryMutateAsync(entityName, mutationEvent, headers);

    public Task<(bool Success, TProjection Projection)> TryGetProjectionAsync<TProjection>(string entityName, IDictionary<string, object>? headers = null)
        => functionContext.TryGetProjectionAsync<TProjection>(entityName, headers);

    public Task<(bool Success, TResult Result)> TryQueryAsync<TQuery, TResult>(string entityName, TQuery query, IDictionary<string, object>? headers = null) where TQuery : IQuery<TResult>
        => functionContext.TryQueryAsync<TQuery, TResult>(entityName, query, headers);

    public Task<bool> TrySetFieldAsync<T>(string entityName, string fieldName, T fieldValue, IDictionary<string, object>? headers = null)
        => functionContext.TrySetFieldAsync(entityName, fieldName, fieldValue, headers);

    public Task<bool> TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers = null)
        => functionContext.TryDeleteFieldAsync(entityName, fieldName, headers);

    public Task<(bool Success, T Field)> TryGetFieldAsync<T>(string entityName, string fieldName, IDictionary<string, object>? headers = null)
        => functionContext.TryGetFieldAsync<T>(entityName, fieldName, headers);
}