using System.Collections.Generic;

namespace Stateflows.Common.Registration.Interfaces
{
    /// <summary>Exposes the behavior registries accumulated by the framework builder.</summary>
    internal interface IStateflowsBehaviorsBuilder
    {
        /// <summary>Gets the registered behavior-definition registries.</summary>
        List<IBehaviorRegister> Registers { get; }
    }
}