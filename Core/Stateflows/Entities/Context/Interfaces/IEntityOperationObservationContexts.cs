using Stateflows.Common;

namespace Stateflows.Entities;

/// <summary>Describes a parameterized query being evaluated.</summary>
public interface IQueryObservationContext<out TTemplate, out TQuery> : IBehaviorActionContext
{
    /// <summary>The entity being queried; observers must not mutate it.</summary>
    TTemplate Entity { get; }
    /// <summary>The caller-supplied query parameter.</summary>
    TQuery Query { get; }
}

/// <summary>Describes a direct deletion of a nullable scalar field.</summary>
public interface IFieldDeleteObservationContext<out TTemplate> : IBehaviorActionContext
{
    /// <summary>The entity being changed; observers must not mutate it.</summary>
    TTemplate Entity { get; }
    /// <summary>The complete field path.</summary>
    string FieldName { get; }
}

/// <summary>The kind of direct collection element change.</summary>
public enum CollectionChangeKind
{
    /// <summary>A new element is inserted.</summary>
    Insert,
    /// <summary>An existing element is replaced.</summary>
    Update,
    /// <summary>An existing element is removed.</summary>
    Delete
}

/// <summary>Describes a direct collection element change.</summary>
public interface ICollectionChangeObservationContext<out TTemplate, out TElement> : IBehaviorActionContext
{
    /// <summary>The entity being changed; observers must not mutate it.</summary>
    TTemplate Entity { get; }
    /// <summary>The complete element path.</summary>
    string FieldName { get; }
    /// <summary>The operation being performed.</summary>
    CollectionChangeKind Kind { get; }
    /// <summary>The requested value for insert or update; not meaningful for deletion.</summary>
    TElement Value { get; }
}
