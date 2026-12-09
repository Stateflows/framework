namespace Stateflows.Entities.Context.Classes;

internal sealed class QueryObservationContext<TTemplate, TQuery>(
    EntityActionContext actionContext, TTemplate entity, TQuery query)
    : DelegatingActionContext(actionContext), IQueryObservationContext<TTemplate, TQuery>
{
    public TTemplate Entity { get; } = entity;
    public TQuery Query { get; } = query;
}

internal sealed class FieldDeleteObservationContext<TTemplate>(
    EntityActionContext actionContext, TTemplate entity, string fieldName)
    : DelegatingActionContext(actionContext), IFieldDeleteObservationContext<TTemplate>
{
    public TTemplate Entity { get; } = entity;
    public string FieldName { get; } = fieldName;
}

internal sealed class CollectionChangeObservationContext<TTemplate, TElement>(
    EntityActionContext actionContext, TTemplate entity, string fieldName, CollectionChangeKind kind, TElement value)
    : DelegatingActionContext(actionContext), ICollectionChangeObservationContext<TTemplate, TElement>
{
    public TTemplate Entity { get; } = entity;
    public string FieldName { get; } = fieldName;
    public CollectionChangeKind Kind { get; } = kind;
    public TElement Value { get; } = value;
}
