using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Stateflows.Common;

namespace Stateflows.Extensions.MinimalAPIs;

internal class Interceptor(IEnumerable<IEndpointDefinitionInterceptor> interceptors) : EndpointDefinitionInterceptor
{
    private readonly Dictionary<string, bool> customRouteConflicts = new(StringComparer.OrdinalIgnoreCase);

    internal void TrackCustomRoute(IEnumerable<string> methods, string route)
    {
        foreach (var method in methods)
            TrackRoute(method, route, isCustom: true);
    }

    private void TrackRoute(string method, string route, bool isCustom)
    {
        if (EndpointMappingScope.Current != null)
            return;
        var key = $"{method} {route}";
        if (customRouteConflicts.TryGetValue(key, out var existing))
        {
            if (existing || isCustom)
                throw new InvalidOperationException($"Custom endpoint '{key}' conflicts with another endpoint.");
        }
        else
            customRouteConflicts.Add(key, isCustom);
    }

    internal IReadOnlyDictionary<Type, Action<System.ComponentModel.DataAnnotations.ValidationAttribute, Microsoft.OpenApi.OpenApiSchema>> ValidationSchemaMappers { get; init; }
        = new Dictionary<Type, Action<System.ComponentModel.DataAnnotations.ValidationAttribute, Microsoft.OpenApi.OpenApiSchema>>();

    public override IEnumerable<BehaviorClass> FilterBehaviorClasses(IEnumerable<BehaviorClass> behaviorClasses)
        => interceptors.Aggregate(behaviorClasses, (current, interceptor) => interceptor.FilterBehaviorClasses(current));

    public override bool BeforeEventEndpointDefinition<TEvent>(BehaviorClass behaviorClass, bool isDefaultInstance, ref string method, ref string route)
    {
        if (!interceptors.OfType<Interceptor>().Any())
        {
            EndpointMappingScope.Current?.BeginEndpoint();
            if (EndpointMappingScope.Current is { } scope)
                scope.Description = Event<TEvent>.Name;
        }
        foreach (var interceptor in interceptors)
        {
            if (!interceptor.BeforeEventEndpointDefinition<TEvent>(behaviorClass, isDefaultInstance, ref method, ref route))
            {
                return false;
            }
        }

        TrackRoute(method, route, isCustom: false);
        return true;
    }

    public override void AfterEventEndpointDefinition<TEvent>(BehaviorClass behaviorClass, bool isDefaultInstance, string method, string route, IEndpointConventionBuilder routeHandlerBuilder)
    {
        AddVersionHeaderFilter(routeHandlerBuilder, behaviorClass, isDefaultInstance);
        foreach (var interceptor in interceptors.Reverse())
        {
            interceptor.AfterEventEndpointDefinition<TEvent>(behaviorClass, isDefaultInstance, method, route, routeHandlerBuilder);
        }
    }

    public override bool BeforePayloadEndpointDefinition(BehaviorClass behaviorClass, PayloadDefinition eventDefinition, bool isDefaultInstance, ref string method, ref string route)
    {
        if (!interceptors.OfType<Interceptor>().Any())
        {
            EndpointMappingScope.Current?.BeginEndpoint();
            if (EndpointMappingScope.Current is { } scope)
                scope.Description = eventDefinition.Name;
        }
        foreach (var interceptor in interceptors)
        {
            if (!interceptor.BeforePayloadEndpointDefinition(behaviorClass, eventDefinition, isDefaultInstance, ref method, ref route))
            {
                return false;
            }
        }

        TrackRoute(method, route, isCustom: false);
        return true;
    }

    public override void AfterPayloadEndpointDefinition(BehaviorClass behaviorClass, PayloadDefinition eventDefinition, bool isDefaultInstance, string method, string route, IEndpointConventionBuilder routeHandlerBuilder)
    {
        AddVersionHeaderFilter(routeHandlerBuilder, behaviorClass, isDefaultInstance);
        foreach (var interceptor in interceptors.Reverse())
        {
            interceptor.AfterPayloadEndpointDefinition(behaviorClass, eventDefinition, isDefaultInstance, method, route, routeHandlerBuilder);
        }
    }

    public override bool BeforeGetClassesEndpointDefinition(string behaviorType, ref string method, ref string route)
    {
        foreach (var interceptor in interceptors)
        {
            if (!interceptor.BeforeGetClassesEndpointDefinition(behaviorType, ref method, ref route))
            {
                return false;
            }
        }

        return true;
    }

