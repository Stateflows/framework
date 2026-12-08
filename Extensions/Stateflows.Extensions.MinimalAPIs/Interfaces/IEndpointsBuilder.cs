using Microsoft.AspNetCore.Routing;
using Stateflows.Common;
using Stateflows.Entities;

namespace Stateflows.Extensions.MinimalAPIs;

/// <summary>Maps custom HTTP endpoints for a behavior class or an active state/node scope.</summary>
/// <remarks>
/// Patterns are appended to the behavior's instance route. When the class has a default instance,
/// a route without the instance segment is also mapped. The returned group configures both routes.
/// State-scoped and structured-node-scoped endpoints are filtered by the active configuration.
/// <para>
/// The <c>Expose</c> methods explicitly map operations of embedded entities under the owning behavior's
/// instance route. Their entity-name segment removes an interface's leading <c>I</c> and a trailing
/// <c>Entity</c>, then uses camel case. The remaining path follows the entity Minimal API.
/// Entity access flags, API mapping exclusions, and authorization remain in effect. Invalid exposures
/// fail endpoint mapping. Root exposures are available while the owner is initialized; nested exposures
/// require their state or node to be active. Register <c>AddStateflowsMinimalAPIs()</c> before building the host.
/// </para>
/// <para>
/// If an operation is exposed in multiple active scopes, the most deeply nested scope supplies its
/// endpoint conventions; equally deep scopes use registration order. Field paths containing collection
/// keys expose the specified key, not every element of the collection.
/// </para>
/// See <see href="https://github.com/Stateflows/framework/wiki/6.4.-Minimal-APIs"/>.
/// </remarks>
public interface IEndpointsBuilder
{
    /// <summary>Maps a custom GET endpoint.</summary>
    /// <param name="pattern">Route suffix, including any leading slash and route parameters.</param>
    /// <param name="handler">Minimal API handler; behavior endpoint context parameters are supplied by Stateflows.</param>
    /// <returns>The route group to which endpoint conventions, such as authorization, can be applied.</returns>
    RouteGroupBuilder AddGet(string pattern, Delegate handler);
    /// <summary>Maps a custom POST endpoint.</summary>
    /// <param name="pattern">Route suffix, including any leading slash and route parameters.</param>
    /// <param name="handler">Minimal API handler; behavior endpoint context parameters are supplied by Stateflows.</param>
    /// <returns>The route group containing the mapped endpoints.</returns>
    RouteGroupBuilder AddPost(string pattern, Delegate handler);
    /// <summary>Maps a custom PATCH endpoint.</summary>
    /// <param name="pattern">Route suffix, including any leading slash and route parameters.</param>
    /// <param name="handler">Minimal API handler; behavior endpoint context parameters are supplied by Stateflows.</param>
    /// <returns>The route group containing the mapped endpoints.</returns>
    RouteGroupBuilder AddPatch(string pattern, Delegate handler);
    /// <summary>Maps a custom PUT endpoint.</summary>
    /// <param name="pattern">Route suffix, including any leading slash and route parameters.</param>
    /// <param name="handler">Minimal API handler; behavior endpoint context parameters are supplied by Stateflows.</param>
    /// <returns>The route group containing the mapped endpoints.</returns>
    RouteGroupBuilder AddPut(string pattern, Delegate handler);
    /// <summary>Maps a custom DELETE endpoint.</summary>
    /// <param name="pattern">Route suffix, including any leading slash and route parameters.</param>
    /// <param name="handler">Minimal API handler; behavior endpoint context parameters are supplied by Stateflows.</param>
    /// <returns>The route group containing the mapped endpoints.</returns>
    RouteGroupBuilder AddDelete(string pattern, Delegate handler);
    /// <summary>Maps a custom endpoint for the specified HTTP methods.</summary>
    /// <param name="pattern">Route suffix, including any leading slash and route parameters.</param>
    /// <param name="methods">HTTP methods accepted by the endpoint.</param>
    /// <param name="handler">Minimal API handler; behavior endpoint context parameters are supplied by Stateflows.</param>
    /// <returns>The route group containing the mapped endpoints.</returns>
    RouteGroupBuilder AddMethods(string pattern, string[] methods, Delegate handler);

