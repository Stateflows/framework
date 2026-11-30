using System;
using System.Collections.Generic;
using Stateflows.Entities.Attributes;

namespace Stateflows.Entities;

/// <summary>Describes a structured value's registered fields, or a reference to an ancestor definition.</summary>
/// <param name="Id">The identifier of this occurrence in the definition graph.</param>
/// <param name="ValueType">The structured interface type.</param>
/// <param name="Fields">The registered children, empty for a reference.</param>
/// <param name="ReferenceId">The ancestor identifier for a recursive reference, otherwise null.</param>
public sealed record StructuredFieldDefinition(
    string Id, Type ValueType, IReadOnlyList<StructuredChildFieldDefinition> Fields, string? ReferenceId);

/// <summary>Describes a child field within a structured value.</summary>
/// <param name="Name">The registered child name.</param>
/// <param name="ValueType">The declared child type.</param>
/// <param name="Access">Scalar or structured access, or none for collection children.</param>
/// <param name="CollectionAccess">Collection access, or none for other children.</param>
/// <param name="IsComputed">Whether the scalar child has a computed getter.</param>
/// <param name="HasDefaultValue">Whether a default was explicitly declared.</param>
/// <param name="DefaultValue">The declared default when present.</param>
/// <param name="Structured">The structured child definition, when applicable.</param>
/// <param name="Collection">The collection child definition, when applicable.</param>
public sealed record StructuredChildFieldDefinition(
    string Name, Type ValueType, FieldAccess Access, CollectionFieldAccess CollectionAccess,
    bool IsComputed, bool HasDefaultValue, object? DefaultValue,
    StructuredFieldDefinition? Structured, CollectionFieldDefinition? Collection);

/// <summary>Describes a list or dictionary field and its element shape.</summary>
/// <param name="CollectionType">The declared collection type.</param>
/// <param name="KeyType">The dictionary key type, or null for a list.</param>
/// <param name="ElementType">The list element or dictionary value type.</param>
/// <param name="StructuredElement">The structured element definition, when applicable.</param>
/// <param name="CollectionElement">The nested collection definition, when applicable.</param>
public sealed record CollectionFieldDefinition(
    Type CollectionType, Type? KeyType, Type ElementType,
    StructuredFieldDefinition? StructuredElement, CollectionFieldDefinition? CollectionElement);
