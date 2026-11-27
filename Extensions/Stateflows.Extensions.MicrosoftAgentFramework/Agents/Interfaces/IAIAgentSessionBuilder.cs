using Stateflows.Common.Attributes;

namespace Stateflows.MAF.AIAgents;

/// <summary>Configures session storage for an agent in an activity.</summary>
public interface IAIAgentSessionBuilder
{
    /// <summary>Selects a session entity in the containing activity or owner scope.</summary>
    IAIAgentSessionBuilder SetSessionEntity(EntityScope scope, string? entityName = null);
}
