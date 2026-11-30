using System;

namespace Stateflows.Entities.Attributes;

/// <summary>Defines caller access to a collection and its elements.</summary>
[Flags]
public enum CollectionFieldAccess
{
    /// <summary>No direct access.</summary>
    None = 0,
    /// <summary>Read the collection or an element.</summary>
    Get = 1,
    /// <summary>Add a new element.</summary>
    Insert = 2,
    /// <summary>Replace an existing element.</summary>
    Update = 4,
    /// <summary>Remove an existing element.</summary>
    Delete = 8
}

/// <summary>Declares a getter-only list or dictionary field.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class CollectionFieldAttribute(CollectionFieldAccess access = CollectionFieldAccess.None) : Attribute, ICollectionEntityFieldAttribute
{
    /// <summary>Gets the collection access flags.</summary>
    public CollectionFieldAccess Access { get; init; } = access;
}
