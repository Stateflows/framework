using Stateflows.StateMachines.Models;

namespace Stateflows.StateMachines.Registration.Interfaces.Internal
{
    /// <summary>Exposes the transition model being configured by an internal registration builder.</summary>
    internal interface IEdgeBuilder
    {
        /// <summary>Gets the configured edge and its operation metadata.</summary>
        Edge Edge { get; }
    }
}