using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;
using Stateflows.Common;
using Stateflows.Common.Extensions;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;
using Stateflows.Entities;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Stateflows.Extensions.MinimalAPIs.Attributes;
using Stateflows.Extensions.MinimalAPIs.Headers;

namespace Stateflows.Extensions.MinimalAPIs;

/// <summary>
/// Maps Minimal API endpoints for registered Entities. Elements of each Entity are collected while visiting and mapped
/// by <see cref="RegisterEndpoints"/>, combining compatible endpoints across registered versions.
/// </summary>
internal class EntityVisitor(
    IEndpointRouteBuilder rootRouteBuilder,
    Interceptor interceptor,
    ITypeMapper typeMapper,
    IPayloadsRegister payloadsRegister,
    string apiRoutePrefix
) : Entities.EntityVisitor
{
    internal sealed class EntityDefinition(string name, int version, BehaviorClass? ownerClass)
    {
        public string Name { get; } = name;
        public int Version { get; } = version;
        public BehaviorClass? OwnerClass { get; } = ownerClass;
        public Dictionary<string, EntityEndpoint> Endpoints { get; } = new();
        public Dictionary<string, string> EndpointErrors { get; } = new();
        public List<EntityFieldRoutes> NestedFieldRoutes { get; } = [];
        public bool HasInitializers { get; set; }
        public Dictionary<string, FieldAccess> FieldAccess { get; } = new();
        public Dictionary<(string Field, string Method), IAuthorizeData[]> AggregateAuthorization { get; } = new();
        public Dictionary<string, (IAuthorizeData[] Getter, IAuthorizeData[] Setter)> FieldAuthorizations { get; } = new();
    }

    internal sealed class EntityEndpoint(string kind, Type type, bool streamable, IAuthorizeData[] authorization,
        System.Action register)
    {
        public string Kind { get; } = kind;
        public Type Type { get; } = type;
        public bool Streamable { get; } = streamable;
        public IAuthorizeData[] Authorization { get; set; } = authorization;
        public Type? ResultType { get; init; }
        public System.Action Register { get; } = register;
        public HashSet<int> Versions { get; } = new();
    }

    private readonly Dictionary<string, Dictionary<string, List<EntityEndpoint>>> definitions = new();
    private readonly Dictionary<(BehaviorClass Owner, string Name), List<EntityDefinition>> embeddedDefinitions = new();
    private readonly Dictionary<string, HashSet<int>> definitionVersions = new();
    private EntityDefinition? current;
    private IEndpointRouteBuilder routeBuilder = rootRouteBuilder;

    public HateoasLinksRegistry HateoasLinks { get; } = new(apiRoutePrefix);

    // Runs after all configured interceptors, so it observes the final method and route of every entity endpoint.
    private readonly RouteConflictDetector routeConflicts = new();
    private Interceptor? cachedEntityInterceptor;
    private Interceptor entityInterceptor => cachedEntityInterceptor ??= new([interceptor, routeConflicts]);

    public override Task EntityAddingAsync<TTemplate>(string id, string entityName, int entityVersion,
        BehaviorClass? ownerClass, BehaviorClass? parentClass, bool hasDefaultInstance)
    {
        current = new EntityDefinition(entityName, entityVersion, ownerClass);

        return Task.CompletedTask;
    }

    public override Task EntityAddedAsync<TTemplate>(string id, string entityName, int entityVersion)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            foreach (var (fieldName, accessors) in current!.FieldAuthorizations)
            {
                if (current.Endpoints.TryGetValue("field-get:" + fieldName, out var getter))
                    getter.Authorization = GetFieldAuthorization(current, fieldName, HttpMethods.Get, accessors.Getter);
                if (current.Endpoints.TryGetValue("field-set:" + fieldName, out var setter))
                    setter.Authorization = GetFieldAuthorization(current, fieldName, HttpMethods.Put, accessors.Setter);
                if (current.Endpoints.TryGetValue("field-delete:" + fieldName, out var delete))
                    delete.Authorization = GetFieldAuthorization(current, fieldName, HttpMethods.Delete, accessors.Setter);
            }

            if (current!.OwnerClass is { } owner)
            {
                var key = (owner, entityName);
                if (!embeddedDefinitions.TryGetValue(key, out var embedded))
                    embeddedDefinitions.Add(key, embedded = []);
                embedded.Add(current);
                current = null;
                return Task.CompletedTask;
            }

            if (!current.HasInitializers)
            {
                current.Endpoints["event:" + Event<Initialize>.Name] =
                    new EntityEndpoint("initializer", typeof(Initialize), false, [],
                        () => RegisterEventEndpoint<Initialize>(entityName, [BehaviorStatus.NotInitialized]));
            }

            if (!definitions.TryGetValue(entityName, out var endpoints))
                definitions.Add(entityName, endpoints = new());
            if (!definitionVersions.TryGetValue(entityName, out var versions))
                definitionVersions.Add(entityName, versions = []);
            versions.Add(entityVersion);
            foreach (var (key, endpoint) in current.Endpoints)
            {
                if (!endpoints.TryGetValue(key, out var variants))
                    endpoints.Add(key, variants = []);
                var existing = variants.FirstOrDefault(variant =>
                    variant.Kind == endpoint.Kind && variant.Type == endpoint.Type &&
                    variant.Streamable == endpoint.Streamable && SameAuthorization(variant.Authorization, endpoint.Authorization));
                if (existing == null)
                    variants.Add(existing = endpoint);
                existing.Versions.Add(entityVersion);
            }
        }

        current = null;

        return Task.CompletedTask;
    }

    public override Task InitializerAddedAsync<TTemplate, TInitializationEvent>(string id, string entityName, int entityVersion, IReadOnlyList<string> eventNames)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            current!.HasInitializers = true;
            if (typeof(TInitializationEvent) == typeof(Payload))
            {
                foreach (var eventName in eventNames)
                    AddEventEndpoint(current, eventName, new EntityEndpoint("initializer", typeof(Payload), false, [],
                        () => RegisterPayloadEndpoint(entityName, eventName, [BehaviorStatus.NotInitialized])));
            }
            else
            {
                foreach (var (eventName, eventType, register) in GetMappedEndpoints<TInitializationEvent>(entityName, [BehaviorStatus.NotInitialized], null))
                    AddEventEndpoint(current, eventName, new EntityEndpoint("initializer", eventType, false, [], register));
            }
        }

        return Task.CompletedTask;
    }

    public override Task MutationAddedAsync<TTemplate, TMutationEvent>(string id, string entityName, int entityVersion, IReadOnlyList<string> eventNames)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            var methods = new[] { typeof(TTemplate) }.Concat(typeof(TTemplate).GetInterfaces())
                .SelectMany(type => type.GetMethods())
                .Where(method => method.GetCustomAttribute<MutationAttribute>() is { } attribute &&
                    method.GetParameters() is [var parameter] && parameter.ParameterType == typeof(TMutationEvent) &&
                    (typeof(TMutationEvent) != typeof(Payload) || attribute.EventNames.Any(eventNames.Contains)))
                .Distinct();
            var authorization = GetAccessorAuthorization(methods);
            if (typeof(TMutationEvent) == typeof(Payload))
            {
                foreach (var eventName in eventNames)
                    AddEventEndpoint(current!, eventName, new EntityEndpoint("mutation", typeof(Payload), false, authorization,
                        () => RegisterPayloadEndpoint(entityName, eventName, [BehaviorStatus.Initialized], authorization)));
            }
            else
            {
                foreach (var (eventName, eventType, register) in GetMappedEndpoints<TMutationEvent>(entityName, [BehaviorStatus.Initialized], authorization))
                    AddEventEndpoint(current!, eventName, new EntityEndpoint("mutation", eventType, false, authorization, register));
            }
        }

        return Task.CompletedTask;
    }

    public override Task ProjectionAddedAsync<TTemplate, TProjectionTemplate>(string id, string entityName, int entityVersion, PublishScope publishScope)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            var getters = new[] { typeof(TTemplate) }.Concat(typeof(TTemplate).GetInterfaces())
                .SelectMany(type => type.GetProperties())
                .Where(property => property.PropertyType == typeof(TProjectionTemplate) &&
                    property.IsDefined(typeof(ProjectionAttribute)))
                .Select(property => property.GetMethod)
                .Distinct();
            var authorization = GetAccessorAuthorization(getters);
            var streamable = publishScope.HasFlag(PublishScope.Self);
            AddEndpoint(current, "projection:" + Event.GetName(typeof(TProjectionTemplate)),
                new EntityEndpoint("projection", typeof(TProjectionTemplate), streamable, authorization,
                    () => RegisterProjectionEndpoint<TProjectionTemplate>(entityName, streamable, authorization)));
        }

        return Task.CompletedTask;
    }

    public override Task QueryAddedAsync<TTemplate, TQuery, TResult>(string id, string entityName, int entityVersion)
    {
        if (IsCurrent(entityName, entityVersion) && IsMappable(typeof(TQuery)))
        {
            var methods = new[] { typeof(TTemplate) }.Concat(typeof(TTemplate).GetInterfaces())
                .SelectMany(type => type.GetMethods())
                .Where(method => method.IsDefined(typeof(QueryAttribute), true) &&
                    method.ReturnType == typeof(TResult) &&
                    method.GetParameters() is [var parameter] && parameter.ParameterType == typeof(TQuery))
                .Distinct().ToArray();
            if (!methods.Any(method => method.IsDefined(typeof(NoApiMappingAttribute), true)))
            {
                var authorization = GetAccessorAuthorization(methods);
                AddEndpoint(current!, "query:" + Event.GetName(typeof(TQuery)),
                    new EntityEndpoint("query", typeof(TQuery), false, authorization,
                        () => RegisterQueryEndpoint<TQuery, TResult>(entityName, authorization))
                    { ResultType = typeof(TResult) });
            }
        }
        return Task.CompletedTask;
    }

    public override Task FieldAddedAsync<TTemplate, TField>(string id, string entityName, int entityVersion, string fieldName,
        bool hasDefaultValue, TField defaultValue, bool computed, FieldAccess access)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            current!.FieldAccess[fieldName] = access;
            var properties = new[] { typeof(TTemplate) }.Concat(typeof(TTemplate).GetInterfaces())
                .SelectMany(type => type.GetProperties())
                .Where(property => property.Name == fieldName && property.PropertyType == typeof(TField))
                .Distinct()
                .ToArray();
            if (properties.Any(property => property.IsDefined(typeof(NoApiMappingAttribute), inherit: true)))
            {
                return Task.CompletedTask;
            }
            var mapGetter = !properties.Any(property =>
                property.GetMethod?.IsDefined(typeof(NoApiMappingAttribute), inherit: true) == true);
            var mapSetter = !properties.Any(property =>
                property.SetMethod?.IsDefined(typeof(NoApiMappingAttribute), inherit: true) == true);
            var getterAuthorization = GetAccessorAuthorization(properties.Select(property => property.GetMethod));
            var setterAuthorization = GetAccessorAuthorization(properties.Select(property => property.SetMethod));
            var definition = current!;
            definition.FieldAuthorizations[fieldName] = (getterAuthorization, setterAuthorization);

            if (mapGetter && access.HasFlag(FieldAccess.Get))
            {
                AddEndpoint(definition, "field-get:" + fieldName,
                    new EntityEndpoint("field-get", typeof(TField), false, getterAuthorization,
                        () => RegisterFieldGetEndpoint<TField>(entityName, fieldName,
                            GetFieldAuthorization(definition, fieldName, HttpMethods.Get, getterAuthorization))));
            }

            if (mapSetter && access.HasFlag(FieldAccess.Set))
                AddEndpoint(definition, "field-set:" + fieldName,
                    new EntityEndpoint("field-set", typeof(TField), false, setterAuthorization,
                        () => RegisterFieldSetEndpoint<TField>(entityName, fieldName,
                            GetFieldAuthorization(definition, fieldName, HttpMethods.Put, setterAuthorization))));

            if (mapSetter && access.HasFlag(FieldAccess.Delete))
                AddEndpoint(definition, "field-delete:" + fieldName,
                    new EntityEndpoint("field-delete", typeof(DeleteField), false, setterAuthorization,
                        () => RegisterFieldDeleteEndpoint(entityName, fieldName,
                            GetFieldAuthorization(definition, fieldName, HttpMethods.Delete, setterAuthorization))));
        }

        return Task.CompletedTask;
    }

    public override Task StructuredFieldAddedAsync<TTemplate, TField>(string id, string entityName, int entityVersion,
        string fieldName, StructuredFieldDefinition definition)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            var currentAccess = current!.FieldAccess[fieldName];
            current.AggregateAuthorization[(fieldName, HttpMethods.Get)] = EntityFieldRoutes.AggregateAuthorization(definition, null, HttpMethods.Get);
            current.AggregateAuthorization[(fieldName, HttpMethods.Put)] = EntityFieldRoutes.AggregateAuthorization(definition, null, HttpMethods.Put);
            AddNestedEndpoint(current, entityName,
                new EntityFieldRoutes(typeof(TTemplate), fieldName, definition, null, currentAccess, CollectionFieldAccess.None),
                typeof(TField));
        }
        return Task.CompletedTask;
    }

    public override Task CollectionFieldAddedAsync<TTemplate, TCollection>(string id, string entityName, int entityVersion,
        string fieldName, CollectionFieldAccess access, CollectionFieldDefinition definition)
    {
        if (IsCurrent(entityName, entityVersion))
        {
            current!.AggregateAuthorization[(fieldName, HttpMethods.Get)] = EntityFieldRoutes.AggregateAuthorization(null, definition, HttpMethods.Get);
            AddNestedEndpoint(current, entityName,
                new EntityFieldRoutes(typeof(TTemplate), fieldName, null, definition, FieldAccess.None, access),
                typeof(TCollection));
        }
        return Task.CompletedTask;
    }

    private static IAuthorizeData[] GetAccessorAuthorization(IEnumerable<MethodInfo?> accessors)
        => accessors.OfType<MethodInfo>()
            .SelectMany(accessor => accessor.GetCustomAttributes(inherit: true).OfType<IAuthorizeData>())
            .ToArray();

    private static IAuthorizeData[] GetFieldAuthorization(EntityDefinition definition, string fieldName,
        string method, IAuthorizeData[] accessor)
        => definition.AggregateAuthorization.TryGetValue((fieldName, method), out var nested)
            ? accessor.Concat(nested).ToArray()
            : accessor;

    private void AddNestedEndpoint(EntityDefinition definition, string entityName, EntityFieldRoutes routes, Type fieldType)
    {
        if (definition.OwnerClass != null)
        {
            definition.NestedFieldRoutes.Add(routes);
            return;
        }

        var shape = string.Join("|", routes.Operations().Select(endpoint =>
            $"{endpoint.Method}:{endpoint.Route}:{endpoint.Type.AssemblyQualifiedName}:" +
            string.Join(",", endpoint.Authorization.Select(item => $"{item.Policy}/{item.Roles}/{item.AuthenticationSchemes}"))));
        AddEndpoint(definition, $"nested:{fieldType.FullName}:{shape}",
            new EntityEndpoint("nested-fields", fieldType, false, [],
                () => RegisterNestedFields(entityName, routes)));
    }

    private static bool SameAuthorization(IAuthorizeData[] first, IAuthorizeData[] second)
        => first.Select(item => (item.Policy, item.Roles, item.AuthenticationSchemes))
            .SequenceEqual(second.Select(item => (item.Policy, item.Roles, item.AuthenticationSchemes)));

    private static void AddEndpoint(EntityDefinition definition, string key, EntityEndpoint endpoint)
    {
        if (definition.Endpoints.TryGetValue(key, out var existing) &&
            (existing.Kind != endpoint.Kind || existing.Type != endpoint.Type ||
             existing.Streamable != endpoint.Streamable ||
             !SameAuthorization(existing.Authorization, endpoint.Authorization)))
        {
            var message = $"Stateflows Minimal APIs: entity '{definition.Name}' has incompatible endpoint '{key}' in version {definition.Version}.";
            if (definition.OwnerClass == null)
                throw new InvalidOperationException(message);
            definition.EndpointErrors[key] = message;
        }
        definition.Endpoints[key] = endpoint;
    }

    private static void AddEventEndpoint(EntityDefinition definition, string eventName, EntityEndpoint endpoint)
        => AddEndpoint(definition, "event:" + eventName, endpoint);

    private bool IsCurrent(string entityName, int entityVersion)
        => current != null && current.Name == entityName && current.Version == entityVersion;

    internal IReadOnlyList<EntityDefinition> GetEmbeddedDefinitions(BehaviorClass owner, string entityName)
        => embeddedDefinitions.TryGetValue((owner, $"{owner.Name}.entity.{entityName}"), out var result)
            ? result
            : [];

    public void RegisterEndpoints()
    {
        var standardEndpoints = new VersionedEndpointGroups<string>();
        foreach (var (name, endpoints) in definitions)
        {
            foreach (var version in definitionVersions[name])
            {
                standardEndpoints.Register(name, version, rootRouteBuilder, new EntityClass(name), HateoasLinks, group =>
                {
                    routeBuilder = group;
                    try
                    {
                        RegisterStandardEndpoints(name);
                    }
                    finally
                    {
                        routeBuilder = rootRouteBuilder;
                    }
                }, standardEndpoints: true);
            }
            var groups = new VersionedEndpointGroups<(string Key, EntityEndpoint Definition)>();
            foreach (var (key, variants) in endpoints)
            {
                foreach (var endpoint in variants)
                {
                    foreach (var version in endpoint.Versions)
                    {
                        groups.Register((key, endpoint), version, rootRouteBuilder, new EntityClass(name), HateoasLinks, group =>
                        {
                            routeBuilder = group;
                            try
                            {
                                endpoint.Register();
                            }
                            finally
                            {
                                routeBuilder = rootRouteBuilder;
                            }
                        });
                    }
                }
            }
        }
    }

    private static string GetRoute(string entityName, string suffix = "")
        => $"/{BehaviorType.Entity.ToResource()}/{entityName}/{{instance}}{suffix}";

    private static Dictionary<string, object> GetHeaders(bool implicitInitialization, HttpContext httpContext)
    {
        var headers = HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: !implicitInitialization);
        headers[EventHeaderNames.HttpContext] = new HttpContextHeader() { Context = httpContext };
        return headers;
    }

    internal static bool IsMappable(Type eventType)
        => !(
            eventType.GetCustomAttributes<NoApiMappingAttribute>().Any() ||
            eventType.IsAssignableTo(typeof(SystemEvent)) ||
            eventType.IsAssignableTo(typeof(Exception))
        );

    private IEnumerable<(string EventName, Type EventType, System.Action Register)> GetMappedEndpoints<TEvent>(string entityName,
        BehaviorStatus[] supportedStatuses, IAuthorizeData[]? authorization)
        => typeMapper.GetMappedTypes(typeof(TEvent))
            .Distinct()
            .Select(eventType => (
                Event.GetName(eventType),
                eventType,
                (System.Action)(() => RegisterEventEndpointMethod
                    .MakeGenericMethod(eventType)
                    .Invoke(this, [entityName, supportedStatuses, authorization]))
            ))
            .ToArray();

    private static readonly MethodInfo RegisterEventEndpointMethod = typeof(EntityVisitor)
        .GetMethod(nameof(RegisterEventEndpoint), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private void RegisterPayloadEndpoint(string entityName, string eventName, BehaviorStatus[] supportedStatuses,
        IAuthorizeData[]? authorization = null)
        => routeBuilder.RegisterPayloadEndpoint(entityInterceptor, BehaviorType.Entity, entityName,
            payloadsRegister.GetPayload(eventName), HateoasLinks, hasDefaultInstance: false, supportedStatuses, authorization);

    private void RegisterEventEndpoint<TEvent>(string entityName, BehaviorStatus[] supportedStatuses,
        IAuthorizeData[]? authorization = null)
    {
        if (!IsMappable(typeof(TEvent)))
        {
            return;
        }

        routeBuilder.RegisterEventEndpoint<TEvent>(entityInterceptor, BehaviorType.Entity, entityName, HateoasLinks,
            hasDefaultInstance: false, supportedStatuses, authorization);
    }

    private void RegisterStandardEndpoints(string entityName)
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var tags = $"{BehaviorType.Entity} {entityName}";

        var method = HttpMethods.Get;
        var route = $"/{BehaviorType.Entity.ToResource()}/{entityName}";
        if (entityInterceptor.BeforeGetInstancesEndpointDefinition(behaviorClass, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(route, [method], async (IStateflowsStorage storage, ITenantAccessor tenantAccessor) =>
                {
                    tenantAccessor.CurrentTenantId ??= "host";
                    var contextIds = await storage.GetAllContextIdsAsync([behaviorClass]);
                    return Results.Ok(contextIds.Select(id => new { Id = id }));
                })
                .WithTags(tags);

            entityInterceptor.AfterGetInstancesEndpointDefinition(behaviorClass, method, route, routeHandlerBuilder);
        }

        var statusMethod = HttpMethods.Get;
        var statusRoute = GetRoute(entityName, "/status");
        if (entityInterceptor.BeforeEventEndpointDefinition<EntityInfoRequest>(behaviorClass, isDefaultInstance: false, ref statusMethod, ref statusRoute))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                    statusRoute,
                    [statusMethod],
                    async (
                        string instance,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        [FromQuery] bool implicitInitialization = false,
                        [FromQuery] bool stream = false,
                        [FromQuery] bool dispatchOnly = false
                    ) =>
                    {
                        if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new EntityInfoRequest(), httpContext, stream, implicitInitialization);
                        if (stream)
                        {
                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                [Event<EntityInfo>.Name],
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder)
                            );

                            await WaitForAbortAsync(httpContext);

                            return Results.Empty;
                        }

                        var requestResult = await behavior.RequestAsync(
                            new EntityInfoRequest(),
                            HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: !implicitInitialization)
                        );
                        // status endpoint returns 200 regardless of entity status
                        if (requestResult.Status != EventStatus.Rejected)
                            requestResult.Status = EventStatus.Consumed;
                        return requestResult.ToResult(statusMethod, statusRoute, [], requestResult.Response, HateoasLinks);
                    }
                )
                .WithTags(tags);

            entityInterceptor.AfterEventEndpointDefinition<EntityInfoRequest>(behaviorClass, isDefaultInstance: false, statusMethod, statusRoute, routeHandlerBuilder);

            HateoasLinks.AddLink(
                entityName,
                new HateoasLink() { Rel = "status", Href = statusRoute, Method = statusMethod, IsDefaultInstance = false },
                [BehaviorStatus.NotInitialized, BehaviorStatus.Initialized]
            );
        }

        var notificationsMethod = HttpMethods.Get;
        var notificationsRoute = GetRoute(entityName, "/notifications");
        if (entityInterceptor.BeforeEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: false, ref notificationsMethod, ref notificationsRoute))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                    notificationsRoute,
                    [notificationsMethod],
                    async (
                        string instance,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        [FromQuery] string[] names,
                        [FromQuery] TimeSpan? period,
                        [FromQuery] bool stream = false
                    ) =>
                    {
                        if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (stream)
                        {
                            period ??= TimeSpan.FromSeconds(0);

                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                names,
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder),
                                DateTime.Now - period.Value
                            );

                            await WaitForAbortAsync(httpContext);

                            return Results.Empty;
                        }

                        period ??= TimeSpan.FromSeconds(60);
                        var notifications = (await behavior.GetNotificationsAsync(names, DateTime.Now - period)).ToArray();
                        var behaviorInfo = await behavior.GetBehaviorInfo(httpContext);
                        var sendResult = new SendResult(EventStatus.Consumed, new EventValidation(true));
                        return sendResult.ToResult(notificationsMethod, notificationsRoute, notifications, behaviorInfo, HateoasLinks);
                    })
                .WithTags(tags);

            entityInterceptor.AfterEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: false, notificationsMethod, notificationsRoute, routeHandlerBuilder);

            HateoasLinks.AddLink(
                entityName,
                new HateoasLink() { Rel = "notifications", Href = notificationsRoute, Method = notificationsMethod, IsDefaultInstance = false },
                [BehaviorStatus.Initialized]
            );
        }

        var resetMethod = HttpMethods.Delete;
        var resetRoute = GetRoute(entityName);
        if (entityInterceptor.BeforeEventEndpointDefinition<Reset>(behaviorClass, isDefaultInstance: false, ref resetMethod, ref resetRoute))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                    resetRoute,
                    [resetMethod],
                    async (
                        string instance,
                        IBehaviorLocator locator,
                        HttpContext httpContext,
                        [FromQuery] bool dispatchOnly = false,
                        [FromQuery] bool stream = false
                    ) =>
                    {
                        if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                        {
                            return Results.NotFound();
                        }

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new Reset(), httpContext, stream);
                        var sendResult = await behavior.ResetAsync(headers: HttpBehaviorVersion.Headers(httpContext));
                        var behaviorInfo = await behavior.GetBehaviorInfo(httpContext);
                        return sendResult.ToResult(resetMethod, resetRoute, [], behaviorInfo, HateoasLinks);
                    }
                )
                .WithTags(tags);

            entityInterceptor.AfterEventEndpointDefinition<Reset>(behaviorClass, isDefaultInstance: false, resetMethod, resetRoute, routeHandlerBuilder);

            HateoasLinks.AddLink(
                entityName,
                new HateoasLink() { Rel = "reset", Href = resetRoute, Method = resetMethod, IsDefaultInstance = false },
                [BehaviorStatus.Initialized]
            );
        }
    }

    private void RegisterQueryEndpoint<TQuery, TResult>(string entityName, IAuthorizeData[] authorization)
        where TQuery : IQuery<TResult>
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var method = HttpMethods.Post;
        var route = GetRoute(entityName, $"/queries/{Utils.GetEventName<TQuery>()}");
        if (!entityInterceptor.BeforeEventEndpointDefinition<TQuery>(behaviorClass, false, ref method, ref route))
            return;

        var handler = routeBuilder.MapMethods(route, [method], async (
            HttpContext httpContext, string instance, IBehaviorLocator locator, RequestBody<TQuery> payload,
            [FromQuery] bool implicitInitialization = false) =>
        {
            var (success, authorizationResult) = await Utils.AuthorizeEventAsync(typeof(TQuery), httpContext.RequestServices, httpContext);
            if (!success)
                return authorizationResult!;
            if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                return Results.NotFound();
            return await payload.RequestEndpointAsync<TQuery, TResult>(method, route, payload.Event, behavior,
                implicitInitialization, HateoasLinks, httpContext, includeDefaultResponse: true, allowDefaultRequest: true);
        }).WithTags($"{BehaviorType.Entity} {entityName}");
        if (authorization.Length > 0)
            handler.RequireAuthorization(authorization);
        entityInterceptor.AfterEventEndpointDefinition<TQuery>(behaviorClass, false, method, route, handler);
        HateoasLinks.AddLink(entityName,
            new HateoasLink { Rel = $"queries/{Utils.GetEventName<TQuery>()}", Href = route, Method = method },
            [BehaviorStatus.Initialized]);
    }

    private void RegisterProjectionEndpoint<TProjection>(string entityName, bool streamable, IAuthorizeData[] authorization)
    {
        var projectionType = typeof(TProjection);
        if (!IsMappable(projectionType))
        {
            return;
        }

        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var method = HttpMethods.Get;
        var route = GetRoute(entityName, $"/{Utils.GetEventName<TProjection>()}");
        if (!entityInterceptor.BeforeEventEndpointDefinition<ProjectionRequest<TProjection>>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            return;
        }

        async Task<IResult> HandleAsync(HttpContext httpContext, IServiceProvider serviceProvider, string instance,
            IBehaviorLocator locator, bool implicitInitialization, bool stream, bool dispatchOnly)
        {
            var (success, authorizationResult) = await Utils.AuthorizeEventAsync(projectionType, serviceProvider, httpContext);
            if (!success)
            {
                return authorizationResult!;
            }

            if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
            {
                return Results.NotFound();
            }

            if (dispatchOnly)
                return await behavior.DispatchEndpointAsync(new ProjectionRequest<TProjection>(), httpContext, stream, implicitInitialization);
            return streamable && stream
                ? await StreamProjectionAsync<TProjection>(httpContext, behavior, implicitInitialization, method, route, HateoasLinks)
                : await new RequestBody().RequestEndpointAsync<ProjectionRequest<TProjection>, TProjection>(method, route,
                    new ProjectionRequest<TProjection>(), behavior, implicitInitialization, HateoasLinks, httpContext);
        }

        // Unpublished projections use stream only to select the dispatch-only response format.
        var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                (
                    HttpContext httpContext,
                    IServiceProvider serviceProvider,
                    string instance,
                    IBehaviorLocator locator,
                    [FromQuery] bool implicitInitialization = false,
                    [FromQuery] bool stream = false,
                    [FromQuery] bool dispatchOnly = false
                ) => HandleAsync(httpContext, serviceProvider, instance, locator, implicitInitialization, stream, dispatchOnly)
            );

        routeHandlerBuilder.WithTags($"{BehaviorType.Entity} {entityName}");
        if (authorization.Length > 0)
            routeHandlerBuilder.RequireAuthorization(authorization);

        entityInterceptor.AfterEventEndpointDefinition<ProjectionRequest<TProjection>>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

        HateoasLinks.AddLink(
            entityName,
            new HateoasLink() { Rel = Utils.GetEventName<TProjection>(), Href = route, Method = method, IsDefaultInstance = false },
            [BehaviorStatus.Initialized]
        );
    }

    internal static async Task<IResult> StreamProjectionAsync<TProjection>(HttpContext httpContext, IBehavior behavior,
        bool implicitInitialization, string method, string route, Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> hateoasLinks,
        IBehavior? owner = null)
    {
        // Recalculations are held back until the current value is written, so the stream always starts with it.
        // A recalculation published just before the request is processed may therefore repeat the current value.
        var gate = new SemaphoreSlim(0, 1);
        await using var watcher = await behavior.WatchAsync(
            [Event<TProjection>.Name],
            async eventHolder =>
            {
                try
                {
                    await gate.WaitAsync(httpContext.RequestAborted);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    if (owner != null && eventHolder is EventHolder<TProjection> projection)
                    {
                        var forwarded = projection.Payload.ToEventHolder(projection.Headers, owner.Id);
                        forwarded.SentAt = projection.SentAt;
                        forwarded.TimeToLive = projection.TimeToLive;
                        forwarded.Retained = projection.Retained;
                        await httpContext.WriteEventAsync(forwarded);
                    }
                    else
                        await httpContext.WriteEventAsync(eventHolder);
                }
                finally
                {
                    gate.Release();
                }
            }
        );

        var headers = GetHeaders(implicitInitialization, httpContext);
        if (owner != null)
        {
            headers.Remove(EventHeaderNames.BehaviorVersion);
            headers.Remove(EventHeaderNames.EndpointDefinitionVersions);
            headers[EventHeaderNames.BehaviorEmbedding] = new BehaviorEmbedding { OwnerId = owner.Id, ParentId = owner.Id };
        }
        var requestResult = await behavior.RequestAsync(new ProjectionRequest<TProjection>(), headers);
        if (requestResult.Status != EventStatus.Consumed)
        {
            var behaviorInfo = await (owner ?? behavior).GetBehaviorInfo(httpContext);
            return requestResult.ToResult(method, route, [], behaviorInfo, hateoasLinks);
        }

        httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");
        await httpContext.WriteEventAsync(requestResult.Response.ToEventHolder(owner?.Id ?? behavior.Id));
        gate.Release();

        await WaitForAbortAsync(httpContext);

        return Results.Empty;
    }

    private void RegisterFieldDeleteEndpoint(string entityName, string fieldName, IAuthorizeData[] authorization)
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var method = HttpMethods.Delete;
        var route = GetRoute(entityName, $"/{fieldName.ToCamelCase()}");
        if (!entityInterceptor.BeforeEventEndpointDefinition<DeleteField>(behaviorClass, false, ref method, ref route))
            return;

        var handler = routeBuilder.MapMethods(route, [method], async (
            HttpContext httpContext, string instance, IBehaviorLocator locator,
            [FromQuery] bool implicitInitialization = true) =>
        {
            if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                return Results.NotFound();
            return await new RequestBody().SendEndpointAsync(method, route, new DeleteField { Name = fieldName },
                behavior, implicitInitialization, HateoasLinks, httpContext);
        }).WithTags($"{BehaviorType.Entity} {entityName}");
        if (authorization.Length > 0)
            handler.RequireAuthorization(authorization);
        entityInterceptor.AfterEventEndpointDefinition<DeleteField>(behaviorClass, false, method, route, handler);
        HateoasLinks.AddLink(entityName, new HateoasLink { Rel = fieldName.ToCamelCase(), Href = route, Method = method },
            [BehaviorStatus.Initialized]);
    }

    private static readonly MethodInfo RegisterNestedEndpointMethod = typeof(EntityVisitor)
        .GetMethod(nameof(RegisterNestedEndpoint), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private void RegisterNestedFields(string entityName, EntityFieldRoutes routes)
    {
        foreach (var endpoint in routes.Operations())
        {
            try
            {
                RegisterNestedEndpointMethod.MakeGenericMethod(endpoint.Type).Invoke(this, [entityName, endpoint]);
            }
            catch (TargetInvocationException exception) when (exception.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }
    }

    private void RegisterNestedEndpoint<TField>(string entityName, EntityFieldRoutes.Endpoint endpoint)
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var operation = endpoint.Method;
        var method = endpoint.Method;
        var route = GetRoute(entityName, endpoint.Route);
        var enabled = operation switch
        {
            "GET" => entityInterceptor.BeforeEventEndpointDefinition<FieldStateRequest<TField>>(behaviorClass, false, ref method, ref route),
            "PUT" => entityInterceptor.BeforeEventEndpointDefinition<FieldState<TField>>(behaviorClass, false, ref method, ref route),
            "DELETE" => entityInterceptor.BeforeEventEndpointDefinition<DeleteField>(behaviorClass, false, ref method, ref route),
            "POST" => entityInterceptor.BeforeEventEndpointDefinition<AppendField<TField>>(behaviorClass, false, ref method, ref route),
            _ => false
        };
        if (!enabled) return;
        var pattern = RoutePatternFactory.Parse(route);
        foreach (var part in endpoint.Parts.Where(part => part.IsKey))
            if (!pattern.PathSegments.Any(segment => segment.Parts is [RoutePatternParameterPart parameter] &&
                parameter.Name == part.Name && !parameter.IsCatchAll && !parameter.IsOptional))
                throw new InvalidOperationException($"Nested entity field endpoint route must retain the {{{part.Name}}} parameter as a path segment.");
        if (pattern.Parameters.Any(parameter => parameter.IsCatchAll))
            throw new InvalidOperationException("Nested entity field endpoint routes cannot use catch-all parameters.");

        async Task<IResult> HandleAsync(HttpContext context, string instance, IBehaviorLocator locator,
            bool implicitInitialization)
        {
            var fieldPath = endpoint.GetFieldPath(context, pattern);
            if (fieldPath == null)
                return Results.NotFound();
            if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                return Results.NotFound();

            if (operation == HttpMethods.Get)
                return await new RequestBody().RequestEndpointAsync<FieldStateRequest<TField>, FieldState<TField>>(method, route,
                    new FieldStateRequest<TField> { Name = fieldPath }, behavior, implicitInitialization, HateoasLinks, context);
            if (operation == HttpMethods.Delete)
                return (await new RequestBody().SendEndpointAsync(method, route, new DeleteField { Name = fieldPath },
                    behavior, implicitInitialization, HateoasLinks, context))!;
            if (!context.Request.HasJsonContentType())
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            RequestBody<TField>? payload;
            try
            {
                payload = EntityValue.ContainsFieldInterface(typeof(TField))
                    ? await StructuredFieldRequestBody<TField>.ReadAsync(context)
                    : await context.Request.ReadFromJsonAsync<RequestBody<TField>>(cancellationToken: context.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }
            if (payload == null) return Results.BadRequest();
            if (operation == HttpMethods.Post)
                return (await payload.SendEndpointAsync(method, route,
                    new AppendField<TField> { Name = fieldPath, Value = payload.Event }, behavior,
                    implicitInitialization, HateoasLinks, context))!;
            return (await payload.SendEndpointAsync(method, route,
                new FieldState<TField> { Name = fieldPath, Value = payload.Event }, behavior,
                implicitInitialization, HateoasLinks, context))!;
        }

        var handler = routeBuilder.MapMethods(route, [method], (HttpContext context, string instance,
            IBehaviorLocator locator, [FromQuery] bool? implicitInitialization = null) =>
            HandleAsync(context, instance, locator, implicitInitialization ?? operation != HttpMethods.Get));
        if (operation == HttpMethods.Put || operation == HttpMethods.Post)
            handler.Accepts<RequestBody<TField>>("application/json");

        handler.WithTags($"{BehaviorType.Entity} {entityName}");
        if (endpoint.Parts.Any(part => part.IsKey))
            handler.AddOpenApiOperationTransformer(async (operationDescription, context, cancellationToken) =>
            {
                operationDescription.Parameters ??= [];
                foreach (var part in endpoint.Parts.Where(part => part.IsKey))
                    operationDescription.Parameters.Add(new OpenApiParameter
                    {
                        Name = part.Name,
                        In = ParameterLocation.Path,
                        Required = true,
                        Schema = await context.GetOrCreateSchemaAsync(part.KeyType ?? typeof(int), null, cancellationToken)
                    });
            });
        if (endpoint.Authorization.Count > 0)
            handler.RequireAuthorization(endpoint.Authorization.ToArray());
        switch (operation)
        {
            case "GET":
                entityInterceptor.AfterEventEndpointDefinition<FieldStateRequest<TField>>(behaviorClass, false, method, route, handler);
                break;
            case "PUT":
                entityInterceptor.AfterEventEndpointDefinition<FieldState<TField>>(behaviorClass, false, method, route, handler);
                break;
            case "DELETE":
                entityInterceptor.AfterEventEndpointDefinition<DeleteField>(behaviorClass, false, method, route, handler);
                break;
            case "POST":
                entityInterceptor.AfterEventEndpointDefinition<AppendField<TField>>(behaviorClass, false, method, route, handler);
                break;
        }
    }

    private void RegisterFieldGetEndpoint<TField>(string entityName, string fieldName, IAuthorizeData[] authorization)
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var method = HttpMethods.Get;
        var route = GetRoute(entityName, $"/{fieldName.ToCamelCase()}");
        if (!entityInterceptor.BeforeEventEndpointDefinition<FieldStateRequest<TField>>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            return;
        }

        var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    HttpContext httpContext,
                    string instance,
                    IBehaviorLocator locator,
                    [FromQuery] bool implicitInitialization = false,
                    [FromQuery] bool dispatchOnly = false,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                    {
                        return Results.NotFound();
                    }

                    if (dispatchOnly)
                        return await behavior.DispatchEndpointAsync(new FieldStateRequest<TField> { Name = fieldName },
                            httpContext, stream, implicitInitialization);
                    return await new RequestBody().RequestEndpointAsync<FieldStateRequest<TField>, FieldState<TField>>(method, route,
                        new FieldStateRequest<TField>() { Name = fieldName }, behavior, implicitInitialization, HateoasLinks, httpContext);
                }
            )
            .WithTags($"{BehaviorType.Entity} {entityName}");

        if (authorization.Length > 0)
        {
            routeHandlerBuilder.RequireAuthorization(authorization);
        }

        entityInterceptor.AfterEventEndpointDefinition<FieldStateRequest<TField>>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

        HateoasLinks.AddLink(
            entityName,
            new HateoasLink() { Rel = fieldName.ToCamelCase(), Href = route, Method = method, IsDefaultInstance = false },
            [BehaviorStatus.Initialized]
        );
    }

    private void RegisterFieldSetEndpoint<TField>(string entityName, string fieldName, IAuthorizeData[] authorization)
    {
        var behaviorClass = new EntityClass(entityName).BehaviorClass;
        var method = HttpMethods.Put;
        var route = GetRoute(entityName, $"/{fieldName.ToCamelCase()}");
        if (!entityInterceptor.BeforeEventEndpointDefinition<FieldState<TField>>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            return;
        }

        async Task<IResult> HandleAsync(HttpContext httpContext, string instance, IBehaviorLocator locator,
            RequestBody<TField> payload, bool implicitInitialization, bool dispatchOnly, bool stream)
        {
            if (!locator.TryLocateBehavior(new EntityClass(entityName).ToId(instance), out var behavior))
                return Results.NotFound();

            if (dispatchOnly)
                return await behavior.DispatchEndpointAsync(
                    new FieldState<TField> { Name = fieldName, Value = payload.Event },
                    httpContext, stream, implicitInitialization);

            return await payload.SendEndpointAsync(method, route,
                new FieldState<TField>() { Name = fieldName, Value = payload.Event }, behavior, implicitInitialization, HateoasLinks, httpContext);
        }

        var structured = EntityValue.ContainsFieldInterface(typeof(TField));
        var routeHandlerBuilder = structured
            ? routeBuilder.MapBehaviorMethods(route, [method], async (
                HttpContext httpContext,
                string instance,
                IBehaviorLocator locator,
                StructuredFieldRequestBody<TField> payload,
                [FromQuery] bool implicitInitialization = true,
                [FromQuery] bool dispatchOnly = false,
                [FromQuery] bool stream = false) =>
                    await HandleAsync(httpContext, instance, locator, payload, implicitInitialization, dispatchOnly, stream))
            : routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    HttpContext httpContext,
                    string instance,
                    IBehaviorLocator locator,
                    RequestBody<TField> payload,
                    [FromQuery] bool implicitInitialization = true,
                    [FromQuery] bool dispatchOnly = false,
                    [FromQuery] bool stream = false) =>
                        await HandleAsync(httpContext, instance, locator, payload, implicitInitialization, dispatchOnly, stream));
        if (structured)
            routeHandlerBuilder.Accepts<RequestBody<TField>>("application/json");
        routeHandlerBuilder.WithTags($"{BehaviorType.Entity} {entityName}");

        if (authorization.Length > 0)
        {
            routeHandlerBuilder.RequireAuthorization(authorization);
        }

        entityInterceptor.AfterEventEndpointDefinition<FieldState<TField>>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

        HateoasLinks.AddLink(
            entityName,
            new HateoasLink() { Rel = fieldName.ToCamelCase(), Href = route, Method = method, IsDefaultInstance = false },
            [BehaviorStatus.Initialized]
        );
    }

    private static async Task WaitForAbortAsync(HttpContext httpContext)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, httpContext.RequestAborted);
        }
        catch (OperationCanceledException)
        { }
    }

    /// <summary>
    /// Fails endpoint mapping when two entity endpoints resolve to the same HTTP method and route
    /// (f.e. a field named "Status" and the standard status endpoint).
    /// </summary>
    private sealed class RouteConflictDetector : EndpointDefinitionInterceptor
    {
        private readonly Dictionary<string, string> routes = new(StringComparer.OrdinalIgnoreCase);
        private void Register(string method, string route, string description)
        {
            var normalizedRoute = Regex.Replace(route, @"(?<!\{)\{(\*{0,2})[^{}: ?=]+(?=[:?=}])", "{$1_");
            var version = EndpointMappingScope.Current?.Version ?? 0;
            var key = $"{version}:{method} {normalizedRoute}";
            if (routes.TryGetValue(key, out var existing))
            {
                throw new InvalidOperationException(
                    $"Stateflows Minimal APIs: endpoint {method} {route} for {description} conflicts with endpoint for {existing}. Change the route of one of them using endpoint configuration or an interceptor.");
            }

            routes.Add(key, description);
        }

        public override bool BeforeEventEndpointDefinition<TEvent>(BehaviorClass behaviorClass, bool isDefaultInstance, ref string method, ref string route)
        {
            Register(method, route, $"{behaviorClass.Type} '{behaviorClass.Name}' event '{Event<TEvent>.Name}'");
            return true;
        }

        public override bool BeforeGetInstancesEndpointDefinition(BehaviorClass behaviorClass, ref string method, ref string route)
        {
            Register(method, route, $"{behaviorClass.Type} '{behaviorClass.Name}' instances");
            return true;
        }
    }
}
