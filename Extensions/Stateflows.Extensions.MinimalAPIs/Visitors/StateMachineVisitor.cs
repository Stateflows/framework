using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;
using Stateflows.Common;
using Stateflows.Common.Extensions;
using Stateflows.Common.Interfaces;
using Stateflows.Extensions.MinimalAPIs.Attributes;
using Stateflows.StateMachines;
using Microsoft.Extensions.DependencyInjection;

namespace Stateflows.Extensions.MinimalAPIs;

internal class StateMachineVisitor(
    IEndpointRouteBuilder routeBuilder,
    Interceptor interceptor,
    ITypeMapper typeMapper,
    string apiRoutePrefix,
    EmbeddedEndpointRegistry embeddedEndpoints
) : StateMachines.StateMachineVisitor, IBehaviorClassVisitor, ITypeVisitor
{
    public EmbeddedEndpointRegistry EmbeddedEndpoints => embeddedEndpoints;
    public IEndpointRouteBuilder RouteBuilder => routeBuilder;
    public Interceptor Interceptor => interceptor;
    private bool hasInitializers;
    private int currentVersion;
    private readonly VersionedEndpointGroups<(string BehaviorName, Type EventType)> Triggers = new();
    private readonly VersionedEndpointGroups<(string BehaviorName, string EventName)> PayloadTriggers = new();
    private readonly VersionedEndpointGroups<string> standardEndpoints = new();
    private readonly Dictionary<BehaviorClass, (HashSet<int> Versions, bool HasDefault)> definitions = new();
    private readonly VersionedEndpointGroups<(BehaviorClass Class, string? Scope, object Definition)> customEndpoints = new();
    private readonly Dictionary<string, string> VertexNames = new();
    private static readonly MethodInfo RegisterRequestMethod = typeof(StateMachineVisitor).GetMethod(
        nameof(RegisterRequestEndpoint),
        BindingFlags.Instance | BindingFlags.NonPublic
    )!;

    private string CurrentStateMachineName = string.Empty;
    private BehaviorStatus[] SupportedStatuses = [];

    // private BehaviorClass? OwnerClass = null;
    public bool HasDefaultInstance { get; private set; } = false;

    public void Visit<T>()
    {
        RegisterEventEndpoint<T>(CurrentStateMachineName, SupportedStatuses);
    }

    public HateoasLinksRegistry HateoasLinks { get; } = new(apiRoutePrefix);

    public override Task InitializerAddedAsync<TInitializationEvent>(string id, string stateMachineName, int stateMachineVersion, IReadOnlyList<string> eventNames)
    {
        hasInitializers = true;

        CurrentStateMachineName = stateMachineName;
        SupportedStatuses = [BehaviorStatus.NotInitialized];
        RegisterEvents<TInitializationEvent>(stateMachineName, eventNames);
        CurrentStateMachineName = string.Empty;
        SupportedStatuses = [];

        return Task.CompletedTask;
    }

    public override Task TransitionAddedAsync<TEvent>(string id, string stateMachineName, int stateMachineVersion, string sourceVertexName,
        string? targetVertexName, bool isElse, bool isLocal, bool polymorphic, IReadOnlyList<string> eventNames)
    {
        CurrentStateMachineName = stateMachineName;
        SupportedStatuses = [BehaviorStatus.Initialized];
        RegisterEvents<TEvent>(stateMachineName, eventNames);
        CurrentStateMachineName = string.Empty;
        SupportedStatuses = [];

        return Task.CompletedTask;
    }

    private void RegisterEvents<TEvent>(string stateMachineName, IReadOnlyList<string> eventNames)
    {
        if (typeof(TEvent) != typeof(Payload))
        {
            typeMapper.VisitMappedTypes<TEvent>(this);
            return;
        }
        var events = routeBuilder.ServiceProvider.GetRequiredService<IPayloadsRegister>();
        foreach (var name in eventNames)
        {
            PayloadTriggers.Register((stateMachineName, name), currentVersion, routeBuilder,
                new StateMachineClass(stateMachineName), HateoasLinks, group =>
                    group.RegisterPayloadEndpoint(interceptor, BehaviorType.StateMachine, stateMachineName,
                        events.GetPayload(name), HateoasLinks, HasDefaultInstance, SupportedStatuses), SupportedStatuses);
        }
    }

    public override Task HostedBehaviorEventAddedAsync<TEvent>(string id, string stateMachineName, int stateMachineVersion,
        string hostedBehaviorId, IReadOnlyList<string> eventNames)
        => TransitionAddedAsync<TEvent>(id, stateMachineName, stateMachineVersion, hostedBehaviorId, null, false, false, false, eventNames);
    public override Task StateMachineAddingAsync(string id, string stateMachineName, int stateMachineVersion,
        BehaviorClass? owner, BehaviorClass? parent, bool hasDefaultInstance)
    {
        HasDefaultInstance = hasDefaultInstance;
        currentVersion = stateMachineVersion;
        hasInitializers = false;
        var behaviorClass = new StateMachineClass(stateMachineName).BehaviorClass;
        if (!definitions.TryGetValue(behaviorClass, out var definition))
            definitions.Add(behaviorClass, definition = (new HashSet<int>(), hasDefaultInstance));
        definition.Versions.Add(stateMachineVersion);

        return Task.CompletedTask;
    }

    public override Task StateMachineAddedAsync(string id, string stateMachineName, int stateMachineVersion)
    {
        standardEndpoints.Register(stateMachineName, stateMachineVersion, routeBuilder,
            new StateMachineClass(stateMachineName), HateoasLinks, group =>
        {
            var previous = routeBuilder;
            routeBuilder = group;
            try
            {
                RegisterStandardEndpoints(stateMachineName);
                if (HasDefaultInstance)
                    RegisterDefaultInstanceEndpoints(stateMachineName);
            }
            finally
            {
                routeBuilder = previous;
            }
        }, standardEndpoints: true);
        RegisterRemainingEndpoints(stateMachineName);
        
        return Task.CompletedTask;
    }

    private void RegisterEventEndpoint<TEvent>(string stateMachineName, BehaviorStatus[]? supportedStatuses = null)
    {
        var eventType = typeof(TEvent);
        if (
            eventType.GetCustomAttributes<NoApiMappingAttribute>().Any() ||
            eventType.IsAssignableTo(typeof(SystemEvent)) ||
            eventType.IsAssignableTo(typeof(Payload)) ||
            eventType.IsAssignableTo(typeof(Exception))
        )
        {
            return;
        }

        Triggers.Register((stateMachineName, eventType), currentVersion,
            routeBuilder, new StateMachineClass(stateMachineName), HateoasLinks, group =>
        {
            if (eventType.IsRequest())
            {
                var responseType = eventType
                    .GetInterfaces()
                    .First(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>))
                    .GetGenericArguments()
                    .First();

                var method = RegisterRequestMethod.MakeGenericMethod(eventType, responseType);
                method.Invoke(
                    this,
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    null,
                    [stateMachineName, group, supportedStatuses],
                    null
                );
            }
            else
            {
                RegisterEventEndpoint<TEvent>(stateMachineName, group, supportedStatuses);
            }
        }, supportedStatuses ?? [BehaviorStatus.Initialized]);
    }

    private void RegisterRemainingEndpoints(string stateMachineName)
    {
        if (hasInitializers)
        {
            return;
        }

        RegisterEventEndpoint<Initialize>(stateMachineName, [BehaviorStatus.NotInitialized]);
    }

    private void RegisterEventEndpoint<TEvent>(string stateMachineName, IEndpointRouteBuilder stateMachine, BehaviorStatus[]? supportedStatuses = null)
        => stateMachine.RegisterEventEndpoint<TEvent>(interceptor, BehaviorType.StateMachine, stateMachineName, HateoasLinks, HasDefaultInstance, supportedStatuses);

    private void RegisterRequestEndpoint<TRequest, TResponse>(string stateMachineName, IEndpointRouteBuilder stateMachine, BehaviorStatus[]? supportedStatuses = null)
        where TRequest : IRequest<TResponse>
        => stateMachine.RegisterRequestEndpoint<TRequest, TResponse>(interceptor, BehaviorType.StateMachine, stateMachineName, HateoasLinks, HasDefaultInstance, supportedStatuses);

    private void RegisterStandardEndpoints(string stateMachineName)
    {
        var behaviorClass = new StateMachineClass(stateMachineName);

        var method = HttpMethods.Get;
        var route = $"/stateMachines/{stateMachineName}";
        if (interceptor.BeforeGetInstancesEndpointDefinition(behaviorClass, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(route, [method], async (IStateflowsStorage storage, ITenantAccessor tenantAccessor) =>
            {
                BehaviorClass[] actionClasses = [new StateMachineClass(stateMachineName)];
                tenantAccessor.CurrentTenantId ??= "host";
                var contextIds = await storage.GetAllContextIdsAsync(actionClasses);
                return Results.Ok(contextIds.Select(id => new { Id = id }));
            })
            .WithTags($"{BehaviorType.StateMachine} {stateMachineName}");

            interceptor.AfterGetInstancesEndpointDefinition(behaviorClass, method, route, routeHandlerBuilder);
        }

        route = $"/stateMachines/{stateMachineName}/{{instance}}/status";
        method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<StateMachineInfoRequest>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    string instance,
                    IStateMachineLocator locator,
                    HttpContext httpContext,
                    [FromQuery] bool implicitInitialization = false,
                    [FromQuery] bool stream = false,
                    [FromQuery] bool dispatchOnly = false
                ) =>
                {
                    if (locator.TryLocateStateMachine(new StateMachineId(stateMachineName, instance), out var behavior))
                    {
                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new StateMachineInfoRequest(), httpContext, stream, implicitInitialization);
                        if (stream)
                        {
                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                [Event<StateMachineInfo>.Name],
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder)
                            );

                            while (!httpContext.RequestAborted.IsCancellationRequested)
                            {
                                await Task.Delay(1000);
                            }

                            return Results.Empty;
                        }
                        else
                        {
                            var result =
                                await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: !implicitInitialization));
                            // workaround for return code 200 regardless behavior actual status
                            if (result.Status != EventStatus.Rejected)
                                result.Status = EventStatus.Consumed;
                            return result.ToResult(method ?? "[no method]", route ?? "[no path]", [], result.Response, HateoasLinks);
                        }
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.StateMachine} {stateMachineName}");

            interceptor.AfterEventEndpointDefinition<StateMachineInfoRequest>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "status",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = false
                },
                [BehaviorStatus.NotInitialized, BehaviorStatus.Initialized, BehaviorStatus.Finalized]
            );
        }

        route = $"/stateMachines/{stateMachineName}/{{instance}}/notifications";
        method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    string instance,
                    IStateMachineLocator locator,
                    HttpContext httpContext,
                    [FromQuery] string[] names,
                    [FromQuery] TimeSpan? period,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (locator.TryLocateStateMachine(new StateMachineId(stateMachineName, instance), out var behavior))
                    {
                        if (stream)
                        {
                            period ??= TimeSpan.FromSeconds(0);

                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                names,
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder),
                                DateTime.Now - period.Value
                            );

                            while (!httpContext.RequestAborted.IsCancellationRequested)
                            {
                                await Task.Delay(1000);
                            }

                            return Results.Empty;
                        }
                        else
                        {
                            period ??= TimeSpan.FromSeconds(60);
                        
                            var notifications = (await behavior.GetNotificationsAsync(names, DateTime.Now - period.Value)).ToArray();
                            var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true))).Response;
                        
                            var sendResult = new SendResult(EventStatus.Consumed, new EventValidation(true));
                            return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", notifications, behaviorInfo, HateoasLinks);
                        }
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.StateMachine} {stateMachineName}");

            interceptor.AfterEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "notifications",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = false
                },
                [BehaviorStatus.Initialized, BehaviorStatus.Finalized]
            );
        }

        route = $"/stateMachines/{stateMachineName}/{{instance}}/finalize";
        method = HttpMethods.Post;
        if (interceptor.BeforeEventEndpointDefinition<Finalize>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    string instance,
                    IStateMachineLocator locator,
                    HttpContext httpContext,
                    [FromQuery] bool dispatchOnly = false,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (locator.TryLocateStateMachine(new StateMachineId(stateMachineName, instance), out var behavior))
                    {
                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new Finalize(), httpContext, stream);
                        var sendResult = await behavior.FinalizeAsync(headers: HttpBehaviorVersion.Headers(httpContext));
                        var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true))).Response;
                        return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", [], behaviorInfo, HateoasLinks);
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.StateMachine} {stateMachineName}");

            interceptor.AfterEventEndpointDefinition<Finalize>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "finalize",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = false
                },
                [BehaviorStatus.Initialized]
            );
        }

        route = $"/stateMachines/{stateMachineName}/{{instance}}";
        method = HttpMethods.Delete;
        if (interceptor.BeforeEventEndpointDefinition<Reset>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    string instance,
                    IStateMachineLocator locator,
                    HttpContext httpContext,
                    [FromQuery] bool dispatchOnly = false,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (locator.TryLocateStateMachine(new StateMachineId(stateMachineName, instance), out var behavior))
                    {
                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new Reset(), httpContext, stream);
                        var sendResult = await behavior.ResetAsync(headers: HttpBehaviorVersion.Headers(httpContext));
                        var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true))).Response;
                        return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", [], behaviorInfo, HateoasLinks);
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.StateMachine} {stateMachineName}");

            interceptor.AfterEventEndpointDefinition<Reset>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "reset",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = false
                },
                [BehaviorStatus.Initialized, BehaviorStatus.Finalized]
            );
        }
    }

    private void RegisterDefaultInstanceEndpoints(string stateMachineName)
    {
        var behaviorClass = new StateMachineClass(stateMachineName);
        const string instance = "";

        var route = $"/stateMachines/{stateMachineName}/status";
        var method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<StateMachineInfoRequest>(behaviorClass, isDefaultInstance: true, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    IStateMachineLocator locator,
                    HttpContext httpContext,
                    [FromQuery] bool stream = false,
                    [FromQuery] bool dispatchOnly = false
                ) =>
                {
                    if (locator.TryLocateStateMachine(new StateMachineId(stateMachineName, instance), out var behavior))
                    {
                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new StateMachineInfoRequest(), httpContext, stream, implicitInitialization: false);
                        if (stream)
                        {
                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                [Event<StateMachineInfo>.Name],
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder)
                            );

                            while (!httpContext.RequestAborted.IsCancellationRequested)
                            {
                                await Task.Delay(1000);
                            }

                            return Results.Empty;
                        }
                        else
                        {
                            var result =
                                await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true));
                            // workaround for return code 200 regardless behavior actual status
                            if (result.Status != EventStatus.Rejected)
                                result.Status = EventStatus.Consumed;
                            return result.ToResult(method ?? "[no method]", route ?? "[no path]", [], result.Response, HateoasLinks);
                        }
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.StateMachine} {stateMachineName}");

            interceptor.AfterEventEndpointDefinition<StateMachineInfoRequest>(behaviorClass, isDefaultInstance: true, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "status",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = true
                },
                [BehaviorStatus.NotInitialized, BehaviorStatus.Initialized, BehaviorStatus.Finalized]
            );
        }

        route = $"/stateMachines/{stateMachineName}/notifications";
        method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: true, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    IStateMachineLocator locator,
                    HttpContext httpContext,
                    [FromQuery] string[] names,
                    [FromQuery] TimeSpan? period,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (locator.TryLocateStateMachine(new StateMachineId(stateMachineName, instance), out var behavior))
                    {
                        if (stream)
                        {
                            period ??= TimeSpan.FromSeconds(0);

                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                names,
                                async eventHolder => await httpContext.WriteEventAsync(eventHolder),
                                DateTime.Now - period.Value
                            );

                            while (!httpContext.RequestAborted.IsCancellationRequested)
                            {
                                await Task.Delay(1000);
                            }

                            return Results.Empty;
                        }
                        else
                        {
                            period ??= TimeSpan.FromSeconds(60);
                        
                            var notifications = (await behavior.GetNotificationsAsync(names, DateTime.Now - period.Value)).ToArray();
                            var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true))).Response;
                        
                            var sendResult = new SendResult(EventStatus.Consumed, new EventValidation(true));
                            return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", notifications, behaviorInfo, HateoasLinks);
                        }
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.StateMachine} {stateMachineName}");

            interceptor.AfterEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: true, method, route, routeHandlerBuilder);

            HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "notifications",
                    Href = route,
                    Method = method,
                    IsDefaultInstance = true
                },
                [BehaviorStatus.Initialized, BehaviorStatus.Finalized]
            );
        }
    }
    public override Task StateMachineTypeAddedAsync<TStateMachine>(string id, string stateMachineName, int stateMachineVersion)
    {
        var stateMachineType = typeof(TStateMachine);
        if (typeof(IStateMachineEndpoints).IsAssignableFrom(stateMachineType))
        {
            var behaviorClass = new StateMachineClass(stateMachineName).BehaviorClass;
            customEndpoints.Register((behaviorClass, null, stateMachineType), stateMachineVersion, routeBuilder, behaviorClass, HateoasLinks, group =>
            {
                var endpointsBuilder = new EndpointsBuilder(group, this, interceptor, behaviorClass, HasDefaultInstance);
                stateMachineType.CallStaticMethod(nameof(IStateMachineEndpoints.RegisterEndpoints), [typeof(IEndpointsBuilder)], [endpointsBuilder]);
            });
        }

        return Task.CompletedTask;
    }

    public override Task VertexAddedAsync(string id, string stateMachineName, int stateMachineVersion, string vertexName,
        VertexType vertexType, string? parentVertexId, string? regionId, int? regionIndex)
    {
        VertexNames[id] = vertexName;
        return Task.CompletedTask;
    }

    public override Task VertexTypeAddedAsync<TVertex>(string id, string stateMachineName, int stateMachineVersion)
    {
        var vertexName = VertexNames[id];
        var vertexType = typeof(TVertex);
        if (typeof(IStateEndpoints).IsAssignableFrom(vertexType))
        {
            var behaviorClass = new StateMachineClass(stateMachineName);

            customEndpoints.Register((behaviorClass, vertexName, vertexType), stateMachineVersion, routeBuilder, behaviorClass, HateoasLinks, group =>
            {
                var endpointsBuilder = new EndpointsBuilder(group, this, interceptor, behaviorClass, HasDefaultInstance, vertexName);
                vertexType.CallStaticMethod(nameof(IStateEndpoints.RegisterEndpoints), [typeof(IEndpointsBuilder)], [endpointsBuilder]);
            });
        }

        return Task.CompletedTask;
    }

    internal void RegisterCustomEndpoints(DependencyInjection.CustomEndpointRegistration registration)
    {
        if (!definitions.TryGetValue(registration.BehaviorClass, out var definition) ||
            !definition.Versions.Contains(registration.Version))
            return;

        customEndpoints.Register((registration.BehaviorClass, registration.Scope, registration.Configure),
            registration.Version, routeBuilder, registration.BehaviorClass, HateoasLinks, group =>
            registration.Configure(new EndpointsBuilder(group, this, interceptor, registration.BehaviorClass,
                definition.HasDefault, registration.Scope)));
    }
}