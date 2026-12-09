using Microsoft.AspNetCore.Builder;
using Stateflows.Common.Classes;
using Stateflows.Extensions.MinimalAPIs.Interfaces;
using Stateflows.Extensions.MinimalAPIs.Interfaces.Configuration;

namespace Stateflows.Extensions.MinimalAPIs;

internal class MinimalAPIsBuilder(IServiceProvider serviceProvider) :
    IMinimalAPIsBuilder,
    IBehaviorClassEndpointsConfiguration,
    IEndpointConfiguration,
    IStateMachinesEndpointsConfiguration,
    IActivitiesEndpointsConfiguration,
    IActionsEndpointsConfiguration,
    IEntitiesEndpointsConfiguration,
    IBehaviorInstanceEndpointsConfiguration
{
    private readonly List<Func<IServiceProvider, IEndpointDefinitionInterceptor>> interceptorFactories = [];
    private ConfigurationInterceptor? interceptor = null;
    public string? CurrentType = null;
    public BehaviorClass? CurrentClass = null;
    public Type? CurrentEvent = null;
    public string? CurrentEventName = null;
    public EndpointKind CurrentKind = EndpointKind.All;
    public bool? CurrentIsDefaultInstance = null;
    public int[]? CurrentVersions = null;

    public IBehaviorClassEndpointsConfiguration ConfigureVersions(int[] versions,
        Action<IBehaviorClassEndpointsConfiguration> configureVersionsAction)
    {
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentNullException.ThrowIfNull(configureVersionsAction);
        if (versions.Length == 0 || versions.Any(version => version <= 0))
            throw new ArgumentException("Select at least one positive behavior definition version.", nameof(versions));

        var previous = (CurrentKind, CurrentType, CurrentClass, CurrentEvent, CurrentEventName, CurrentIsDefaultInstance, CurrentVersions);
        CurrentVersions = CurrentVersions == null
            ? versions.Distinct().ToArray()
            : CurrentVersions.Intersect(versions).ToArray();
        try
        {
            configureVersionsAction(this);
        }
        finally
        {
            (CurrentKind, CurrentType, CurrentClass, CurrentEvent, CurrentEventName, CurrentIsDefaultInstance, CurrentVersions) = previous;
        }
        return this;
    }

    internal string ApiRoutePrefix { get; private set; } = "stateflows";

    private ConfigurationInterceptor Interceptor
    {
        get
        {
            if (interceptor == null)
            {
                interceptor = new ConfigurationInterceptor();
                interceptorFactories.Add(_ => interceptor);
            }

            return interceptor;
        }
    }

    internal readonly Dictionary<Type, Action<System.ComponentModel.DataAnnotations.ValidationAttribute, Microsoft.OpenApi.OpenApiSchema>> ValidationSchemaMappers = new();

    internal IEnumerable<IEndpointDefinitionInterceptor> GetInterceptors()
        => interceptorFactories.Select(t => t(serviceProvider));

    public IMinimalAPIsBuilder MapValidationSchema<TAttribute>(Action<TAttribute, Microsoft.OpenApi.OpenApiSchema> schemaMapper)
        where TAttribute : System.ComponentModel.DataAnnotations.ValidationAttribute
    {
        ArgumentNullException.ThrowIfNull(schemaMapper);
        if (typeof(TAttribute) == typeof(System.ComponentModel.DataAnnotations.ValidationAttribute))
        {
            throw new ArgumentException("Register mapper for a specific validation attribute type, not ValidationAttribute itself.", nameof(TAttribute));
        }

        ValidationSchemaMappers[typeof(TAttribute)] = (attribute, schema) => schemaMapper((TAttribute)attribute, schema);
        return this;
    }

    public IMinimalAPIsBuilder SetApiRoutePrefix(string apiRoutePrefix)
    {
        ArgumentNullException.ThrowIfNull(apiRoutePrefix);
        ApiRoutePrefix = apiRoutePrefix.Trim('/');
        return this;
    }

    public IMinimalAPIsBuilder AddEndpointDefinitionInterceptor<TInterceptor>(Func<IServiceProvider, TInterceptor>? interceptorFactory = null)
        where TInterceptor : class, IEndpointDefinitionInterceptor
    {
        interceptorFactories.Add(StateflowsActivator.CreateClassInstance<TInterceptor>);
        return this;
    }

    private MinimalAPIsBuilder ConfigureAllEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.All;
        CurrentType = null;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureEndpointAction.Invoke(this);

        return this;
    }

    IActionsEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IActionsEndpointsConfiguration>.ConfigureCustomEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureCustomEndpoints(configureEndpointAction);

    IActivitiesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IActivitiesEndpointsConfiguration>.ConfigureCustomEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureCustomEndpoints(configureEndpointAction);

    IStateMachinesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IStateMachinesEndpointsConfiguration>.ConfigureCustomEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureCustomEndpoints(configureEndpointAction);

    private MinimalAPIsBuilder ConfigureAllEndpoints(string behaviorType, Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.All;
        CurrentType = behaviorType;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureEndpointAction.Invoke(this);

        return this;
    }

    IStateMachinesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IStateMachinesEndpointsConfiguration>.ConfigureAllEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureAllEndpoints(BehaviorType.StateMachine, configureEndpointAction);

    IActivitiesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IActivitiesEndpointsConfiguration>.ConfigureAllEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureAllEndpoints(BehaviorType.Activity, configureEndpointAction);

    IActionsEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IActionsEndpointsConfiguration>.ConfigureAllEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureAllEndpoints(BehaviorType.Action, configureEndpointAction);

    IStateMachinesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IStateMachinesEndpointsConfiguration>.ConfigureGetInstancesEndpoint(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureGetInstancesEndpoint(BehaviorType.StateMachine, configureEndpointAction);

    IBehaviorClassEndpointsConfiguration IBehaviorClassEndpointsConfiguration.ConfigureCustomEndpoints(
        Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureCustomEndpoints(configureEndpointAction);

    private MinimalAPIsBuilder ConfigureCustomEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.Custom;
        CurrentEvent = null;

        configureEndpointAction.Invoke(this);

        return this;
    }

    IActivitiesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IActivitiesEndpointsConfiguration>.ConfigureGetInstancesEndpoint(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureGetInstancesEndpoint(BehaviorType.Activity, configureEndpointAction);

    IActionsEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IActionsEndpointsConfiguration>.ConfigureGetInstancesEndpoint(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureGetInstancesEndpoint(BehaviorType.Action, configureEndpointAction);

    IBehaviorClassEndpointsConfiguration IBehaviorClassEndpointsConfiguration.ConfigureGetInstancesEndpoint(Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.GetInstances;
        CurrentEvent = null;

        configureEndpointAction.Invoke(this);

        return this;
    }

    IActionsEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IActionsEndpointsConfiguration>.ConfigureGetClassesEndpoint(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureGetClassesEndpoint(BehaviorType.StateMachine, configureEndpointAction);

    IActivitiesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IActivitiesEndpointsConfiguration>.ConfigureGetClassesEndpoint(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureGetClassesEndpoint(BehaviorType.Activity, configureEndpointAction);

    IStateMachinesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IStateMachinesEndpointsConfiguration>.ConfigureGetClassesEndpoint(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureGetClassesEndpoint(BehaviorType.Action, configureEndpointAction);

    public void Disable()
    {
        Interceptor.Rules.Add(
            new EndpointConfigurationRule()
            {
                Kind = CurrentKind,
                BehaviorType = CurrentType,
                BehaviorClass = CurrentClass,
                Event = CurrentEvent,
                EventName = CurrentEventName,
                Versions = CurrentVersions?.ToArray(),
                Disable = true,
                IsDefaultInstance = CurrentIsDefaultInstance,
            }
        );
    }

    public IEndpointConfiguration UpdateRoute(Func<string, string> routeUpdater)
    {
        Interceptor.Rules.Add(
            new EndpointConfigurationRule()
            {
                Kind = CurrentKind,
                BehaviorType = CurrentType,
                BehaviorClass = CurrentClass,
                Event = CurrentEvent,
                EventName = CurrentEventName,
                Versions = CurrentVersions?.ToArray(),
                RouteUpdater = routeUpdater,
                IsDefaultInstance = CurrentIsDefaultInstance,
            }
        );

        return this;
    }

    public IEndpointConfiguration ConfigureHandler(Action<IEndpointConventionBuilder> routeHandlerBuilderAction)
    {
        Interceptor.Rules.Add(
            new EndpointConfigurationRule()
            {
                Kind = CurrentKind,
                BehaviorType = CurrentType,
                BehaviorClass = CurrentClass,
                Event = CurrentEvent,
                EventName = CurrentEventName,
                Versions = CurrentVersions?.ToArray(),
                EndpointConfigurator = routeHandlerBuilderAction,
                IsDefaultInstance = CurrentIsDefaultInstance,
            }
        );

        return this;
    }

    private MinimalAPIsBuilder ConfigureGetInstancesEndpoint(string behaviorType, Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.GetInstances;
        CurrentType = behaviorType;
        CurrentEvent = null;

        configureEndpointAction.Invoke(this);

        CurrentType = null;

        return this;
    }

    IBehaviorClassEndpointsConfiguration IBehaviorClassEndpointsConfiguration.ConfigureAllEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.All;
        CurrentEvent = null;

        configureEndpointAction.Invoke(this);

        return this;
    }

    public IMinimalAPIsBuilder ConfigureGetAllClassesEndpoint(Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.GetAllBehaviorClasses;
        CurrentType = null;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureEndpointAction.Invoke(this);

        return this;
    }

    private MinimalAPIsBuilder ConfigureGetClassesEndpoint(string behaviorType, Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.GetBehaviorClasses;
        CurrentType = behaviorType;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureEndpointAction.Invoke(this);

        CurrentType = null;

        return this;
    }

    public IMinimalAPIsBuilder ConfigureGetAllInstancesEndpoint(Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.GetAllInstances;
        CurrentType = null;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureEndpointAction.Invoke(this);

        return this;
    }

    public IMinimalAPIsBuilder ConfigureAllCustomEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.Custom;
        CurrentType = null;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureEndpointAction.Invoke(this);

        return this;
    }

    public IMinimalAPIsBuilder ConfigureStateMachines(Action<IStateMachinesEndpointsConfiguration> configureBehaviorClassAction)
    {
        CurrentKind = EndpointKind.All;
        CurrentType = BehaviorType.StateMachine;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureBehaviorClassAction.Invoke(this);

        CurrentClass = null;

        return this;
    }

    public IMinimalAPIsBuilder ConfigureActivities(Action<IActivitiesEndpointsConfiguration> configureBehaviorClassAction)
    {
        CurrentKind = EndpointKind.All;
        CurrentType = BehaviorType.Activity;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureBehaviorClassAction.Invoke(this);

        CurrentClass = null;

        return this;
    }

    public IMinimalAPIsBuilder ConfigureActions(Action<IActionsEndpointsConfiguration> configureBehaviorClassAction)
    {
        CurrentKind = EndpointKind.All;
        CurrentType = BehaviorType.Action;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureBehaviorClassAction.Invoke(this);

        CurrentClass = null;

        return this;
    }

    IMinimalAPIsBuilder IEventsConfiguration<IMinimalAPIsBuilder>.ConfigureAllEventEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureAllEventEndpoints(configureEndpointAction);

    IActionsEndpointsConfiguration IEventsConfiguration<IActionsEndpointsConfiguration>.ConfigureEventEndpoint<TEvent>(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureEventEndpoint<TEvent>(BehaviorType.Action, configureEndpointAction);

    IActivitiesEndpointsConfiguration IEventsConfiguration<IActivitiesEndpointsConfiguration>.ConfigureEventEndpoint<TEvent>(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureEventEndpoint<TEvent>(BehaviorType.Activity, configureEndpointAction);

    IStateMachinesEndpointsConfiguration IEventsConfiguration<IStateMachinesEndpointsConfiguration>.ConfigureEventEndpoint<TEvent>(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureEventEndpoint<TEvent>(BehaviorType.StateMachine, configureEndpointAction);

    IStateMachinesEndpointsConfiguration IEventsConfiguration<IStateMachinesEndpointsConfiguration>.ConfigureAllEventEndpoints(
        Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureAllEventEndpoints(configureEndpointAction);

    IActivitiesEndpointsConfiguration IEventsConfiguration<IActivitiesEndpointsConfiguration>.ConfigureAllEventEndpoints(
        Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureAllEventEndpoints(configureEndpointAction);

    IActionsEndpointsConfiguration IEventsConfiguration<IActionsEndpointsConfiguration>.ConfigureAllEventEndpoints(
        Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureAllEventEndpoints(configureEndpointAction);

    public MinimalAPIsBuilder ConfigureAllEventEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.Event;
        CurrentType = null;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureEndpointAction.Invoke(this);

        return this;
    }

    IBehaviorClassEndpointsConfiguration IEventsConfiguration<IBehaviorClassEndpointsConfiguration>.ConfigureEventEndpoint<TEvent>(Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.Event;
        CurrentEvent = typeof(TEvent);

        configureEndpointAction.Invoke(this);

        CurrentEvent = null;

        return this;
    }

    IBehaviorClassEndpointsConfiguration IEventsConfiguration<IBehaviorClassEndpointsConfiguration>.ConfigureAllEventEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.Event;
        CurrentEvent = null;

        configureEndpointAction.Invoke(this);

        return this;
    }

    public IMinimalAPIsBuilder ConfigureEventEndpoint<TEvent>(Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.Event;
        CurrentType = null;
        CurrentClass = null;
        CurrentEvent = typeof(TEvent);
        CurrentIsDefaultInstance = null;

        configureEndpointAction.Invoke(this);

        CurrentEvent = null;

        return this;
    }

    private MinimalAPIsBuilder ConfigureEventEndpoint<TEvent>(string behaviorType, Action<IEndpointConfiguration> configureEndpointAction)
    {
        CurrentKind = EndpointKind.Event;
        CurrentType = behaviorType;
        CurrentClass = null;
        CurrentEvent = typeof(TEvent);
        CurrentIsDefaultInstance = null;

        configureEndpointAction.Invoke(this);

        CurrentEvent = null;

        return this;
    }

    public IMinimalAPIsBuilder ConfigureEventEndpoint(string eventName, Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureEventEndpoint(null, eventName, configureEndpointAction);

    IStateMachinesEndpointsConfiguration IEventsConfiguration<IStateMachinesEndpointsConfiguration>.ConfigureEventEndpoint(string eventName, Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureEventEndpoint(BehaviorType.StateMachine, eventName, configureEndpointAction);

    IActivitiesEndpointsConfiguration IEventsConfiguration<IActivitiesEndpointsConfiguration>.ConfigureEventEndpoint(string eventName, Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureEventEndpoint(BehaviorType.Activity, eventName, configureEndpointAction);

    IActionsEndpointsConfiguration IEventsConfiguration<IActionsEndpointsConfiguration>.ConfigureEventEndpoint(string eventName, Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureEventEndpoint(BehaviorType.Action, eventName, configureEndpointAction);

    IEntitiesEndpointsConfiguration IEventsConfiguration<IEntitiesEndpointsConfiguration>.ConfigureEventEndpoint(string eventName, Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureEventEndpoint(BehaviorType.Entity, eventName, configureEndpointAction);

    IBehaviorClassEndpointsConfiguration IEventsConfiguration<IBehaviorClassEndpointsConfiguration>.ConfigureEventEndpoint(string eventName, Action<IEndpointConfiguration> configureEndpointAction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);

        CurrentKind = EndpointKind.Event;
        CurrentEvent = null;
        CurrentEventName = eventName;

        configureEndpointAction.Invoke(this);

        CurrentEventName = null;

        return this;
    }

    private MinimalAPIsBuilder ConfigureEventEndpoint(string? behaviorType, string eventName, Action<IEndpointConfiguration> configureEndpointAction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);

        CurrentKind = EndpointKind.Event;
        CurrentType = behaviorType;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentEventName = eventName;
        CurrentIsDefaultInstance = null;

        configureEndpointAction.Invoke(this);

        CurrentEventName = null;

        return this;
    }

    private MinimalAPIsBuilder ConfigureBehaviorClass(BehaviorClass behaviorClass, Action<IBehaviorClassEndpointsConfiguration> configureBehaviorClassAction)
    {
        CurrentKind = EndpointKind.All;
        CurrentType = null;
        CurrentClass = behaviorClass;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureBehaviorClassAction.Invoke(this);

        CurrentClass = null;

        return this;
    }

    public IStateMachinesEndpointsConfiguration ConfigureStateMachine(StateMachineClass stateMachineClass, Action<IBehaviorClassEndpointsConfiguration> configureBehaviorClassAction)
        => ConfigureBehaviorClass(stateMachineClass, configureBehaviorClassAction);

    public IActivitiesEndpointsConfiguration ConfigureActivity(ActivityClass activityClass, Action<IBehaviorClassEndpointsConfiguration> configureBehaviorClassAction)
        => ConfigureBehaviorClass(activityClass, configureBehaviorClassAction);

    public IActionsEndpointsConfiguration ConfigureAction(ActionClass actionClass, Action<IBehaviorClassEndpointsConfiguration> configureBehaviorClassAction)
        => ConfigureBehaviorClass(actionClass, configureBehaviorClassAction);

    public IEntitiesEndpointsConfiguration ConfigureEntity(EntityClass entityClass, Action<IBehaviorClassEndpointsConfiguration> configureBehaviorClassAction)
        => ConfigureBehaviorClass(entityClass, configureBehaviorClassAction);

    public IMinimalAPIsBuilder ConfigureEntities(Action<IEntitiesEndpointsConfiguration> configureBehaviorClassAction)
    {
        CurrentKind = EndpointKind.All;
        CurrentType = BehaviorType.Entity;
        CurrentClass = null;
        CurrentEvent = null;
        CurrentIsDefaultInstance = null;

        configureBehaviorClassAction.Invoke(this);

        CurrentClass = null;

        return this;
    }

    IEntitiesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IEntitiesEndpointsConfiguration>.ConfigureAllEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureAllEndpoints(BehaviorType.Entity, configureEndpointAction);

    IEntitiesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IEntitiesEndpointsConfiguration>.ConfigureGetInstancesEndpoint(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureGetInstancesEndpoint(BehaviorType.Entity, configureEndpointAction);

    IEntitiesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IEntitiesEndpointsConfiguration>.ConfigureGetClassesEndpoint(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureGetClassesEndpoint(BehaviorType.Entity, configureEndpointAction);

    IEntitiesEndpointsConfiguration IBaseBehaviorTypeEndpointsConfiguration<IEntitiesEndpointsConfiguration>.ConfigureCustomEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureCustomEndpoints(configureEndpointAction);

    IEntitiesEndpointsConfiguration IEventsConfiguration<IEntitiesEndpointsConfiguration>.ConfigureEventEndpoint<TEvent>(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureEventEndpoint<TEvent>(BehaviorType.Entity, configureEndpointAction);

    IEntitiesEndpointsConfiguration IEventsConfiguration<IEntitiesEndpointsConfiguration>.ConfigureAllEventEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureAllEventEndpoints(configureEndpointAction);

    public IBehaviorClassEndpointsConfiguration ConfigureDefaultInstance(Action<IBehaviorInstanceEndpointsConfiguration> configureInstanceAction)
    {
        CurrentIsDefaultInstance = true;
        configureInstanceAction.Invoke(this);
        CurrentIsDefaultInstance = null;
        
        return this;
    }

    public IBehaviorClassEndpointsConfiguration ConfigureStandardInstances(Action<IBehaviorInstanceEndpointsConfiguration> configureInstanceAction)
    {
        CurrentIsDefaultInstance = false;
        configureInstanceAction.Invoke(this);
        CurrentIsDefaultInstance = null;
        
        return this;
    }

    IBehaviorInstanceEndpointsConfiguration IBehaviorInstanceEndpointsConfiguration.ConfigureAllEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
    {
        ((IBehaviorClassEndpointsConfiguration)this).ConfigureAllEndpoints(configureEndpointAction);
        return this;
    }

    IBehaviorInstanceEndpointsConfiguration IBehaviorInstanceEndpointsConfiguration.ConfigureCustomEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureCustomEndpoints(configureEndpointAction);

    IMinimalAPIsBuilder IMinimalAPIsBuilder.ConfigureAllEndpoints(Action<IEndpointConfiguration> configureEndpointAction)
        => ConfigureAllEndpoints(configureEndpointAction);
}