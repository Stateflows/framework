using Stateflows.Activities.Registration.Interfaces.Base;

namespace Stateflows.Activities;

/// <summary>Configures external object flows for a reactive structured activity.</summary>
/// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
public interface IReactiveStructuredActivityExternalsBuilder :
    IObjectFlowBase<IReactiveStructuredActivityBuilder>,
    IControlFlowBase<IReactiveStructuredActivityBuilder>,
    INodeOptions<IReactiveStructuredActivityBuilder>
{
    /// <summary>Admits new arrivals into the active invocation. Mutually exclusive with Reentrant.</summary>
    /// <returns>The current builder for continued configuration.</returns>
    IReactiveStructuredActivityBuilder Interleave()
        => UpdateOptions(options => options | NodeOptions.Interleave);
}

/// <summary>Configures a reactive structured activity's graph and external flows.</summary>
/// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
public interface IReactiveStructuredActivityBuilder :
    IReactiveStructuredActivityExternalsBuilder,
    // IObjectFlowBase<IReactiveStructuredActivityBuilder>,
    // IControlFlowBase<IReactiveStructuredActivityBuilder>,
    IReactiveActivityBase<IReactiveStructuredActivityBuilder>,
    IActivitySpecials<IReactiveStructuredActivityBuilder>,
    IInitialBase<IReactiveStructuredActivityBuilder>,
    IFinalBase<IReactiveStructuredActivityBuilder>,
    IInputBase<IReactiveStructuredActivityBuilder>,
    IOutputBase<IReactiveStructuredActivityBuilder>,
    IExceptionHandlerBase<IReactiveStructuredActivityBuilder>,
    // INodeOptions<IReactiveStructuredActivityBuilder>,
    IStructuredActivityEvents<IReactiveStructuredActivityBuilder>,
    ISendEventBase<IReactiveStructuredActivityBuilder>,
    IPublishEventBase<IReactiveStructuredActivityBuilder>,
    IAcceptEventBase<IReactiveStructuredActivityBuilder>;

/// <summary>Provides fluent APIs for extending elements inherited from a reusable Activity definition.</summary>
/// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
/// <seealso href="https://github.com/Stateflows/framework/wiki/5.-Behaviors#definition-reuse-and-versions" />
public interface IOverridenReactiveStructuredActivityExternalsBuilder :
    IObjectFlowBase<IOverridenReactiveStructuredActivityBuilder>,
    IControlFlowBase<IOverridenReactiveStructuredActivityBuilder>,
    INodeOptions<IOverridenReactiveStructuredActivityBuilder>
{
    /// <summary>Admits new arrivals into the active invocation. Mutually exclusive with Reentrant.</summary>
    /// <returns>The current builder for continued configuration.</returns>
    IOverridenReactiveStructuredActivityBuilder Interleave()
        => UpdateOptions(options => options | NodeOptions.Interleave);
}

/// <summary>Provides fluent APIs for extending elements inherited from a reusable Activity definition.</summary>
/// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
/// <seealso href="https://github.com/Stateflows/framework/wiki/5.-Behaviors#definition-reuse-and-versions" />
public interface IOverridenReactiveStructuredActivityBuilder :
    IOverridenReactiveStructuredActivityExternalsBuilder,
    // IObjectFlowBase<IOverridenReactiveStructuredActivityBuilder>,
    // IControlFlowBase<IOverridenReactiveStructuredActivityBuilder>,
    IReactiveActivityBase<IOverridenReactiveStructuredActivityBuilder>,
    IReactiveActivityOverrides<IOverridenReactiveStructuredActivityBuilder>,
    IActivitySpecials<IOverridenReactiveStructuredActivityBuilder>,
    IInitialBase<IOverridenReactiveStructuredActivityBuilder>,
    IFinalBase<IOverridenReactiveStructuredActivityBuilder>,
    IInputBase<IOverridenReactiveStructuredActivityBuilder>,
    IOutputBase<IOverridenReactiveStructuredActivityBuilder>,
    IExceptionHandlerBase<IOverridenReactiveStructuredActivityBuilder>,
    // INodeOptions<IOverridenReactiveStructuredActivityBuilder>,
    IStructuredActivityEvents<IOverridenReactiveStructuredActivityBuilder>,
    ISendEventBase<IOverridenReactiveStructuredActivityBuilder>,
    ISendEventOverrides<IOverridenReactiveStructuredActivityBuilder>,
    IPublishEventBase<IOverridenReactiveStructuredActivityBuilder>,
    IPublishEventOverrides<IOverridenReactiveStructuredActivityBuilder>,
    IAcceptEventBase<IOverridenReactiveStructuredActivityBuilder>,
    IAcceptEventOverrides<IOverridenReactiveStructuredActivityBuilder>,
    IActivitySpecialsOverrides<IOverridenReactiveStructuredActivityBuilder>;