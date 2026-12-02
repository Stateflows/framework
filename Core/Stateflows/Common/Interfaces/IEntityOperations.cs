using System.Collections.Generic;
using System.Threading.Tasks;
using Stateflows.Entities;

namespace Stateflows.Common.Interfaces;

/// <summary>Provides operations for mutating and reading related entity behaviors from a behavior context.</summary>
/// <typeparam name="TReturn">The context type used by related fluent API contracts.</typeparam>
public interface IEntityOperations<TReturn>
{
    /// <summary>Sends a mutation event to a related entity by its registered name.</summary>
    /// <typeparam name="TMutationEvent">The mutation event type.</typeparam>
    /// <param name="entityName">The registered entity name.</param>
    /// <param name="mutationEvent">The event to apply to the entity.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns><see langword="true"/> when the entity consumed the event.</returns>
    Task<bool> TryMutateAsync<TMutationEvent>(string entityName, TMutationEvent mutationEvent, IDictionary<string, object>? headers = null);
    
    /// <summary>Sends a mutation event to the entity identified by its template type.</summary>
    /// <typeparam name="TTemplate">The entity template type.</typeparam>
    /// <typeparam name="TMutationEvent">The mutation event type.</typeparam>
    /// <param name="mutationEvent">The event to apply to the entity.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns><see langword="true"/> when the entity consumed the event.</returns>
    Task<bool> TryMutateAsync<TTemplate, TMutationEvent>(TMutationEvent mutationEvent, IDictionary<string, object>? headers = null)
        where TTemplate : class
        =>  TryMutateAsync<TMutationEvent>(Entity<TTemplate>.Name, mutationEvent, headers);

    /// <summary>Requests a projection from an entity by its registered name.</summary>
    /// <typeparam name="TProjection">The projection value type.</typeparam>
    /// <param name="entityName">The registered entity name.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns>A success flag and the projection value when available.</returns>
    Task<(bool Success, TProjection Projection)> TryGetProjectionAsync<TProjection>(string entityName, IDictionary<string, object>? headers = null);
    
    /// <summary>Requests a projection from the entity identified by its template type.</summary>
    /// <typeparam name="TTemplate">The entity template type.</typeparam>
    /// <typeparam name="TProjection">The projection value type.</typeparam>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns>A success flag and the projection value when available.</returns>
    Task<(bool Success, TProjection Projection)> TryGetProjectionAsync<TTemplate, TProjection>(IDictionary<string, object>? headers = null)
        where TTemplate : class
        => TryGetProjectionAsync<TProjection>(Entity<TTemplate>.Name, headers);

    /// <summary>Requests a parameterized, transactional read from an entity by its registered name.</summary>
    /// <typeparam name="TQuery">The query parameter type.</typeparam>
    /// <typeparam name="TResult">The query result type.</typeparam>
    /// <param name="entityName">The registered entity name.</param>
    /// <param name="query">The caller-supplied parameter.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns>A success flag and the result, including a null result when the query succeeds.</returns>
    /// <remarks>An unknown entity or query, a failed handler, or a request without a response returns an unsuccessful result.</remarks>
    Task<(bool Success, TResult Result)> TryQueryAsync<TQuery, TResult>(string entityName, TQuery query, IDictionary<string, object>? headers = null)
        where TQuery : IQuery<TResult>;

    /// <summary>Requests a parameterized, transactional read from the entity identified by its template type.</summary>
    /// <typeparam name="TTemplate">The entity template type.</typeparam>
    /// <typeparam name="TQuery">The query parameter type.</typeparam>
    /// <typeparam name="TResult">The query result type.</typeparam>
    /// <param name="query">The caller-supplied parameter.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns>A success flag and the result, including a null result when the query succeeds.</returns>
    Task<(bool Success, TResult Result)> TryQueryAsync<TTemplate, TQuery, TResult>(TQuery query, IDictionary<string, object>? headers = null)
        where TTemplate : class
        where TQuery : IQuery<TResult>
        => TryQueryAsync<TQuery, TResult>(Entity<TTemplate>.Name, query, headers);

    /// <summary>Sets a field on an entity by its registered name.</summary>
    /// <typeparam name="TFieldType">The field value type.</typeparam>
    /// <param name="entityName">The registered entity name.</param>
    /// <param name="fieldName">The registered field name.</param>
    /// <param name="fieldValue">The value to assign.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns><see langword="true"/> when the field update is consumed.</returns>
    Task<bool> TrySetFieldAsync<TFieldType>(string entityName, string fieldName, TFieldType fieldValue, IDictionary<string, object>? headers = null);

    /// <summary>Sets a field on the entity identified by its template type.</summary>
    /// <typeparam name="TTemplate">The entity template type.</typeparam>
    /// <typeparam name="TFieldType">The field value type.</typeparam>
    /// <param name="fieldName">The registered field name.</param>
    /// <param name="fieldValue">The value to assign.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns><see langword="true"/> when the field update is consumed.</returns>
    Task<bool> TrySetFieldAsync<TTemplate, TFieldType>(string fieldName, TFieldType fieldValue, IDictionary<string, object>? headers = null)
        where TTemplate : class
        => TrySetFieldAsync<TFieldType>(Entity<TTemplate>.Name, fieldName, fieldValue, headers);

    /// <summary>Clears a nullable field or removes a collection element from a related entity.</summary>
    /// <param name="entityName">The registered entity name.</param>
    /// <param name="fieldName">The field name or path.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns><see langword="true"/> when the deletion is consumed.</returns>
    Task<bool> TryDeleteFieldAsync(string entityName, string fieldName, IDictionary<string, object>? headers = null);

    /// <summary>Clears a field or removes a collection element from the entity identified by its template type.</summary>
    /// <typeparam name="TTemplate">The entity template type.</typeparam>
    /// <param name="fieldName">The field name or path.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns><see langword="true"/> when the deletion is consumed.</returns>
    Task<bool> TryDeleteFieldAsync<TTemplate>(string fieldName, IDictionary<string, object>? headers = null)
        where TTemplate : class
        => TryDeleteFieldAsync(Entity<TTemplate>.Name, fieldName, headers);

    /// <summary>Reads a field from an entity by its registered name.</summary>
    /// <typeparam name="TFieldType">The expected field value type.</typeparam>
    /// <param name="entityName">The registered entity name.</param>
    /// <param name="fieldName">The registered field name.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns>A success flag and the field value when the read is available.</returns>
    Task<(bool Success, TFieldType Field)> TryGetFieldAsync<TFieldType>(string entityName, string fieldName, IDictionary<string, object>? headers = null);

    /// <summary>Reads a field from the entity identified by its template type.</summary>
    /// <typeparam name="TTemplate">The entity template type.</typeparam>
    /// <typeparam name="TFieldType">The expected field value type.</typeparam>
    /// <param name="fieldName">The registered field name.</param>
    /// <param name="headers">Optional delivery headers.</param>
    /// <returns>A success flag and the field value when the read is available.</returns>
    Task<(bool Success, TFieldType Field)> TryGetFieldAsync<TTemplate, TFieldType>(string fieldName,
        IDictionary<string, object>? headers = null)
        where TTemplate : class
        => TryGetFieldAsync<TFieldType>(Entity<TTemplate>.Name, fieldName, headers);

}