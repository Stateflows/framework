using System;

namespace Stateflows.Entities.Attributes;

/// <summary>Declares a structured entity field whose child fields may be accessed individually.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class StructuredFieldAttribute(FieldAccess fieldAccess = FieldAccess.None)
    : FieldAttribute(fieldAccess), IStructuredEntityFieldAttribute;
