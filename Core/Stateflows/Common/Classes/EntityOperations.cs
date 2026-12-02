using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Stateflows.Common.Engine;
using Stateflows.Entities;

namespace Stateflows.Common.Classes;

internal static class EntityOperations
{
    private static BehaviorId? Target(BehaviorId? owner, string name)
        => owner.HasValue ? new EntityId($"{owner.Value.Name}.entity.{name}", owner.Value.Instance) : null;

    private static IDictionary<string, object> Prepare(BehaviorId owner, IDictionary<string, object>? headers)
    {
        headers ??= new Dictionary<string, object>();
        headers[EventHeaderNames.BehaviorEmbedding] = new BehaviorEmbedding { OwnerId = owner, ParentId = owner };
        return headers;
    }

    private static string? DefinitionId(BehaviorId? target, string element)
        => target.HasValue ? $"entity:{target.Value.Name}/{element}" : null;

    public static Task<bool> MutateAsync<T>(IBehaviorLocator locator, BehaviorId? owner, string name, T mutation, IDictionary<string, object>? headers)
    {
        var target = Target(owner, name);
        return BehaviorObservation.EntityAsync(owner, target, name, EntityOperationKind.Mutation, mutation!,
            DefinitionId(target, $"mutation:{Event.GetName(typeof(T))}"), async () =>
        {
            if (!owner.HasValue) return false;
            var deliveryHeaders = Prepare(owner.Value, headers);
            return locator.TryLocateBehavior(target!.Value, out var entity) &&
                (await entity.SendAsync(mutation, deliveryHeaders)).Status == EventStatus.Consumed;
        });
    }

    public static Task<bool> SetFieldAsync<T>(IBehaviorLocator locator, BehaviorId? owner, string name, string field, T value, IDictionary<string, object>? headers)
    {
        var target = Target(owner, name);
        var request = new FieldState<T> { Name = field, Value = value };
        return BehaviorObservation.EntityAsync(owner, target, name, EntityOperationKind.FieldWrite, request,
            DefinitionId(target, $"field:{field}"), async () =>
        {
            if (!owner.HasValue) return false;
            var deliveryHeaders = Prepare(owner.Value, headers);
            return locator.TryLocateBehavior(target!.Value, out var entity) &&
                (await entity.SendAsync(request, deliveryHeaders)).Status == EventStatus.Consumed;
        });
    }

    public static Task<(bool Success, T Field)> GetFieldAsync<T>(IBehaviorLocator locator, BehaviorId? owner, string name, string field, IDictionary<string, object>? headers)
    {
        var target = Target(owner, name);
        var request = new FieldStateRequest<T> { Name = field };
        return BehaviorObservation.EntityAsync(owner, target, name, EntityOperationKind.FieldRead, request,
            DefinitionId(target, $"field:{field}"), async () =>
        {
            if (!owner.HasValue) return (false, default(T)!);
            var deliveryHeaders = Prepare(owner.Value, headers);
            if (!locator.TryLocateBehavior(target!.Value, out var entity)) return (false, default(T)!);
            var result = await entity.RequestAsync(request, deliveryHeaders);
            return (result.Status == EventStatus.Consumed, result.Response != null ? result.Response.Value : default!);
        });
    }

    public static Task<bool> DeleteFieldAsync(IBehaviorLocator locator, BehaviorId? owner, string name, string field, IDictionary<string, object>? headers)
    {
        var target = Target(owner, name);
        var request = new DeleteField { Name = field };
        return BehaviorObservation.EntityAsync(owner, target, name, EntityOperationKind.FieldWrite, request,
            DefinitionId(target, $"field:{field}"), async () =>
        {
            if (!owner.HasValue) return false;
            var deliveryHeaders = Prepare(owner.Value, headers);
            return locator.TryLocateBehavior(target!.Value, out var entity) &&
                (await entity.SendAsync(request, deliveryHeaders)).Status == EventStatus.Consumed;
        });
    }

    public static Task<(bool Success, T Projection)> GetProjectionAsync<T>(IBehaviorLocator locator, BehaviorId? owner, string name, IDictionary<string, object>? headers)
    {
        var target = Target(owner, name);
        var request = new ProjectionRequest<T>();
        return BehaviorObservation.EntityAsync(owner, target, name, EntityOperationKind.ProjectionRead, request,
            DefinitionId(target, $"projection:{Event.GetName(typeof(T))}"), async () =>
        {
            if (!owner.HasValue) return (false, default(T)!);
            var deliveryHeaders = Prepare(owner.Value, headers);
            if (!locator.TryLocateBehavior(target!.Value, out var entity)) return (false, default(T)!);
            var result = await entity.RequestAsync(request, deliveryHeaders);
            return (result.Status == EventStatus.Consumed, result.Response);
        });
    }

    public static async Task<(bool Success, TResult Result)> QueryAsync<TQuery, TResult>(IBehaviorLocator locator, BehaviorId? owner, string name, TQuery query, IDictionary<string, object>? headers)
        where TQuery : IQuery<TResult>
    {
        QueryContract.Validate(typeof(TQuery), typeof(TResult));
        ArgumentNullException.ThrowIfNull(query);
        QueryContract.Validate(query.GetType(), typeof(TResult));
        var target = Target(owner, name);
        return await BehaviorObservation.EntityAsync(owner, target, name, EntityOperationKind.Query, query,
            DefinitionId(target, $"query:{query.GetType().AssemblyQualifiedName}"), async () =>
        {
            if (!owner.HasValue) return (false, default(TResult)!);
            var deliveryHeaders = Prepare(owner.Value, headers);
            if (!locator.TryLocateBehavior(target!.Value, out var entity)) return (false, default(TResult)!);
            var result = await entity.RequestAsync<TResult>(query, deliveryHeaders);
            return result.Status == EventStatus.Consumed && result.HasResponse
                ? (true, result.Response)
                : (false, default!);
        });
    }
}
