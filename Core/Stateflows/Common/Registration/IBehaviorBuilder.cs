using Microsoft.Extensions.DependencyInjection;

namespace Stateflows.Common.Registration
{
    /// <summary>Exposes the identity, version, and host services of a behavior being registered.</summary>
    public interface IBehaviorBuilder
    {
        /// <summary>Gets the behavior class represented by this builder.</summary>
        BehaviorClass BehaviorClass { get; }

        /// <summary>Gets the version of the behavior definition represented by this builder.</summary>
        int BehaviorVersion { get; }

        /// <summary>Gets the service collection belonging to this behavior's host.</summary>
        IServiceCollection RegistrationServices => throw new System.NotSupportedException("This behavior builder does not expose its registration services.");
    }
}