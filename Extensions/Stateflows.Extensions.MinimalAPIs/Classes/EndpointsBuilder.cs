using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Stateflows.Common;
using Stateflows.Extensions.MinimalAPIs.Interfaces;

namespace Stateflows.Extensions.MinimalAPIs;

internal class EndpointsBuilder(
    IEndpointRouteBuilder routeBuilder,
    IBehaviorClassVisitor visitor,
    Interceptor interceptor,
    BehaviorClass behaviorClass,
    bool hasDefaultInstance,
    string? scopeName = null
) : IEndpointsBuilder
{
    public List<HateoasLink> Links { get; set; } = [];

    private RouteGroupBuilder AddEndpoint(string pattern, string[] methods, Delegate handler)
    {
        var instanceHandler = handler;
        var route = $"/{behaviorClass.Type.ToResource()}/{behaviorClass.Name}/{{instance}}{pattern}";
        var endpointEnabled = interceptor.BeforeCustomEndpointDefinition(behaviorClass, isDefaultInstance: false, ref methods, ref route);
        interceptor.TrackCustomRoute(methods, route);
        EndpointRouteRegistry.EnsureCustomUnique(routeBuilder, methods, route);

        var requireContext = instanceHandler.Method.GetParameters().Any(parameter =>
            parameter.ParameterType == typeof(IBehaviorEndpointContext) ||
            parameter.ParameterType == typeof(IStateEndpointContext) ||
            parameter.ParameterType == typeof(IStateMachineEndpointContext) ||
            parameter.ParameterType == typeof(IActivityNodeEndpointContext) ||
            parameter.ParameterType == typeof(IActivityEndpointContext) ||
                parameter.ParameterType == typeof(IActionEndpointContext)
        );

        if (!endpointEnabled)
        {
            instanceHandler = () => Results.NotFound();
        }
        else
        {
            visitor.HateoasLinks.AddLink(
                behaviorClass.Name,
                new HateoasLink()
                {
                    Rel = "custom",
                    Href = route,
                    Method = string.Join(',', methods),
                    IsDefaultInstance = false
                },
                [BehaviorStatus.Initialized],
                scopeName ?? "",
                string.IsNullOrEmpty(scopeName) ? "standard" : "standard:node"
            );
        }
        var group = routeBuilder.MapGroup("");

        var endpoint = group
                .MapBehaviorMethods(
                    route,
                    methods,
                    instanceHandler,
                    customHandler: handler
                )
                .WithMetadata(new EndpointMetadata()
                {
                    BehaviorClass = behaviorClass,
                    Pattern = pattern,
                    RequireContext = requireContext,
                    ScopeName = scopeName,
                    ActivityNodeType = visitor is ActivityVisitor activityVisitor
                        ? (version, name) => activityVisitor.GetNodeType(behaviorClass.Name, version, name)
                        : null,
                    HateoasLinks = visitor.HateoasLinks
                })
                .WithTags($"{behaviorClass.Type} {behaviorClass.Name}")
            ;

        if (!endpointEnabled)
        {
            endpoint.ExcludeFromDescription();
        }
        else
        {
            endpoint = behaviorClass.Type switch
            {
                BehaviorType.Action => endpoint.AddEndpointFilter<ActionEndpointFilter>(),
                BehaviorType.Activity => endpoint.AddEndpointFilter<ActivityEndpointFilter>(),
                BehaviorType.StateMachine => endpoint.AddEndpointFilter<StateMachineEndpointFilter>(),
                _ => endpoint
            };

            interceptor.AfterCustomEndpointDefinition(behaviorClass, isDefaultInstance: false, methods, route, endpoint);
        }

        if (hasDefaultInstance)
        {
            var defaultHandler = handler;
            route = $"/{behaviorClass.Type.ToResource()}/{behaviorClass.Name}{pattern}";
            endpointEnabled = interceptor.BeforeCustomEndpointDefinition(behaviorClass, isDefaultInstance: true, ref methods, ref route);
            interceptor.TrackCustomRoute(methods, route);
            EndpointRouteRegistry.EnsureCustomUnique(routeBuilder, methods, route);

            requireContext = defaultHandler.Method.GetParameters().Any(parameter =>
                parameter.ParameterType == typeof(IBehaviorEndpointContext) ||
                parameter.ParameterType == typeof(IStateEndpointContext) ||
                parameter.ParameterType == typeof(IStateMachineEndpointContext) ||
                parameter.ParameterType == typeof(IActivityNodeEndpointContext) ||
                parameter.ParameterType == typeof(IActivityEndpointContext) ||
                parameter.ParameterType == typeof(IActionEndpointContext)
            );

            if (!endpointEnabled)
            {
                defaultHandler = () => Results.NotFound();
            }
            else
            {
                visitor.HateoasLinks.AddLink(
                    behaviorClass.Name,
                    new HateoasLink()
                    {
                        Rel = "custom",
                        Href = route,
                        Method = string.Join(',', methods),
                        IsDefaultInstance = true
                    },
                    [BehaviorStatus.Initialized],
                    scopeName ?? "",
                    string.IsNullOrEmpty(scopeName) ? "default" : "default:node"
                );
            }

            endpoint = group
                    .MapBehaviorMethods(
                        route,
                        methods,
                        defaultHandler,
                        customHandler: handler
                    )
                    .WithMetadata(new EndpointMetadata()
                    {
                        BehaviorClass = behaviorClass,
                        Pattern = pattern,
                        RequireContext = requireContext,
                        ScopeName = scopeName,
                        ActivityNodeType = visitor is ActivityVisitor defaultActivityVisitor
                            ? (version, name) => defaultActivityVisitor.GetNodeType(behaviorClass.Name, version, name)
                            : null,
                        HateoasLinks = visitor.HateoasLinks
                    })
                    .WithTags($"{behaviorClass.Type} {behaviorClass.Name}")
                ;

            if (!endpointEnabled)
            {
                endpoint.ExcludeFromDescription();
            }
            else
            {
                endpoint = behaviorClass.Type switch
                {
                    BehaviorType.Action => endpoint.AddEndpointFilter<ActionEndpointFilter>(),
                    BehaviorType.Activity => endpoint.AddEndpointFilter<ActivityEndpointFilter>(),
                    BehaviorType.StateMachine => endpoint.AddEndpointFilter<StateMachineEndpointFilter>(),
                    _ => endpoint
                };

                interceptor.AfterCustomEndpointDefinition(behaviorClass, isDefaultInstance: true, methods, route, endpoint);
            }
        }

        return group;
    }

    public RouteGroupBuilder AddGet(string pattern, Delegate handler)
        => AddEndpoint(pattern, [HttpMethod.Get.Method], handler);

    public RouteGroupBuilder AddPost(string pattern, Delegate handler)
        => AddEndpoint(pattern, [HttpMethod.Post.Method], handler);

    public RouteGroupBuilder AddPatch(string pattern, Delegate handler)
        => AddEndpoint(pattern, [HttpMethod.Patch.Method], handler);

    public RouteGroupBuilder AddPut(string pattern, Delegate handler)
        => AddEndpoint(pattern, [HttpMethod.Put.Method], handler);

    public RouteGroupBuilder AddDelete(string pattern, Delegate handler)
        => AddEndpoint(pattern, [HttpMethod.Delete.Method], handler);

    public RouteGroupBuilder AddMethods(string pattern, string[] methods, Delegate handler)
        => AddEndpoint(pattern, methods, handler);
}