namespace Stateflows.Activities.Registration.Interfaces
{
    /// <summary>Exposes the identity and kind of the activity node being configured.</summary>
    public interface INodeBuilder
    {
        /// <summary>Gets the registered name of the activity node.</summary>
        string Name { get; }
        /// <summary>Gets the kind of activity node being configured.</summary>
        NodeType Type { get; }
    }
}