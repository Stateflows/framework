using Microsoft.AspNetCore.Builder;
using Stateflows.Common;

namespace Stateflows.Extensions.MinimalAPIs;

internal enum EndpointKind
{
    Event,
    GetAllBehaviorClasses,
    GetBehaviorClasses,
    GetAllInstances,
    GetInstances,
    Custom,
    All
}

internal class EndpointConfigurationRule
{
    public EndpointKind Kind { get; init; }
    public string? BehaviorType { get; init; }
    public BehaviorClass? BehaviorClass { get; init; }
    public Type? Event { get; init; }
    public string? EventName { get; init; }
    public int[]? Versions { get; init; }
    public bool? IsDefaultInstance { get; init; } = null;

    public bool Disable { get; init; } = false;
    public Func<string, string>? RouteUpdater { get; init; }
    public Action<IEndpointConventionBuilder>? EndpointConfigurator { get; init; }
}

internal class ConfigurationInterceptor : EndpointDefinitionInterceptor
{
    public readonly List<EndpointConfigurationRule> Rules = [];
    private IEnumerable<EndpointConfigurationRule> VersionRules => Rules.Where(rule =>
        rule.Versions == null ||
        EndpointMappingScope.Current is { } scope && rule.Versions.Contains(scope.Version));

    private static void RecordConfigurator(EndpointConfigurationRule rule)
    {
        if (rule.EndpointConfigurator != null && EndpointMappingScope.Current is { } scope)
            scope.Configurators.Add(rule.EndpointConfigurator);
    }

    public override bool BeforeEventEndpointDefinition<TEvent>(BehaviorClass behaviorClass, bool isDefaultInstance, ref string method, ref string route)
    {
        foreach (var rule in VersionRules.Where(rule => rule.Kind is EndpointKind.Event or EndpointKind.All))
        {
            if (rule.BehaviorType == null || rule.BehaviorType == behaviorClass.Type)
            {
                if (rule.BehaviorClass == null || rule.BehaviorClass == behaviorClass)
                {
                    if (rule.IsDefaultInstance == null || rule.IsDefaultInstance == isDefaultInstance)
                    {
                        if (MatchesEvent(rule, typeof(TEvent), Event<TEvent>.Name))
                        {
                            if (rule.Disable)
                            {
                                return false;
                            }

                            route = rule.RouteUpdater?.Invoke(route) ?? route;
                            RecordConfigurator(rule);
                        }
                    }
                }
            }
        }

        return true;
    }

