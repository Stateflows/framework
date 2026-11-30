using System;
using System.Linq.Expressions;
using System.Reflection;
using Stateflows.Common.Utilities;
using Stateflows.Entities.Attributes;

namespace Stateflows.Entities.Registration.Builders;

internal sealed class StructuredFieldBuilder<TStructured>(StructuredValueSchema schema, PropertyInfo property) : IStructuredFieldBuilder<TStructured>
    where TStructured : class
{
    internal FieldAccess Access { get; private set; }

    public IStructuredFieldBuilder<TStructured> SetAccess(FieldAccess fieldAccess)
    {
        if (fieldAccess.HasFlag(FieldAccess.Set) && property.SetMethod == null)
            throw new InvalidOperationException($"Structured field '{property.Name}' must be writable to allow Set access.");
        if (fieldAccess.HasFlag(FieldAccess.Delete))
            EntityFieldSchema.ValidateDeletableProperty(property);
        Access = fieldAccess;
        return this;
    }

    public IStructuredFieldBuilder<TStructured> AddField<TField>(Expression<Func<TStructured, TField>> fieldSelector,
        Action<IStructuredValueFieldBuilder>? buildAction = null)
    {
        var property = GetProperty(fieldSelector);
        if (EntityFieldSchema.IsCollection(property.PropertyType))
            throw new InvalidOperationException($"Collection field '{property.Name}' must be registered with AddCollectionField.");
        if (property.PropertyType.IsInterface && !typeof(System.Collections.IEnumerable).IsAssignableFrom(property.PropertyType))
            throw new InvalidOperationException($"Structured field '{property.Name}' must be registered with AddStructuredField.");
        if (property.SetMethod == null && !DefaultInterfaceImplementationInvoker.HasDefaultImplementation(property.GetMethod!))
            throw new InvalidOperationException($"Field '{property.Name}' must declare a setter or a default getter.");
        EntityFieldSchema.Validate(property.PropertyType, $"{typeof(TStructured).FullName}.{property.Name}");
        Add(property, null);
        var field = new StructuredValueFieldBuilder(property);
        buildAction?.Invoke(field);
        schema.Access[property.Name] = (int)field.Access;
        return this;
    }

    public IStructuredFieldBuilder<TStructured> AddCollectionField<TField>(Expression<Func<TStructured, TField>> fieldSelector,
        Action<ICollectionFieldBuilder>? buildAction = null)
    {
        var property = GetProperty(fieldSelector);
        EntityFieldSchema.ValidateCollectionProperty(property, typeof(TStructured).FullName ?? typeof(TStructured).Name);
        EntityFieldSchema.Validate(property.PropertyType, $"{typeof(TStructured).FullName}.{property.Name}");
        Add(property, null);
        var field = new CollectionFieldBuilder();
        buildAction?.Invoke(field);
        schema.Access[property.Name] = (int)field.Access;
        return this;
    }

    internal sealed class StructuredValueFieldBuilder(PropertyInfo property) : IStructuredValueFieldBuilder
    {
        internal FieldAccess Access { get; private set; }

        public IStructuredValueFieldBuilder SetAccess(FieldAccess fieldAccess)
        {
            if (fieldAccess.HasFlag(FieldAccess.Delete))
                EntityFieldSchema.ValidateDeletableProperty(property);
            Access = fieldAccess;
            return this;
        }

    }

    public IStructuredFieldBuilder<TStructured> AddStructuredField<TField>(
        Expression<Func<TStructured, TField>> fieldSelector, Action<IStructuredFieldBuilder<TField>> buildAction)
        where TField : class
    {
        var property = GetProperty(fieldSelector);
        EntityFieldSchema.ValidateStructuredProperty(property, typeof(TStructured).FullName ?? typeof(TStructured).Name);
        EntityFieldSchema.Validate(property.PropertyType, $"{typeof(TStructured).FullName}.{property.Name}");
        EntityValue.RegisterStructuredType(typeof(TField));
        ArgumentNullException.ThrowIfNull(buildAction);
        var child = new StructuredValueSchema();
        var builder = new StructuredFieldBuilder<TField>(child, property);
        buildAction(builder);
        Add(property, child);
        schema.Access[property.Name] = (int)builder.Access;
        return this;
    }

    private void Add(PropertyInfo property, StructuredValueSchema? child)
    {
        if (!schema.Fields.TryAdd(property.Name, child))
            throw new InvalidOperationException($"Field '{property.Name}' is already registered on structured field '{typeof(TStructured).FullName}'.");
    }

    private static PropertyInfo GetProperty<TField>(Expression<Func<TStructured, TField>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        if (selector.Body is not MemberExpression { Member: PropertyInfo property, Expression: ParameterExpression } ||
            property.GetMethod == null || property.GetIndexParameters().Length != 0)
            throw new ArgumentException("Field selector must be a direct non-indexed property.", nameof(selector));
        return property;
    }
}
