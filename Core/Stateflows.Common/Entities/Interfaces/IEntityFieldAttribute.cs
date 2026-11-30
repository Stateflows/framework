namespace Stateflows.Entities;

/// <summary>Identifies attributes that declare entity fields.</summary>
public interface IEntityFieldAttribute;

/// <summary>Identifies scalar field attributes with delete access.</summary>
public interface IScalarEntityFieldAttribute : IEntityFieldAttribute
{
    /// <summary>Whether callers may replace this field.</summary>
    bool CanSet { get; }
    /// <summary>Whether callers may clear this field.</summary>
    bool CanDelete { get; }
}

/// <summary>Identifies attributes declaring structured entity fields.</summary>
public interface IStructuredEntityFieldAttribute : IEntityFieldAttribute;

/// <summary>Identifies attributes declaring collection entity fields.</summary>
public interface ICollectionEntityFieldAttribute : IEntityFieldAttribute;

/// <summary>Identifies attributes that declare entity-level operations.</summary>
public interface IEntityOperationAttribute;
