using System.Collections.Generic;

namespace Stateflows.StateMachines.Registration.Interfaces;

/// <summary>Exposes metadata shared by elements of a state machine definition.</summary>
public interface IStateMachineMetadataBuilder
{
    /// <summary>Gets the state machine's shared metadata.</summary>
    Dictionary<string, object> StateMachineMetadata { get; }
}
