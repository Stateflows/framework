using Stateflows.StateMachines.Models;

namespace Stateflows.StateMachines.Registration.Interfaces.Internal
{
    /// <summary>Exposes the definition graph being configured by an internal registration builder.</summary>
    internal interface IGraphBuilder
    {
        /// <summary>Gets the behavior definition graph being configured.</summary>
        Graph Graph { get; }
    }
}