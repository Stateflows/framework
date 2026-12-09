using System;

namespace Stateflows.Entities.Attributes;

/// <summary>Marks a synchronous, parameterized entity method as a query.</summary>
/// <remarks>The method must have a default implementation, exactly one non-byref parameter and a non-void, non-task result.
/// The concrete parameter type must implement exactly one IQuery&lt;TResult&gt; matching the method's return type.
/// Queries are identified by their parameter type and must not modify entity fields.</remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class QueryAttribute : Attribute, IEntityOperationAttribute;