    public override void AfterGetClassesEndpointDefinition(string behaviorType, string method, string route, IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var interceptor in interceptors.Reverse())
        {
            interceptor.AfterGetClassesEndpointDefinition(behaviorType, method, route, routeHandlerBuilder);
        }
    }

    public override bool BeforeGetAllClassesEndpointDefinition(ref string method, ref string route)
    {
        foreach (var interceptor in interceptors)
        {
            if (!interceptor.BeforeGetAllClassesEndpointDefinition(ref method, ref route))
            {
                return false;
            }
        }

        return true;
    }

    public override void AfterGetAllClassesEndpointDefinition(string method, string route, IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var interceptor in interceptors.Reverse())
        {
            interceptor.AfterGetAllClassesEndpointDefinition(method, route, routeHandlerBuilder);
        }
    }

    public override bool BeforeGetInstancesEndpointDefinition(BehaviorClass behaviorClass, ref string method, ref string route)
    {
        if (!interceptors.OfType<Interceptor>().Any())
            EndpointMappingScope.Current?.BeginEndpoint(isInstanceList: true);
        foreach (var interceptor in interceptors)
        {
            if (!interceptor.BeforeGetInstancesEndpointDefinition(behaviorClass, ref method, ref route))
            {
                return false;
            }
        }

        TrackRoute(method, route, isCustom: false);
        return true;
    }

    public override void AfterGetInstancesEndpointDefinition(BehaviorClass behaviorClass, string method, string route,
        IEndpointConventionBuilder routeHandlerBuilder)
    {
        if (!interceptors.OfType<Interceptor>().Any())
            BehaviorVersionOpenApi.Configure(routeHandlerBuilder, behaviorClass, includeHeader: false);
        foreach (var interceptor in interceptors.Reverse())
        {
            interceptor.AfterGetInstancesEndpointDefinition(behaviorClass, method, route, routeHandlerBuilder);
        }
    }

    public override bool BeforeGetAllInstancesEndpointDefinition(ref string method, ref string route)
    {
        foreach (var interceptor in interceptors)
        {
            if (!interceptor.BeforeGetAllInstancesEndpointDefinition(ref method, ref route))
            {
                return false;
            }
        }

        return true;
    }

    public override void AfterGetAllInstancesEndpointDefinition(string method, string route,
        IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var interceptor in interceptors.Reverse())
        {
            interceptor.AfterGetAllInstancesEndpointDefinition(method, route, routeHandlerBuilder);
        }
    }

    public override bool BeforeGetInstancesEndpointDefinition(string behaviorType, ref string method, ref string route)
    {
        foreach (var interceptor in interceptors)
        {
            if (!interceptor.BeforeGetInstancesEndpointDefinition(behaviorType, ref method, ref route))
            {
                return false;
            }
        }

        return true;
    }

    public override void AfterGetInstancesEndpointDefinition(string behaviorType, string method, string route,
        IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var interceptor in interceptors.Reverse())
        {
            interceptor.AfterGetInstancesEndpointDefinition(behaviorType, method, route, routeHandlerBuilder);
        }
    }

    public override bool BeforeCustomEndpointDefinition(BehaviorClass behaviorClass, bool isDefaultInstance, ref string[] methods, ref string route)
    {
        if (!interceptors.OfType<Interceptor>().Any())
            EndpointMappingScope.Current?.BeginEndpoint();
        foreach (var interceptor in interceptors)
        {
            if (!interceptor.BeforeCustomEndpointDefinition(behaviorClass, isDefaultInstance, ref methods, ref route))
            {
                if (EndpointMappingScope.Current is { } scope)
                    scope.Disabled = true;
                return false;
            }
        }

        return true;
    }

    public override void AfterCustomEndpointDefinition(BehaviorClass behaviorClass, bool isDefaultInstance, string[] methods, string route,
        IEndpointConventionBuilder routeHandlerBuilder)
    {
        AddVersionHeaderFilter(routeHandlerBuilder, behaviorClass, isDefaultInstance);
        foreach (var interceptor in interceptors.Reverse())
        {
            interceptor.AfterCustomEndpointDefinition(behaviorClass, isDefaultInstance, methods, route, routeHandlerBuilder);
        }
    }

    private void AddVersionHeaderFilter(IEndpointConventionBuilder builder, BehaviorClass behaviorClass, bool isDefaultInstance)
    {
        if (!interceptors.OfType<Interceptor>().Any() && builder is RouteHandlerBuilder route)
        {
            BehaviorVersionOpenApi.Configure(route, behaviorClass, includeHeader: true);
            route.AddEndpointFilter((context, next) => HttpBehaviorVersion.CheckAsync(context, next, behaviorClass, isDefaultInstance));
        }
    }

    internal IEnumerable<int> FilterBehaviorVersions(BehaviorClass behaviorClass, IEnumerable<int> versions)
        => interceptors.Aggregate(versions, (current, interceptor) => interceptor switch
        {
            ConfigurationInterceptor configuration => configuration.FilterBehaviorVersions(behaviorClass, current),
            Interceptor composite => composite.FilterBehaviorVersions(behaviorClass, current),
            _ => current
        });
}