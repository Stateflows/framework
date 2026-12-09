using Stateflows.StateMachines.Models;

namespace Stateflows.StateMachines.Registration.Interfaces.Internal
{
    /// <summary>Exposes the vertex model being configured by an internal registration builder.</summary>
    internal interface IVertexBuilder
    {
        /// <summary>Gets the vertex on which the current registration is defined.</summary>
        Vertex Vertex { get; }
    }
}