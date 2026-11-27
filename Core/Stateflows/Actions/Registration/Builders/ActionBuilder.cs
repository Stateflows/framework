using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Stateflows.Actions.Models;
using Stateflows.Actions.Registration.Interfaces;
using Stateflows.Actions.Registration.Interfaces.Base;
using Stateflows.Common.Classes;
using Stateflows.Common.Interfaces;

namespace Stateflows.Actions.Registration.Builders;

internal class ActionBuilder(ActionModel model) : IActionBuilder
{
    public ActionModel Model => model;
    
    public IActionBuilder AddInterceptor(ActionInterceptorFactoryAsync interceptorFactory)
    {
        Model.InterceptorFactories.Add(interceptorFactory);

        return this;
    }

    IActionBuilder IActionObservability<IActionBuilder>.AddInterceptor<TInterceptor>()
        => AddInterceptor<TInterceptor>();

    IActionBuilder IActionObservability<IActionBuilder>.AddInterceptor(ActionInterceptorFactoryAsync interceptorFactory)
        => AddInterceptor(interceptorFactory);

    public IActionBuilder AddInterceptor<TInterceptor>()
        where TInterceptor : class, global::Stateflows.Common.IBehaviorInterceptor
    {
        model.InterceptorFactories.Add(serviceProvider =>
            Task.FromResult<global::Stateflows.Common.IBehaviorInterceptor>(
                StateflowsActivator.CreateClassInstance<TInterceptor>(serviceProvider)));

        return this;
    }

    public IActionBuilder AddObserver(ActionObserverFactoryAsync observerFactory)
    {
        model.ObserverFactories.Add(observerFactory);

        return this;
    }

    IActionBuilder IActionObservability<IActionBuilder>.AddObserver<TObserver>()
        => AddObserver<TObserver>();

    IActionBuilder IActionObservability<IActionBuilder>.AddObserver(ActionObserverFactoryAsync observerFactory)
        => AddObserver(observerFactory);

    public IActionBuilder AddObserver<TObserver>()
        where TObserver : class, IActionObserver
    {
        model.ObserverFactories.Add(serviceProvider =>
            Task.FromResult<IActionObserver>(StateflowsActivator.CreateClassInstance<TObserver>(serviceProvider)));

        return this;
    }

    public IActionBuilder AddExceptionHandler(ActionExceptionHandlerFactoryAsync exceptionHandlerFactory)
    {
        model.ExceptionHandlerFactories.Add(exceptionHandlerFactory);

        return this;
    }

    IActionBuilder IActionObservability<IActionBuilder>.AddExceptionHandler<TExceptionHandler>()
        => AddExceptionHandler<TExceptionHandler>();

    IActionBuilder IActionObservability<IActionBuilder>.AddExceptionHandler(
        ActionExceptionHandlerFactoryAsync exceptionHandlerFactoryAsync)
        => AddExceptionHandler(exceptionHandlerFactoryAsync);

    public IActionBuilder AddExceptionHandler<TExceptionHandler>()
        where TExceptionHandler : class, IActionExceptionHandler
    {
        model.ExceptionHandlerFactories.Add(serviceProvider =>
            Task.FromResult<IActionExceptionHandler>(
                StateflowsActivator.CreateClassInstance<TExceptionHandler>(serviceProvider)));

        return this;
    }

    public IActionBuilder SetResourceName(string resourceName)
    {
        Model.ResourceName = resourceName;

        return this;
    }
    
    public IActionBuilder SetCustomBehaviorClassType(string behaviorClassType)
    {
        Model.BehaviorClassType = behaviorClassType;

        return this;
    }

    IActionBuilder IActionUtils<IActionBuilder>.SetIsStateless(bool isStateless)
        => SetIsStateless(isStateless);

    public IActionBuilder AddConsumedEvent<TEvent>()
    {
        Model.ConsumedEventTypes.Add(typeof(TEvent));
        if (!Model.ConsumedBindingOrder.Contains(typeof(TEvent)))
            Model.ConsumedBindingOrder.Add(typeof(TEvent));

        return this;
    }

    public IActionBuilder AddConsumedPayloadEvent(IReadOnlyList<string> eventNames)
    {
        var names = Stateflows.Payloads.PayloadNameSet.Validate(eventNames, nameof(eventNames));
        foreach (var name in names)
        {
            if (!Model.ConsumedEventNames.Contains(name))
                Model.ConsumedEventNames.Add(name);
        }
        if (!Model.ConsumedBindingOrder.Contains(typeof(Stateflows.Common.Payload)))
            Model.ConsumedBindingOrder.Add(typeof(Stateflows.Common.Payload));

        return this;
    }

    public IActionBuilder AddProducedEvent<TEvent>()
    {
        Model.ProducedEventTypes.Add(typeof(TEvent));

        return this;
    }

