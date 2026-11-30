using System.Threading.Tasks;

namespace Stateflows.Common;

/// <summary>Selects the variable portion of an embedded behavior's instance identifier.</summary>
/// <typeparam name="TContext">The context of the invocation that embeds the behavior.</typeparam>
/// <param name="context">The invoking operation's context.</param>
/// <returns>A nonempty instance suffix. The framework retains the parent instance prefix.</returns>
public delegate Task<string> BehaviorInstanceIdSelectorAsync<in TContext>(TContext context);
