using System.Threading;
using System.Threading.Tasks;

namespace Stateflows.Activities
{
    /// <summary>Runtime model element representing an activity behavior node.</summary>
    /// <typeparam name="TActivity">Activity behavior class.</typeparam>
    public sealed class ActivityBehaviorNode<TActivity> : IActionNode
        where TActivity : class, IActivity
    {
        /// <summary>Gets the registered model name of this node type.</summary>
        public static string Name => ActivityNode<ActivityBehaviorNode<TActivity>>.Name;

        /// <inheritdoc />
        public Task ExecuteAsync(CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