    public IActionBuilder AddConsumedToken<TToken>()
    {
        Model.ConsumedTokenTypes.Add(typeof(TToken));
        if (!Model.ConsumedBindingOrder.Contains(typeof(TToken)))
            Model.ConsumedBindingOrder.Add(typeof(TToken));

        return this;
    }

    public IActionBuilder AddProducedToken<TToken>()
    {
        Model.ProducedTokenTypes.Add(typeof(TToken));

        return this;
    }

    public IActionBuilder AddConsumedPayloadToken(IReadOnlyList<string> tokenNames)
    {
        var names = Stateflows.Payloads.PayloadNameSet.Validate(tokenNames, nameof(tokenNames));
        foreach (var name in names)
        {
            if (!Model.ConsumedPayloadTokenNames.Contains(name, StringComparer.Ordinal))
                Model.ConsumedPayloadTokenNames.Add(name);
        }
        if (!Model.ConsumedTokenTypes.Contains(typeof(Stateflows.Common.Payload)))
            Model.ConsumedTokenTypes.Add(typeof(Stateflows.Common.Payload));

        return this;
    }

    public IActionBuilder AddProducedPayloadToken(IReadOnlyList<string> tokenNames)
    {
        var names = Stateflows.Payloads.PayloadNameSet.Validate(tokenNames, nameof(tokenNames));
        foreach (var name in names)
        {
            if (!Model.ProducedPayloadTokenNames.Contains(name, StringComparer.Ordinal))
                Model.ProducedPayloadTokenNames.Add(name);
        }
        if (!Model.ProducedTokenTypes.Contains(typeof(Stateflows.Common.Payload)))
            Model.ProducedTokenTypes.Add(typeof(Stateflows.Common.Payload));

        return this;
    }

    IActionBuilder IActionUtils<IActionBuilder>.SetResourceName(string resourceName)
        => SetResourceName(resourceName);

    public IActionBuilder SetIsStateless(bool isStateless)
    {
        model.IsStateless = isStateless;

        return this;
    }
}

internal class ActionBuilder<TAction>(ActionModel model) : ActionBuilder(model), IActionBuilder<TAction>
    where TAction : class, IAction
{
    public IActionBuilder<TAction> Configure(System.Action<TAction> action)
    {
        model.ConfigurationActions.Add(o => action((TAction)o));
        
        return this;
    }

    IActionBuilder<TAction> IActionUtils<IActionBuilder<TAction>>.SetResourceName(string resourceName)
        => SetResourceName(resourceName) as IActionBuilder<TAction>;

    public IActionBuilder<TAction> SetCustomBehaviorClassType(string behaviorClassType)
    {
        Model.BehaviorClassType = behaviorClassType;

        return this;
    }

    IActionBuilder<TAction> IActionUtils<IActionBuilder<TAction>>.SetIsStateless(bool isStateless)
        => SetIsStateless(isStateless) as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionUtils<IActionBuilder<TAction>>.AddConsumedEvent<TEvent>()
        => AddConsumedEvent<TEvent>() as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionUtils<IActionBuilder<TAction>>.AddConsumedPayloadEvent(IReadOnlyList<string> eventNames)
        => AddConsumedPayloadEvent(eventNames) as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionUtils<IActionBuilder<TAction>>.AddProducedEvent<TEvent>()
        => AddProducedEvent<TEvent>() as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionUtils<IActionBuilder<TAction>>.AddConsumedToken<TToken>()
        => AddConsumedToken<TToken>() as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionUtils<IActionBuilder<TAction>>.AddProducedToken<TToken>()
        => AddProducedToken<TToken>() as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionUtils<IActionBuilder<TAction>>.AddConsumedPayloadToken(IReadOnlyList<string> tokenNames)
        => AddConsumedPayloadToken(tokenNames) as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionUtils<IActionBuilder<TAction>>.AddProducedPayloadToken(IReadOnlyList<string> tokenNames)
        => AddProducedPayloadToken(tokenNames) as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionObservability<IActionBuilder<TAction>>.AddInterceptor(ActionInterceptorFactoryAsync interceptorFactory)
        => AddInterceptor(interceptorFactory) as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionObservability<IActionBuilder<TAction>>.AddInterceptor<TInterceptor>()
        => AddInterceptor<TInterceptor>() as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionObservability<IActionBuilder<TAction>>.AddObserver(ActionObserverFactoryAsync observerFactory)
        => AddObserver(observerFactory) as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionObservability<IActionBuilder<TAction>>.AddObserver<TObserver>()
        => AddObserver<TObserver>() as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionObservability<IActionBuilder<TAction>>.AddExceptionHandler(ActionExceptionHandlerFactoryAsync exceptionHandlerFactoryAsync)
        => AddExceptionHandler(exceptionHandlerFactoryAsync) as IActionBuilder<TAction>;

    IActionBuilder<TAction> IActionObservability<IActionBuilder<TAction>>.AddExceptionHandler<TExceptionHandler>()
        => AddExceptionHandler<TExceptionHandler>() as IActionBuilder<TAction>;
}