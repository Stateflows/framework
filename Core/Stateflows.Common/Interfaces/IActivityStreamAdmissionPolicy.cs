using Stateflows.Common.Context;

namespace Stateflows.Common.Interfaces;

/// <summary>Exposes whether a runtime can admit a streamed Activity input for a behavior.</summary>
public interface IActivityStreamAdmissionPolicy
{
    /// <summary>Determines whether an Activity with the supplied committed state can start streamed execution.</summary>
    bool CanAdmitStream(BehaviorId id, StateflowsContext context);

    /// <summary>Determines stream admission using the incoming event's definition-version header.</summary>
    /// <remarks>Implementations must explicitly support version headers to admit requests carrying them.</remarks>
    bool CanAdmitStream(BehaviorId id, StateflowsContext context, EventHolder eventHolder)
        => !eventHolder.Headers.ContainsKey(EventHeaderNames.BehaviorVersion) &&
           !eventHolder.Headers.ContainsKey(EventHeaderNames.EndpointDefinitionVersions) &&
           CanAdmitStream(id, context);

    /// <summary>Checks the entire token batch against the Activity's declared input boundary.</summary>
    bool AcceptsInput(BehaviorId id, StateflowsContext context, TokensInputEvent input);

    /// <summary>Checks an input batch using the incoming event's definition-version header.</summary>
    /// <remarks>Implementations must explicitly support version headers to admit requests carrying them.</remarks>
    bool AcceptsInput(BehaviorId id, StateflowsContext context, TokensInputEvent input, EventHolder eventHolder)
        => !eventHolder.Headers.ContainsKey(EventHeaderNames.BehaviorVersion) &&
           !eventHolder.Headers.ContainsKey(EventHeaderNames.EndpointDefinitionVersions) &&
           AcceptsInput(id, context, input);
}
