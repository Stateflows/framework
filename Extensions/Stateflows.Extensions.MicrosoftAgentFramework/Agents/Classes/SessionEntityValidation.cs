using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common;
using Stateflows.Entities;

namespace Stateflows.MAF.AIAgents.Classes;

internal static class SessionEntityValidation
{
    public static async Task ValidateAsync(IServiceProvider services, BehaviorId ownerId, string name)
    {
        var entityName = $"{ownerId.Name}.entity.{name}";
        var locator = services.GetRequiredService<IEntityLocator>();
        if (!locator.TryLocateEntity(new EntityId(entityName, ownerId.Instance), out var entity))
            throw new InvalidOperationException($"Session entity '{name}' is not registered for '{ownerId.Name}'.");

        var info = await entity.RequestAsync(new EntityInfoRequest());
        if (info.Status != EventStatus.Consumed || info.Response is null)
            throw new InvalidOperationException($"Unable to inspect session entity '{name}' for '{ownerId.Name}'.");

        var visitor = new TemplateVisitor();
        await services.GetRequiredService<IEntitiesRegister>().VisitEntityAsync(entityName, info.Response.DefinitionVersion, visitor);
        if (visitor.Template != typeof(AIAgentSessionEntity))
            throw new InvalidOperationException($"Session entity '{name}' must be registered with template '{nameof(AIAgentSessionEntity)}'.");
    }

    private sealed class TemplateVisitor : EntityVisitor
    {
        public Type? Template { get; private set; }

        public override Task EntityAddingAsync<TTemplate>(string entityId, string entityName, int entityVersion,
            BehaviorClass? ownerClass, BehaviorClass? parentClass, bool hasDefaultInstance)
        {
            Template = typeof(TTemplate);
            return Task.CompletedTask;
        }
    }
}
