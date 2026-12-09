using System.Collections.Generic;
using System;
using Stateflows.Activities.Registration.Builders;
using Stateflows.Common;
using Stateflows.Payloads;

namespace Stateflows.Activities.Registration.Interfaces.Base;

/// <summary>Adds caller-directed output boundaries to a root activity.</summary>
/// <typeparam name="TReturn">The fluent builder type.</typeparam>
public interface IActivityOutputBase<out TReturn>
{
    /// <summary>Adds an output pin that returns tokens to the caller at quiescence, or discards them without a
    /// caller.</summary>
    /// <typeparam name="TToken">Type of tokens carried by the configured pin or flow.</typeparam>
    /// <param name="name">Optional globally unique node name; defaults to OutputPin&lt;TToken&gt;.Name.</param>
    /// <param name="buildAction">Optional callback enabling immediate streaming delivery to an embedded caller.</param>
    /// <returns>The current builder for continued configuration.</returns>
    /// <remarks>When <paramref name="name" /> is omitted, the pin is targeted with OutputPin&lt;TToken&gt;.</remarks>
    TReturn AddOutputPin<TToken>(string? name = null, Action<IOutputPinBuilder> buildAction = null);

    /// <summary>Adds an output pin with caller-delivery settings.</summary>
    /// <typeparam name="TToken">Type of tokens carried by the configured pin or flow.</typeparam>
    /// <param name="buildAction">Callback configuring token delivery.</param>
    /// <returns>The current builder for continued configuration.</returns>
    TReturn AddOutputPin<TToken>(Action<IOutputPinBuilder> buildAction);

    /// <summary>Adds an output pin for payload tokens with the specified names.</summary>
    /// <param name="tokenNames">Payload token names emitted by the pin.</param>
    /// <param name="pinName">Optional globally unique node name.</param>
    /// <param name="buildAction">Optional callback configuring token delivery.</param>
    /// <returns>The current builder for continued configuration.</returns>
    TReturn AddPayloadOutputPin(IReadOnlyList<string> tokenNames, string? pinName = null, Action<IOutputPinBuilder> buildAction = null)
        => PayloadFlowScope.With(tokenNames, nameof(tokenNames), () => AddOutputPin<Payload>(pinName, buildAction));

    /// <summary>Adds an output pin for payload tokens with the specified names.</summary>
    /// <param name="tokenNames">Payload token names emitted by the pin.</param>
    /// <param name="buildAction">Optional callback configuring token delivery.</param>
    /// <returns>The current builder for continued configuration.</returns>
    TReturn AddPayloadOutputPin(IReadOnlyList<string> tokenNames, Action<IOutputPinBuilder> buildAction)
        => AddPayloadOutputPin(tokenNames, null, buildAction);
}
