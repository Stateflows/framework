using Stateflows.Common.Attributes;
using Stateflows.Entities;

namespace Stateflows.MAF.AIAgents.Classes;

internal sealed class AIAgentSessionBuilder : IAIAgentSessionBuilder
{
    public EntityScope? Scope { get; private set; }
    public string? Name { get; private set; }

    public IAIAgentSessionBuilder SetSessionEntity(EntityScope scope, string? entityName = null)
    {
        if (scope is not EntityScope.Parent and not EntityScope.Owner)
            throw new ArgumentOutOfRangeException(nameof(scope), "Session entities must belong to the parent or owner behavior.");
        if (entityName is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(entityName);
        Scope = scope;
        Name = entityName ?? Entity<AIAgentSessionEntity>.Name;
        return this;
    }
}
