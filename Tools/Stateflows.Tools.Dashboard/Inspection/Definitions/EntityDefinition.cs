using Stateflows.Common;
using Stateflows.Entities;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;

namespace Stateflows.Tools.Dashboard.Inspection.Definitions;

internal sealed record EntityDefinition(string Id, string Name, int Version, bool Embedded,
    List<EntityMember> Members, string? ParentType, string? ParentName);
internal sealed record EntityMember(string Id, string Name, string Kind, string Type, string? Access = null,
    IReadOnlyList<string>? EventNames = null);

internal sealed class EntityCatalogVisitor(List<EntityDefinition> definitions) : EntityVisitor
{
    private readonly Dictionary<(string, int), EntityDefinition> byName = [];

    public override Task EntityAddingAsync<TTemplate>(string entityId, string entityName, int entityVersion,
        BehaviorClass? ownerClass, BehaviorClass? parentClass, bool hasDefaultInstance)
    {
        var definition = new EntityDefinition(entityId, entityName, entityVersion, parentClass.HasValue, [],
            parentClass?.Type, parentClass?.Name);
        byName.Add((entityName, entityVersion), definition);
        definitions.Add(definition);
        return Task.CompletedTask;
    }

    public override Task FieldAddedAsync<TTemplate, TField>(string fieldId, string entityName, int entityVersion,
        string fieldName, bool hasDefaultValue, TField defaultValue, bool isComputed, FieldAccess fieldAccess)
    {
        byName[(entityName, entityVersion)].Members.Add(new(fieldId, fieldName, isComputed ? "computed field" : "field",
            typeof(TField).Name, fieldAccess.ToString()));
        return Task.CompletedTask;
    }

    public override Task MutationAddedAsync<TTemplate, TEvent>(string mutationId, string entityName, int entityVersion,
        IReadOnlyList<string> eventNames)
    {
        byName[(entityName, entityVersion)].Members.Add(new(mutationId, string.Join(", ", eventNames), "mutation", typeof(TEvent).Name,
            EventNames: eventNames.ToArray()));
        return Task.CompletedTask;
    }

    public override Task ProjectionAddedAsync<TTemplate, TProjection>(string projectionId, string entityName, int entityVersion,
        PublishScope publishScope)
    {
        byName[(entityName, entityVersion)].Members.Add(new(projectionId, typeof(TProjection).Name, "projection", typeof(TProjection).Name));
        return Task.CompletedTask;
    }

    public override Task QueryAddedAsync<TTemplate, TQuery, TResult>(string queryId, string name, int version)
    {
        byName[(name, version)].Members.Add(new(queryId, typeof(TQuery).Name, "query", typeof(TResult).Name));
        return Task.CompletedTask;
    }
}