    public override void AfterEventEndpointDefinition<TEvent>(BehaviorClass behaviorClass, bool isDefaultInstance, string method, string route,
        IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var rule in VersionRules.Where(rule => rule.Kind is EndpointKind.Event or EndpointKind.All))
        {
            if (rule.BehaviorType == null || rule.BehaviorType == behaviorClass.Type)
            {
                if (rule.BehaviorClass == null || rule.BehaviorClass == behaviorClass)
                {
                    if (rule.IsDefaultInstance == null || rule.IsDefaultInstance == isDefaultInstance)
                    {
                        if (MatchesEvent(rule, typeof(TEvent), Event<TEvent>.Name))
                        {
                            rule.EndpointConfigurator?.Invoke(routeHandlerBuilder);
                        }
                    }
                }
            }
        }
    }

    private static bool MatchesEvent(EndpointConfigurationRule rule, Type? eventType, string eventName)
        => (rule.Event == null || rule.Event == eventType) &&
           (rule.EventName == null || rule.EventName == eventName);

    private IEnumerable<EndpointConfigurationRule> GetPayloadRules(BehaviorClass behaviorClass, PayloadDefinition eventDefinition, bool isDefaultInstance)
        => VersionRules.Where(rule =>
            rule.Kind is EndpointKind.Event or EndpointKind.All &&
            (rule.BehaviorType == null || rule.BehaviorType == behaviorClass.Type) &&
            (rule.BehaviorClass == null || rule.BehaviorClass == behaviorClass) &&
            (rule.IsDefaultInstance == null || rule.IsDefaultInstance == isDefaultInstance) &&
            rule.Event == null &&
            MatchesEvent(rule, null, eventDefinition.Name)
        );

    public override bool BeforePayloadEndpointDefinition(BehaviorClass behaviorClass, PayloadDefinition eventDefinition, bool isDefaultInstance, ref string method, ref string route)
    {
        foreach (var rule in GetPayloadRules(behaviorClass, eventDefinition, isDefaultInstance))
        {
            if (rule.Disable)
            {
                return false;
            }

            route = rule.RouteUpdater?.Invoke(route) ?? route;
            RecordConfigurator(rule);
        }

        return true;
    }

    public override void AfterPayloadEndpointDefinition(BehaviorClass behaviorClass, PayloadDefinition eventDefinition, bool isDefaultInstance, string method, string route,
        IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var rule in GetPayloadRules(behaviorClass, eventDefinition, isDefaultInstance))
        {
            rule.EndpointConfigurator?.Invoke(routeHandlerBuilder);
        }
    }

    public override bool BeforeGetClassesEndpointDefinition(string behaviorType, ref string method, ref string route)
    {
        foreach (var rule in VersionRules.Where(rule =>
                rule.Kind is EndpointKind.GetBehaviorClasses or EndpointKind.All &&
                (
                    rule.BehaviorType == behaviorType ||
                    (rule.BehaviorType == null && rule.BehaviorClass == null)
                )
            )
        )
        {
            if (rule.Disable)
            {
                return false;
            }

            route = rule.RouteUpdater?.Invoke(route) ?? route;
        }

        return true;
    }

    public override void AfterGetClassesEndpointDefinition(string behaviorType, string method, string route, IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var rule in VersionRules.Where(rule =>
                rule.Kind is EndpointKind.GetBehaviorClasses or EndpointKind.All &&
                (
                    rule.BehaviorType == behaviorType ||
                    (rule.BehaviorType == null && rule.BehaviorClass == null)
                )
            )
        )
        {
            rule.EndpointConfigurator?.Invoke(routeHandlerBuilder);
        }
    }

    public override bool BeforeGetAllClassesEndpointDefinition(ref string method, ref string route)
    {
        foreach (var rule in VersionRules.Where(rule => rule.Kind is EndpointKind.GetAllBehaviorClasses or EndpointKind.All && rule.BehaviorType == null && rule.BehaviorClass == null))
        {
            if (rule.Disable)
            {
                return false;
            }

            route = rule.RouteUpdater?.Invoke(route) ?? route;
        }

        return true;
    }

    public override void AfterGetAllClassesEndpointDefinition(string method, string route, IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var rule in VersionRules.Where(rule => rule.Kind is EndpointKind.GetAllBehaviorClasses or EndpointKind.All && rule.BehaviorType == null && rule.BehaviorClass == null))
        {
            rule.EndpointConfigurator?.Invoke(routeHandlerBuilder);
        }
    }

    public override bool BeforeGetInstancesEndpointDefinition(BehaviorClass behaviorClass, ref string method, ref string route)
    {
        foreach (var rule in VersionRules.Where(rule =>
                     rule.Kind is EndpointKind.GetInstances or EndpointKind.All &&
                     (
                         (rule.BehaviorType == null && rule.BehaviorClass == behaviorClass) ||
                         rule.BehaviorType == behaviorClass.Type ||
                         (rule.BehaviorType == null && rule.BehaviorClass == null)
                     )
                )
        )
        {
            if (rule.Disable)
            {
                return false;
            }

            route = rule.RouteUpdater?.Invoke(route) ?? route;
            RecordConfigurator(rule);
        }

        return true;
    }

    public override void AfterGetInstancesEndpointDefinition(BehaviorClass behaviorClass, string method, string route, IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var rule in VersionRules.Where(rule =>
                     rule.Kind is EndpointKind.GetInstances or EndpointKind.All &&
                     (
                         (rule.BehaviorType == null && rule.BehaviorClass == behaviorClass) ||
                         rule.BehaviorType == behaviorClass.Type ||
                         (rule.BehaviorType == null && rule.BehaviorClass == null)
                     )
                )
        )
        {
            rule.EndpointConfigurator?.Invoke(routeHandlerBuilder);
        }
    }

    public override bool BeforeGetInstancesEndpointDefinition(string behaviorType, ref string method, ref string route)
    {
        foreach (var rule in VersionRules.Where(rule =>
                rule.Kind is EndpointKind.GetInstances or EndpointKind.All &&
                (
                    rule.BehaviorType == behaviorType ||
                    (rule.BehaviorType == null && rule.BehaviorClass == null)
                )
            )
        )
        {
            if (rule.Disable)
            {
                return false;
            }

            route = rule.RouteUpdater?.Invoke(route) ?? route;
        }

        return true;
    }

    public override void AfterGetInstancesEndpointDefinition(string behaviorType, string method, string route,
        IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var rule in VersionRules.Where(rule =>
                rule.Kind is EndpointKind.GetInstances or EndpointKind.All &&
                (
                    rule.BehaviorType == behaviorType ||
                    (rule.BehaviorType == null && rule.BehaviorClass == null)
                )
            )
        )
        {
            rule.EndpointConfigurator?.Invoke(routeHandlerBuilder);
        }
    }

    public override bool BeforeGetAllInstancesEndpointDefinition(ref string method, ref string route)
    {
        foreach (var rule in VersionRules.Where(rule => rule.Kind is EndpointKind.GetAllInstances or EndpointKind.All && rule.BehaviorType == null && rule.BehaviorClass == null))
        {
            if (rule.Disable)
            {
                return false;
            }

            route = rule.RouteUpdater?.Invoke(route) ?? route;
        }

        return true;
    }

    public override void AfterGetAllInstancesEndpointDefinition(string method, string route,
        IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var rule in VersionRules.Where(rule => rule.Kind is EndpointKind.GetAllInstances or EndpointKind.All && rule.BehaviorType == null && rule.BehaviorClass == null))
        {
            rule.EndpointConfigurator?.Invoke(routeHandlerBuilder);
        }
    }

    public override bool BeforeCustomEndpointDefinition(BehaviorClass behaviorClass, bool isDefaultInstance, ref string[] methods, ref string route)
    {
        foreach (var rule in VersionRules.Where(rule => rule.Kind is EndpointKind.Custom or EndpointKind.All))
        {
            if (rule.BehaviorType == null || rule.BehaviorType == behaviorClass.Type)
            {
                if (rule.BehaviorClass == null || rule.BehaviorClass == behaviorClass)
                {
                    if (rule.IsDefaultInstance == null || rule.IsDefaultInstance == isDefaultInstance)
                    {
                        if (rule.Disable)
                        {
                            return false;
                        }

                        route = rule.RouteUpdater?.Invoke(route) ?? route;
                        RecordConfigurator(rule);
                    }
                }
            }
        }

        return true;
    }

    public override void AfterCustomEndpointDefinition(BehaviorClass behaviorClass, bool isDefaultInstance, string[] methods, string route,
        IEndpointConventionBuilder routeHandlerBuilder)
    {
        foreach (var rule in VersionRules.Where(rule => rule.Kind is EndpointKind.Custom or EndpointKind.All))
        {
            if (rule.BehaviorType == null || rule.BehaviorType == behaviorClass.Type)
            {
                if (rule.BehaviorClass == null || rule.BehaviorClass == behaviorClass)
                {
                    if (rule.IsDefaultInstance == null || rule.IsDefaultInstance == isDefaultInstance)
                    {
                        rule.EndpointConfigurator?.Invoke(routeHandlerBuilder);
                    }
                }
            }
        }
    }

    public override IEnumerable<BehaviorClass> FilterBehaviorClasses(IEnumerable<BehaviorClass> behaviorClasses)
        => behaviorClasses.Where(c =>
            !Rules.Any(rule =>
                rule.Disable &&
                rule.Versions == null &&
                rule.IsDefaultInstance == null &&
                rule.Event == null && rule.EventName == null &&
                rule.Kind is EndpointKind.All &&
                (
                    rule.BehaviorClass == c ||
                    (rule.BehaviorClass == null && rule.BehaviorType == c.Type)
                )
            )
        ).ToArray();

    internal IEnumerable<int> FilterBehaviorVersions(BehaviorClass behaviorClass, IEnumerable<int> versions)
        => versions.Where(version => !Rules.Any(rule =>
            rule.Disable && rule.Kind == EndpointKind.All && rule.IsDefaultInstance == null &&
            rule.Event == null && rule.EventName == null &&
            (rule.BehaviorClass == null || rule.BehaviorClass == behaviorClass) &&
            (rule.BehaviorType == null || rule.BehaviorType == behaviorClass.Type) &&
            (rule.Versions == null || rule.Versions.Contains(version))));
}