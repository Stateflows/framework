namespace Stateflows.Activities;

/// <summary>Configures delivery from a root activity output pin.</summary>
public interface IOutputPinBuilder
{
    /// <summary>Delivers tokens immediately instead of waiting for activity quiescence.</summary>
    IOutputPinBuilder SetStreaming(bool streaming = true);
}
