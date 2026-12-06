using Stateflows.MAF.AIAgents;

namespace Stateflows.Activities
{
    /// <summary>Runtime model element representing an AIAgent behavior node.</summary>
    /// <typeparam name="TAIAgent">AIAgent behavior class.</typeparam>
    public sealed class AIAgentBehaviorNode<TAIAgent> : IActionNode
        where TAIAgent : class, IAIAgent
    {
        /// <summary>Gets the registered model name of this node type.</summary>
        public static string Name => ActivityNode<AIAgentBehaviorNode<TAIAgent>>.Name;

        /// <inheritdoc />
        public Task ExecuteAsync(CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
