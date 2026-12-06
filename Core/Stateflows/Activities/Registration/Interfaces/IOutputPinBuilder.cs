namespace Stateflows.Activities;

/// <summary>Configures delivery from a root activity output pin.</summary>
public interface IOutputPinBuilder
{
    /// <summary>Delivers tokens immediately instead of waiting for activity quiescence.</summary>
    /// <param name="streaming">True to forward tokens to the embedded caller immediately; false to buffer them until
    /// activity quiescence.</param>
    /// <returns>The current builder for continued configuration.</returns>
    IOutputPinBuilder SetStreaming(bool streaming = true);
}
