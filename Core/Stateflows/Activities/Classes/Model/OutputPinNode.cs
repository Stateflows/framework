using System.Threading;
using System.Threading.Tasks;
using Stateflows.Common.Interfaces;
using Stateflows.Activities.Context.Classes;

namespace Stateflows.Activities;

/// <summary>Passes input tokens to an activity output boundary.</summary>
/// <typeparam name="TEvent">The output token type.</typeparam>
public sealed class OutputPinNode<TEvent>(IInputTokens<TEvent> tokens) :
    IActionNode, ITokenConsumer<TEvent>
{
    /// <inheritdoc />
    public Task ExecuteAsync(CancellationToken cancellationToken)
    {
        ((Stateflows.Activities.Context.Interfaces.IActionContext)ActivityNodeContextAccessor.Context.Value).OutputRange(tokens);
        return Task.CompletedTask;
    }
}
