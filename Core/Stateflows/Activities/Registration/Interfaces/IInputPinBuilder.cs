using Stateflows.Activities.Registration.Interfaces.Base;
using Stateflows.Activities.Registration.Interfaces;

namespace Stateflows.Activities;

/// <summary>Configures object flows carrying the input pin's declared token type.</summary>
/// <typeparam name="TToken">Type of tokens carried by the configured pin or flow.</typeparam>
public interface IInputPinBuilder<out TToken> : IDecisionFlowBase<TToken, IInputPinBuilder<TToken>>;

/// <summary>Configures typed flows on an inherited input pin.</summary>
/// <typeparam name="TToken">Type of tokens carried by the configured pin or flow.</typeparam>
public interface IOverridenInputPinBuilder<TToken> : IInputPinBuilder<TToken>
{
    /// <summary>Reconfigures an inherited flow carrying this pin's token type.</summary>
    /// <param name="targetNodeName">Registered name of the node receiving the configured flow.</param>
    /// <param name="buildAction">Callback configuring the selected node or flow, not the enclosing activity.</param>
    /// <returns>The current builder for continued configuration.</returns>
    IOverridenInputPinBuilder<TToken> UseFlow(string targetNodeName, ObjectFlowBuildAction<TToken> buildAction);
}