    /// <summary>Exposes a readable field of an embedded entity.</summary>
    RouteGroupBuilder ExposeFieldGet<TField>(string entityName, string fieldName)
        => throw new NotSupportedException("This endpoint builder does not support embedded entity endpoints.");
    /// <summary>Exposes a readable field of the entity identified by its template.</summary>
    RouteGroupBuilder ExposeFieldGet<TTemplate, TField>(string fieldName) where TTemplate : class
        => ExposeFieldGet<TField>(Entity<TTemplate>.Name, fieldName);
    /// <summary>Exposes a writable field of an embedded entity.</summary>
    RouteGroupBuilder ExposeFieldSet<TField>(string entityName, string fieldName)
        => throw new NotSupportedException("This endpoint builder does not support embedded entity endpoints.");
    /// <summary>Exposes a writable field of the entity identified by its template.</summary>
    RouteGroupBuilder ExposeFieldSet<TTemplate, TField>(string fieldName) where TTemplate : class
        => ExposeFieldSet<TField>(Entity<TTemplate>.Name, fieldName);
    /// <summary>Exposes deletion of a field of an embedded entity.</summary>
    RouteGroupBuilder ExposeFieldDelete(string entityName, string fieldName)
        => throw new NotSupportedException("This endpoint builder does not support embedded entity endpoints.");
    /// <summary>Exposes deletion of a field of the entity identified by its template.</summary>
    RouteGroupBuilder ExposeFieldDelete<TTemplate>(string fieldName) where TTemplate : class
        => ExposeFieldDelete(Entity<TTemplate>.Name, fieldName);
    /// <summary>Exposes a typed mutation of an embedded entity.</summary>
    RouteGroupBuilder ExposeMutation<TMutation>(string entityName)
        => throw new NotSupportedException("This endpoint builder does not support embedded entity endpoints.");
    /// <summary>Exposes a typed mutation of the entity identified by its template.</summary>
    RouteGroupBuilder ExposeMutation<TTemplate, TMutation>() where TTemplate : class
        => ExposeMutation<TMutation>(Entity<TTemplate>.Name);
    /// <summary>Exposes a named payload mutation of an embedded entity. Use this instead of <c>ExposeMutation&lt;Payload&gt;</c>.</summary>
    RouteGroupBuilder ExposePayloadMutation(string entityName, string payloadName)
        => throw new NotSupportedException("This endpoint builder does not support embedded entity endpoints.");
    /// <summary>Exposes a named payload mutation of the entity identified by its template.</summary>
    RouteGroupBuilder ExposePayloadMutation<TTemplate>(string payloadName) where TTemplate : class
        => ExposePayloadMutation(Entity<TTemplate>.Name, payloadName);
    /// <summary>Exposes a projection of an embedded entity.</summary>
    RouteGroupBuilder ExposeProjection<TProjection>(string entityName)
        => throw new NotSupportedException("This endpoint builder does not support embedded entity endpoints.");
    /// <summary>Exposes a projection of the entity identified by its template.</summary>
    RouteGroupBuilder ExposeProjection<TTemplate, TProjection>() where TTemplate : class
        => ExposeProjection<TProjection>(Entity<TTemplate>.Name);
    /// <summary>Exposes a query of an embedded entity.</summary>
    RouteGroupBuilder ExposeQuery<TQuery, TResult>(string entityName) where TQuery : IQuery<TResult>
        => throw new NotSupportedException("This endpoint builder does not support embedded entity endpoints.");
    /// <summary>Exposes a query of the entity identified by its template.</summary>
    RouteGroupBuilder ExposeQuery<TTemplate, TQuery, TResult>() where TTemplate : class where TQuery : IQuery<TResult>
        => ExposeQuery<TQuery, TResult>(Entity<TTemplate>.Name);
}