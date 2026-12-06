using System.Threading;
using System.Threading.Tasks;
using Stateflows.Actions;

namespace Stateflows.Activities
{
    /// <summary>Runtime model element representing an action behavior node.</summary>
    /// <typeparam name="TAction">Action behavior class.</typeparam>
    public sealed class ActionBehaviorNode<TAction> : IActionNode
        where TAction : class, IAction
    {
        /// <summary>Gets the registered model name of this node type.</summary>
        public static string Name => ActivityNode<ActionBehaviorNode<TAction>>.Name;

        /// <inheritdoc />
        public Task ExecuteAsync(CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
