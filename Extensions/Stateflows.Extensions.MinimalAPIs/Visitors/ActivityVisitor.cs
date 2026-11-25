using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;
using Stateflows.Activities;
using Stateflows.Common;
using Stateflows.Common.Extensions;
using Stateflows.Common.Interfaces;

namespace Stateflows.Extensions.MinimalAPIs;

internal class ActivityVisitor(
    IEndpointRouteBuilder routeBuilder,
    Interceptor interceptor,
    ITypeMapper typeMapper,
    IPayloadsRegister eventsRegister
) : BehaviorVisitor(routeBuilder, typeMapper), IActivityVisitor, IBehaviorClassVisitor, ITypeVisitor
{
    public IEndpointRouteBuilder RouteBuilder => routeBuilder;
    public Interceptor Interceptor => interceptor;
    private bool hasInitializers;
    protected override string CurrentBehaviorType => BehaviorType.Activity;
    private readonly VersionedEndpointGroups<string> standardEndpoints = new();
    private readonly Dictionary<BehaviorClass, (HashSet<int> Versions, bool HasDefault)> definitions = new();
    private readonly VersionedEndpointGroups<(BehaviorClass Class, string? Scope, object Definition)> customEndpoints = new();

    private string CurrentActivityName = string.Empty;
    private BehaviorStatus[] CurrentSupportedStatuses = [BehaviorStatus.Initialized];
    private BehaviorClass? OwnerClass = null;

    private readonly Dictionary<(string Name, int Version), Dictionary<(bool Input, Type Type, string? PayloadName), System.Action<IEndpointRouteBuilder>>> pinEndpoints = new();
    private readonly HashSet<(string Name, int Version, string ElementId, TokenNamesDeclarationKind Kind)> rootPayloadPins = [];

    public Task InputPinAddedAsync<TToken>(string pinId, string activityName, int activityVersion, string? parentNodeId)
    {
        if (OwnerClass == null && parentNodeId == null && typeof(TToken) == typeof(Payload))
        {
            rootPayloadPins.Add((activityName, activityVersion, pinId, TokenNamesDeclarationKind.InputPin));
        }
        else if (OwnerClass == null && parentNodeId == null && ActivityPinEndpoints.IsMappable<TToken>())
        {
            var hasDefaultInstance = HasDefaultInstance;
            pinEndpoints[(activityName, activityVersion)][(true, typeof(TToken), null)] = routes =>
                routes.RegisterInputPinEndpoint<TToken>(interceptor, activityName, hasDefaultInstance, HateoasLinks);
        }
        return Task.CompletedTask;
    }

    public Task OutputPinAddedAsync<TToken>(string pinId, string activityName, int activityVersion, string? parentNodeId)
    {
        if (OwnerClass == null && parentNodeId == null && typeof(TToken) == typeof(Payload))
        {
            rootPayloadPins.Add((activityName, activityVersion, pinId, TokenNamesDeclarationKind.OutputPin));
        }
        else if (OwnerClass == null && parentNodeId == null && ActivityPinEndpoints.IsMappable<TToken>())
        {
            var hasDefaultInstance = HasDefaultInstance;
            pinEndpoints[(activityName, activityVersion)][(false, typeof(TToken), null)] = routes =>
                routes.RegisterOutputPinEndpoint<TToken>(interceptor, activityName, hasDefaultInstance, HateoasLinks);
        }
        return Task.CompletedTask;
    }

    public Task TokenNamesDeclaredAsync(string elementId, string activityName, int activityVersion,
        TokenNamesDeclarationKind kind, IReadOnlyList<string> tokenNames)
    {
        if (!rootPayloadPins.Contains((activityName, activityVersion, elementId, kind)))
            return Task.CompletedTask;

        foreach (var tokenName in tokenNames)
        {
            var definition = eventsRegister.GetPayload(tokenName);
            if (definition.IsRequest)
                continue;

            var hasDefaultInstance = HasDefaultInstance;
            var isInput = kind == TokenNamesDeclarationKind.InputPin;
            pinEndpoints[(activityName, activityVersion)][(isInput, typeof(Payload), tokenName)] = routes =>
                routes.RegisterPayloadPinEndpoint(interceptor, definition, activityName, isInput, hasDefaultInstance, HateoasLinks);
        }

        return Task.CompletedTask;
    }

    internal void RegisterPinEndpoints()
    {
        var groups = new VersionedEndpointGroups<(string Name, bool Input, Type Type, string? PayloadName)>();
        foreach (var ((name, version), endpoints) in pinEndpoints)
        {
            foreach (var ((input, type, payloadName), register) in endpoints)
            {
                groups.Register((name, input, type, payloadName), version, routeBuilder,
                    new ActivityClass(name), HateoasLinks, register, streamInput: input);
            }
        }
    }

    public bool HasDefaultInstance { get; private set; } = false;

    public void Visit<T>()
    {
        RegisterEventEndpoint<T>(CurrentActivityName, CurrentSupportedStatuses);
    }

    public Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> HateoasLinks { get; } = new();

    Dictionary<string, List<(HateoasLink, BehaviorStatus[])>> IBehaviorClassVisitor.HateoasLinks => HateoasLinks;

    Task IActivityVisitor.ActivityTypeAddedAsync<TActivity>(string activityId, string activityName, int activityVersion)
    {
        return ActivityTypeAddedAsync<TActivity>(activityId, activityName, activityVersion);
    }

    public Task InitializerAddedAsync<TInitializationEvent>(string initializerId, string activityName, int activityVersion, IReadOnlyList<string> eventNames, int order)
    {
        if (OwnerClass != null)
        {
            return Task.CompletedTask;
        }

        hasInitializers = true;

        if (typeof(TInitializationEvent) == typeof(Payload))
        {
            foreach (var eventName in eventNames)
            {
                PayloadTriggers.Register((BehaviorType.Activity, activityName, eventName), activityVersion,
                    RouteBuilder, new ActivityClass(activityName), HateoasLinks, group =>
                        group.RegisterPayloadEndpoint(Interceptor, BehaviorType.Activity, activityName, eventsRegister.GetPayload(eventName), HateoasLinks, HasDefaultInstance, [BehaviorStatus.NotInitialized]),
                    [BehaviorStatus.NotInitialized]);
            }
            return Task.CompletedTask;
        }

        CurrentActivityName = activityName;
        CurrentSupportedStatuses = [BehaviorStatus.NotInitialized];
        typeMapper.VisitMappedTypes<TInitializationEvent>(this);
        CurrentActivityName = string.Empty;
        CurrentSupportedStatuses = [BehaviorStatus.Initialized];

        return Task.CompletedTask;
    }



    Task IActivityVisitor.NodeAddedAsync(string nodeId, string activityName, int activityVersion, string nodeName, NodeType nodeType,
        string? parentNodeId)
    {
        nodeNames[(activityName, activityVersion, nodeId)] = nodeName;
        NodeTypes[(activityName, activityVersion, nodeName)] = nodeType;
        return Task.CompletedTask;
    }

    private readonly Dictionary<(string Name, int Version, string Id), string> nodeNames = new();

    // Node types are taken from the model, so endpoint contexts don't need to hydrate behavior state.
    private readonly Dictionary<(string ActivityName, int Version, string NodeName), NodeType> NodeTypes = new();

    internal NodeType GetNodeType(string activityName, int version, string nodeName)
        => NodeTypes.TryGetValue((activityName, version, nodeName), out var nodeType) ? nodeType : default;

    Task IActivityVisitor.NodeTypeAddedAsync<TNode>(string nodeId, string activityName, int activityVersion)
    {
        return RegisterNodeEndpoints<TNode>(activityName, activityVersion, nodeNames[(activityName, activityVersion, nodeId)]);
    }

    public Task AcceptEventNodeAddedAsync<TEvent>(string nodeId, string activityName, int activityVersion, IReadOnlyList<string> eventNames)
    {
        if (OwnerClass != null)
        {
            return Task.CompletedTask;
        }

        if (typeof(TEvent) == typeof(Payload))
        {
            foreach (var eventName in eventNames)
            {
                PayloadTriggers.Register((BehaviorType.Activity, activityName, eventName), activityVersion,
                    RouteBuilder, new ActivityClass(activityName), HateoasLinks, group =>
                        group.RegisterPayloadEndpoint(Interceptor, BehaviorType.Activity, activityName, eventsRegister.GetPayload(eventName), HateoasLinks, HasDefaultInstance),
                    [BehaviorStatus.Initialized]);
            }
            return Task.CompletedTask;
        }

        CurrentActivityName = activityName;
        typeMapper.VisitMappedTypes<TEvent>(this);
        CurrentActivityName = string.Empty;

        return Task.CompletedTask;
    }

    public Task ActivityAddingAsync(string activityId, string activityName, int activityVersion, BehaviorClass? ownerClass = null, BehaviorClass? parentClass = null, bool hasDefaultInstance = false)
    {
        HasDefaultInstance = hasDefaultInstance;
        CurrentVersion = activityVersion;
        hasInitializers = false;
        OwnerClass = ownerClass;
        if (ownerClass == null)
        {
            pinEndpoints[(activityName, activityVersion)] = new();
            var behaviorClass = new ActivityClass(activityName).BehaviorClass;
            if (!definitions.TryGetValue(behaviorClass, out var definition))
                definitions.Add(behaviorClass, definition = (new HashSet<int>(), hasDefaultInstance));
            definition.Versions.Add(activityVersion);
        }

        return Task.CompletedTask;
    }

    public Task ActivityAddedAsync(string activityId, string activityName, int activityVersion)
    {
        if (OwnerClass != null)
        {
            return Task.CompletedTask;
        }

        standardEndpoints.Register(activityName, activityVersion, routeBuilder,
            new ActivityClass(activityName), HateoasLinks, group =>
        {
            var previous = routeBuilder;
            routeBuilder = group;
            try
            {
                RegisterStandardEndpoints(activityName);
                if (HasDefaultInstance)
                    RegisterDefaultInstanceEndpoints(activityName);
            }
            finally
            {
                routeBuilder = previous;
            }
        }, standardEndpoints: true);
        RegisterRemainingEndpoints(activityName);

        return Task.CompletedTask;
    }

    public Task ActivityTypeAddedAsync<TActivity>(string activityId, string activityName, int activityVersion)
        where TActivity : class, IActivity
    {
        if (OwnerClass != null)
        {
            return Task.CompletedTask;
        }

        var activityType = typeof(TActivity);
        if (typeof(IActivityEndpoints).IsAssignableFrom(activityType))
        {
            var behaviorClass = new ActivityClass(activityName).BehaviorClass;
            customEndpoints.Register((behaviorClass, null, activityType), activityVersion, routeBuilder, behaviorClass, HateoasLinks, group =>
            {
                var endpointsBuilder = new EndpointsBuilder(group, this, interceptor, behaviorClass, HasDefaultInstance);
                activityType.CallStaticMethod(nameof(IActivityEndpoints.RegisterEndpoints), [typeof(IEndpointsBuilder)], [endpointsBuilder]);
            });

            // RegisterEndpoints<TActivity>(endpointsBuilder);

            // var activity = (IActivityEndpoints)StateflowsActivator.CreateUninitializedInstance<TActivity>();
            // activity.RegisterEndpoints(endpointsBuilder);
        }

        return Task.CompletedTask;
    }

    protected override void RegisterEventEndpoint<TEvent>(string activityName, IEndpointRouteBuilder activity, BehaviorStatus[]? supportedStatuses = null)
        => activity.RegisterEventEndpoint<TEvent>(interceptor, BehaviorType.Activity, activityName, HateoasLinks, HasDefaultInstance, supportedStatuses);

    protected override void RegisterRequestEndpoint<TRequest, TResponse>(string activityName, IEndpointRouteBuilder activity, BehaviorStatus[]? supportedStatuses = null)
        => activity.RegisterRequestEndpoint<TRequest, TResponse>(interceptor, BehaviorType.Activity, activityName, HateoasLinks, HasDefaultInstance, supportedStatuses);

    private void RegisterRemainingEndpoints(string activityName)
    {
        if (hasInitializers)
        {
            return;
        }

        RegisterEventEndpoint<Initialize>(activityName, [BehaviorStatus.NotInitialized]);
    }

    private static string GetEventName<TEvent>()
        => JsonNamingPolicy.CamelCase.ConvertName(Event<TEvent>.Name.ToShortName());

    private void RegisterStandardEndpoints(string activityName)
    {
        var behaviorClass = new ActivityClass(activityName);

        var method = HttpMethods.Get;
        var route = $"/activities/{activityName}";
        if (interceptor.BeforeGetInstancesEndpointDefinition(behaviorClass, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(route, [method], async (IStateflowsStorage storage, ITenantAccessor tenantAccessor) =>
            {
                BehaviorClass[] actionClasses = [behaviorClass];
                tenantAccessor.CurrentTenantId ??= "host";
                var contextIds = await storage.GetAllContextIdsAsync(actionClasses);
                return Results.Ok(contextIds.Select(id => new { Id = id }));
            })
            .WithTags($"{BehaviorType.Activity} {activityName}");

            interceptor.AfterGetInstancesEndpointDefinition(behaviorClass, method, route, routeHandlerBuilder);
        }

        route = $"/activities/{activityName}/{{instance}}/status";
        method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<ActivityInfoRequest>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    string instance,
                    IActivityLocator locator,
                    HttpContext httpContext,
                    [FromQuery] bool implicitInitialization = false,
                    [FromQuery] bool stream = false,
                    [FromQuery] bool dispatchOnly = false
                ) =>
                {
                    if (locator.TryLocateActivity(new ActivityId(activityName, instance), out var behavior))
                    {
                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new ActivityInfoRequest(), httpContext, stream, implicitInitialization);
                        if (stream)
                        {
                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                [Event<ActivityInfo>.Name],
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
                            var requestResult =
                                await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: !implicitInitialization));
                            // workaround for return code 200 regardless behavior actual status
                            if (requestResult.Status != EventStatus.Rejected)
                                requestResult.Status = EventStatus.Consumed;
                            return requestResult.ToResult(method ?? "[no method]", route ?? "[no path]", [], requestResult.Response, HateoasLinks);
                        }
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.Activity} {activityName}");

            interceptor.AfterEventEndpointDefinition<ActivityInfoRequest>(behaviorClass, isDefaultInstance: false, method, route, routeHandlerBuilder);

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

        route = $"/activities/{activityName}/{{instance}}/notifications";
        method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    string instance,
                    IActivityLocator locator,
                    HttpContext httpContext,
                    [FromQuery] string[] names,
                    [FromQuery] TimeSpan? period,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (locator.TryLocateActivity(new ActivityId(activityName, instance), out var behavior))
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
                            var notifications = (await behavior.GetNotificationsAsync(names, DateTime.Now - period))
                                .ToArray();
                            var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true)))
                                .Response;
                            var sendResult = new SendResult(EventStatus.Consumed, new EventValidation(true));
                            return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", notifications, behaviorInfo, HateoasLinks);
                        }
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.Activity} {activityName}");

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

        route = $"/activities/{activityName}/{{instance}}/finalize";
        method = HttpMethods.Post;
        if (interceptor.BeforeEventEndpointDefinition<Finalize>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    string instance,
                    IActivityLocator locator,
                    HttpContext httpContext,
                    [FromQuery] bool dispatchOnly = false,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (locator.TryLocateActivity(new ActivityId(activityName, instance), out var behavior))
                    {
                        // var compoundResult = await behavior.SendCompoundAsync(b => b
                        //     .Add(new Finalize())
                        //     .Add(new ActivityInfoRequest(), new Dictionary<string, object>() { { EventHeaderNames.NoImplicitInitialization, true } })
                        // );
                        //
                        // var result = compoundResult.Response.Results.First();
                        // var behaviorInfo = ((EventHolder<ActivityInfo>)compoundResult.Response.Results.Last().Response).Payload;
                        //
                        // return result.ToResult(method ?? "[no method]", route ?? "[no path]", [], behaviorInfo, HateoasLinks);

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new Finalize(), httpContext, stream);
                        var sendResult = await behavior.FinalizeAsync(headers: HttpBehaviorVersion.Headers(httpContext));
                        var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true))).Response;
                        return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", [], behaviorInfo, HateoasLinks);
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.Activity} {activityName}");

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

        route = $"/activities/{activityName}/{{instance}}";
        method = HttpMethods.Delete;
        if (interceptor.BeforeEventEndpointDefinition<Reset>(behaviorClass, isDefaultInstance: false, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (string instance, IActivityLocator locator, HttpContext httpContext,
                    [FromQuery] bool dispatchOnly = false, [FromQuery] bool stream = false) =>
                {
                    if (locator.TryLocateActivity(new ActivityId(activityName, instance), out var behavior))
                    {
                        // var compoundResult = await behavior.SendCompoundAsync(b => b
                        //     .Add(new Reset())
                        //     .Add(new BehaviorInfoRequest(), new Dictionary<string, object>() { { EventHeaderNames.NoImplicitInitialization, true } })
                        // );
                        //
                        // var result = compoundResult.Response.Results.First();
                        // var behaviorInfo = ((EventHolder<BehaviorInfo>)compoundResult.Response.Results.Last().Response).Payload;
                        //
                        // return result.ToResult(method ?? "[no method]", route ?? "[no path]", [], behaviorInfo, HateoasLinks);

                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new Reset(), httpContext, stream);
                        var sendResult = await behavior.ResetAsync(headers: HttpBehaviorVersion.Headers(httpContext));
                        var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true))).Response;
                        return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", [], behaviorInfo, HateoasLinks);
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.Activity} {activityName}");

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

    private void RegisterDefaultInstanceEndpoints(string activityName)
    {
        var behaviorClass = new ActivityClass(activityName);
        const string instance = "";

        var method = HttpMethods.Get;
        var route = $"/activities/{activityName}";
        if (interceptor.BeforeGetInstancesEndpointDefinition(behaviorClass, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(route, [method], async (IStateflowsStorage storage) =>
            {
                BehaviorClass[] actionClasses = [behaviorClass];
                var contextIds = await storage.GetAllContextIdsAsync(actionClasses);
                return Results.Ok(contextIds.Select(id => new { Id = id }));
            })
            .WithTags($"{BehaviorType.Activity} {activityName}");

            interceptor.AfterGetInstancesEndpointDefinition(behaviorClass, method, route, routeHandlerBuilder);
        }

        route = $"/activities/{activityName}/status";
        method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<ActivityInfoRequest>(behaviorClass, isDefaultInstance: true, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    IActivityLocator locator,
                    HttpContext httpContext,
                    [FromQuery] bool implicitInitialization = false,
                    [FromQuery] bool stream = false,
                    [FromQuery] bool dispatchOnly = false
                ) =>
                {
                    if (locator.TryLocateActivity(new ActivityId(activityName, instance), out var behavior))
                    {
                        if (dispatchOnly)
                            return await behavior.DispatchEndpointAsync(new ActivityInfoRequest(), httpContext, stream, implicitInitialization);
                        if (stream)
                        {
                            httpContext.Response.Headers.Append(HeaderNames.ContentType, "text/event-stream");

                            await using var watcher = await behavior.WatchAsync(
                                [Event<ActivityInfo>.Name],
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
                            var requestResult =
                                await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: !implicitInitialization));
                            // workaround for return code 200 regardless behavior actual status
                            if (requestResult.Status != EventStatus.Rejected)
                                requestResult.Status = EventStatus.Consumed;
                            return requestResult.ToResult(method ?? "[no method]", route ?? "[no path]", [], requestResult.Response, HateoasLinks);
                        }
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.Activity} {activityName}");

            interceptor.AfterEventEndpointDefinition<ActivityInfoRequest>(behaviorClass, isDefaultInstance: true, method, route, routeHandlerBuilder);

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

        route = $"/activities/{activityName}/notifications";
        method = HttpMethods.Get;
        if (interceptor.BeforeEventEndpointDefinition<NotificationsRequest>(behaviorClass, isDefaultInstance: true, ref method, ref route))
        {
            var routeHandlerBuilder = routeBuilder.MapBehaviorMethods(
                route,
                [method],
                async (
                    IActivityLocator locator,
                    HttpContext httpContext,
                    [FromQuery] string[] names,
                    [FromQuery] TimeSpan? period,
                    [FromQuery] bool stream = false
                ) =>
                {
                    if (locator.TryLocateActivity(new ActivityId(activityName, instance), out var behavior))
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
                            var notifications = (await behavior.GetNotificationsAsync(names, DateTime.Now - period))
                                .ToArray();
                            var behaviorInfo = (await behavior.GetStatusAsync(HttpBehaviorVersion.Headers(httpContext, noImplicitInitialization: true)))
                                .Response;
                            var sendResult = new SendResult(EventStatus.Consumed, new EventValidation(true));
                            return sendResult.ToResult(method ?? "[no method]", route ?? "[no path]", notifications, behaviorInfo, HateoasLinks);
                        }
                    }

                    return Results.NotFound();
                }
            )
            .WithTags($"{BehaviorType.Activity} {activityName}");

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

    private Task RegisterNodeEndpoints<TNode>(string activityName, int activityVersion, string nodeName)
        where TNode : class, IActivityNode
    {
        if (OwnerClass != null)
        {
            return Task.CompletedTask;
        }

        var nodeType = typeof(TNode);
        if (typeof(IStructuredActivityNodeEndpoints).IsAssignableFrom(nodeType))
        {
            var behaviorClass = new ActivityClass(activityName);

            customEndpoints.Register((behaviorClass, nodeName, nodeType), activityVersion, routeBuilder, behaviorClass, HateoasLinks, group =>
            {
                var endpointsBuilder = new EndpointsBuilder(group, this, interceptor, behaviorClass, HasDefaultInstance, nodeName);
                nodeType.CallStaticMethod(nameof(IStructuredActivityNodeEndpoints.RegisterEndpoints), [typeof(IEndpointsBuilder)], [endpointsBuilder]);
                // RegisterEndpoints<TNode>(endpointsBuilder);

                // var node = (IStructuredActivityNodeEndpoints)StateflowsActivator.CreateUninitializedInstance<TNode>();
                // node.RegisterEndpoints(endpointsBuilder);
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