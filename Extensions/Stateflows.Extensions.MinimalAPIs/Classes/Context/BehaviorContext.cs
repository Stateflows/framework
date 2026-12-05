using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Common.Classes;
using Stateflows.Common.Interfaces;
using Stateflows.Entities;
using IBehaviorContext = Stateflows.Extensions.MinimalAPIs.Interfaces.IBehaviorContext;

namespace Stateflows.Extensions.MinimalAPIs;

/// <summary>
/// Endpoint-side view of a behavior. It never hydrates nor persists behavior state;
/// every operation is a message dispatched to the behavior (or its entity).
/// </summary>
public class BehaviorContext : IBehaviorContext
{
    private readonly IBehaviorLocator locator;
    private readonly List<Task> pendingDispatches = new();

    internal BehaviorContext(BehaviorId id, IBehaviorLocator locator, IServiceProvider serviceProvider)
    {
        Id = id;
        this.locator = locator;
        ServiceProvider = serviceProvider;
    }

    /// <inheritdoc/>
    public BehaviorId Id { get; }

    // Endpoints are mapped only for top-level (not owned) behavior classes.
    /// <summary>Gets false because custom HTTP endpoints address top-level behavior classes.</summary>
    public bool IsEmbedded => false;

    /// <inheritdoc/>
    public IServiceProvider ServiceProvider { get; }

    /// <summary>Dispatches a message to the addressed behavior and tracks interceptor completion for the endpoint filter.</summary>
    /// <typeparam name="TEvent">Event payload type.</typeparam>
    /// <param name="event">Event to dispatch.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <remarks>No message is sent if the behavior locator cannot resolve the address.</remarks>
    public Task<SendResult> DispatchAsync<TEvent>(TEvent @event, IDictionary<string, object>? headers = null)
    {
        if (locator.TryLocateBehavior(Id, out var behavior))
        {
            var dispatch = behavior.DispatchAsync(@event, headers);
            lock (pendingDispatches)
            {
                pendingDispatches.Add(dispatch);
            }
            return dispatch;
        }

        return Task.FromResult(new SendResult(EventStatus.Undelivered, new EventValidation(true)));
    }

    internal async Task CompletePendingDispatchesAsync()
    {
        Task[] tasks;
        lock (pendingDispatches)
        {
            tasks = pendingDispatches.ToArray();
            pendingDispatches.Clear();
        }

        await Task.WhenAll(tasks);
    }

    /// <inheritdoc/>
    public Task SubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern = "*")
        => ServiceProvider.GetRequiredService<IStateflowsSubscriber>().SubscribeAsync<TNotification>(Id, behaviorId, topicPattern);

    /// <inheritdoc/>
    public Task UnsubscribeAsync<TNotification>(BehaviorId behaviorId, string topicPattern = "*")
        => ServiceProvider.GetRequiredService<IStateflowsSubscriber>().UnsubscribeAsync<TNotification>(Id, behaviorId, topicPattern);

    /// <inheritdoc/>
    public Task SubscribeAsync<TNotification>(string topicPattern = "*")
        => ServiceProvider.GetRequiredService<IStateflowsSubscriber>().SubscribeAsync<TNotification>(Id, topicPattern);

    /// <inheritdoc/>
    public Task UnsubscribeAsync<TNotification>(string topicPattern = "*")
        => ServiceProvider.GetRequiredService<IStateflowsSubscriber>().UnsubscribeAsync<TNotification>(Id, topicPattern);

    /// <inheritdoc/>
    public Task SubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern = "*")
        => ServiceProvider.GetRequiredService<IStateflowsSubscriber>().SubscribeAsync(Id, behaviorId, notificationName, topicPattern);

    /// <inheritdoc/>
    public Task UnsubscribeAsync(BehaviorId behaviorId, string notificationName, string topicPattern = "*")
        => ServiceProvider.GetRequiredService<IStateflowsSubscriber>().UnsubscribeAsync(Id, behaviorId, notificationName, topicPattern);

    /// <inheritdoc/>
    public Task SubscribeAsync(string notificationName, string topicPattern = "*")
        => ServiceProvider.GetRequiredService<IStateflowsSubscriber>().SubscribeAsync(Id, notificationName, topicPattern);

    /// <inheritdoc/>
    public Task UnsubscribeAsync(string notificationName, string topicPattern = "*")
        => ServiceProvider.GetRequiredService<IStateflowsSubscriber>().UnsubscribeAsync(Id, notificationName, topicPattern);

    private bool TryLocateEntity(string entityName, ref IDictionary<string, object>? headers, out IBehavior entity)
    {
        var entityId = new EntityId($"{Id.Name}.entity.{entityName}", Id.Instance);

        headers ??= new Dictionary<string, object>();
        headers[EventHeaderNames.BehaviorEmbedding] = new BehaviorEmbedding
        {
            OwnerId = Id,
            ParentId = Id
        };

        return locator.TryLocateBehavior(entityId, out entity);
    }

    /// <inheritdoc/>
    public async Task<bool> TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers = null)
        => TryLocateEntity(entityName, ref headers, out var entity) &&
           (await entity.SendAsync(mutationEvent, headers)).Status == EventStatus.Consumed;

    /// <inheritdoc/>
    public async Task<(bool Success, TProjection Projection)> TryGetProjectionAsync<TProjection>(string entityName, IDictionary<string, object>? headers = null)
    {
        if (!TryLocateEntity(entityName, ref headers, out var entity))
        {
            return (false, default!);
        }

        var result = await entity.RequestAsync(new ProjectionRequest<TProjection>(), headers);
        return (result.Status == EventStatus.Consumed, result.Response);
    }

    /// <inheritdoc/>
    public Task<(bool Success, TResult Result)> TryQueryAsync<TQuery, TResult>(string entityName, TQuery query, IDictionary<string, object>? headers = null)
        where TQuery : IQuery<TResult>
        => EntityOperations.QueryAsync<TQuery, TResult>(locator, Id, entityName, query, headers);

    /// <inheritdoc/>
    public async Task<bool> TrySetFieldAsync<TFieldType>(string entityName, string fieldName, TFieldType fieldValue, IDictionary<string, object>? headers = null)
        => TryLocateEntity(entityName, ref headers, out var entity) &&
           (await entity.SendAsync(new FieldState<TFieldType> { Name = fieldName, Value = fieldValue }, headers)).Status == EventStatus.Consumed;

    /// <inheritdoc/>
    public async Task<bool> TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers = null)
        => TryLocateEntity(entityName, ref headers, out var entity) &&
            (await entity.SendAsync(new DeleteField { Name = fieldName }, headers)).Status == EventStatus.Consumed;

    /// <inheritdoc/>
    public async Task<(bool Success, TFieldType Field)> TryGetFieldAsync<TFieldType>(string entityName, string fieldName, IDictionary<string, object>? headers = null)
    {
        if (!TryLocateEntity(entityName, ref headers, out var entity))
        {
            return (false, default!);
        }

        var result = await entity.RequestAsync(new FieldStateRequest<TFieldType> { Name = fieldName }, headers);
        return (result.Status == EventStatus.Consumed, result.Response != null ? result.Response.Value : default!);
    }
}
