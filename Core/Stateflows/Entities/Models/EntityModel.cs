using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Stateflows.Common.Context.Classes;
using Stateflows.Common;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Engine;
using Stateflows.Entities.Enums;
using Stateflows.Entities.Registration.Interfaces;

namespace Stateflows.Entities.Models
{
    internal abstract class EntityModel
    {
        public string? ResourceName = null;
        
        public abstract Type TemplateType { get; }
        
        public Dictionary<string, FieldModel> Fields { get; } = [];

        /// <summary>Mutation handlers keyed by effective event name (CLR event name, mapped event name or payload name).</summary>
        public Dictionary<string, MutationModel> Mutations { get; } = new(StringComparer.Ordinal);

        public List<Action<Dictionary<string, object>>> DefaultInitializerInvoke { get; set; } = [];

        /// <summary>Initializers keyed by effective event name (CLR event name, mapped event name or payload name).</summary>
        public Dictionary<string, InitializerModel> Initializers { get; } = new(StringComparer.Ordinal);

        public Dictionary<Type, ProjectionModel> Projections { get; } = [];

        public Dictionary<Type, QueryModel> Queries { get; } = [];
    }

    internal class EntityModel<TTemplate> : EntityModel
    {
        public override Type TemplateType => typeof(TTemplate);
    }

    internal abstract class FieldModel(EntityModel entityModel, string name, FieldAccess access)
    {
        protected readonly EntityModel EntityModel = entityModel;

        public string Name => name;

        public bool HasDefaultValue { get; set; }

        public object? DefaultValue { get; set; }
        
        public abstract bool IsComputed { get; }

        public abstract Task ComputeAsync(Dictionary<string, object> values, EntityInspection inspection);

        public abstract Task ObserveSetAsync(Dictionary<string, object> values, object? value, EntityInspection inspection, Func<Task> next);

        public abstract Task ObservePathSetAsync(Dictionary<string, object> values, string path, Type valueType, object? value, EntityInspection inspection, Func<Task> next);
        public abstract Task ObserveDeleteAsync(Dictionary<string, object> values, string path, EntityInspection inspection, Func<Task> next);
        public abstract Task ObserveCollectionChangeAsync(Dictionary<string, object> values, string path, Type elementType, object? value,
            CollectionChangeKind kind, EntityInspection inspection, Func<Task> next);

        public abstract Type ValueType { get; }
        public abstract MemberInfo Member { get; }

        public StructuredValueSchema? StructuredSchema { get; set; }

        public abstract Task<EventValidation> ValidateAsync(object? value, Dictionary<string, object> values, IServiceProvider services);
        
        public FieldAccess Access { get; set; } = access;
        public CollectionFieldAccess CollectionAccess { get; set; }
    }

    internal class FieldModel<TTemplate, TField>(EntityModel entityModel, string name, FieldAccess access, MemberInfo member) : FieldModel(entityModel, name, access)
        where TTemplate : class
    {
        public FieldComputation<TTemplate, TField>? Computation { get; set; }

        public override Type ValueType => typeof(TField);
        public override MemberInfo Member => member;

        public override Task<EventValidation> ValidateAsync(object? value, Dictionary<string, object> values, IServiceProvider services)
            => FieldValidation.ValidateAsync((TField)value!, member, EntityProxy<TTemplate>.Create(values, EntityModel).Item2, services);

        public override bool IsComputed => Computation != null;

        public override Task ObserveSetAsync(Dictionary<string, object> values, object? value, EntityInspection inspection, Func<Task> next)
            => inspection.HasObservers
                ? inspection.FieldSetAsync(EntityProxy<TTemplate>.Create(values, EntityModel).Item2, Name, (TField)value!, next)
                : next();

        public override Task ObservePathSetAsync(Dictionary<string, object> values, string path, Type valueType, object? value, EntityInspection inspection, Func<Task> next)
            => inspection.HasObservers
                ? (Task)typeof(FieldModel<TTemplate, TField>).GetMethod(nameof(ObservePathSetCore), BindingFlags.Instance | BindingFlags.NonPublic)!
                    .MakeGenericMethod(valueType).Invoke(this, [values, path, value, inspection, next])!
                : next();

        private Task ObservePathSetCore<TValue>(Dictionary<string, object> values, string path, object? value, EntityInspection inspection, Func<Task> next)
            => inspection.FieldSetAsync(EntityProxy<TTemplate>.Create(values, EntityModel).Item2, path, (TValue)value!, next);

        public override Task ObserveDeleteAsync(Dictionary<string, object> values, string path, EntityInspection inspection, Func<Task> next)
            => inspection.HasObservers
                ? inspection.FieldDeleteAsync(EntityProxy<TTemplate>.Create(values, EntityModel).Item2, path, next)
                : next();

        public override Task ObserveCollectionChangeAsync(Dictionary<string, object> values, string path, Type elementType,
            object? value, CollectionChangeKind kind, EntityInspection inspection, Func<Task> next)
            => inspection.HasObservers
                ? (Task)typeof(FieldModel<TTemplate, TField>).GetMethod(nameof(ObserveCollectionChangeCore), BindingFlags.Instance | BindingFlags.NonPublic)!
                    .MakeGenericMethod(elementType).Invoke(this, [values, path, value, kind, inspection, next])!
                : next();

        private Task ObserveCollectionChangeCore<TElement>(Dictionary<string, object> values, string path, object? value,
            CollectionChangeKind kind, EntityInspection inspection, Func<Task> next)
            => inspection.CollectionChangeAsync(EntityProxy<TTemplate>.Create(values, EntityModel).Item2, path, kind,
                value == null ? default! : (TElement)value, next);

        public override async Task ComputeAsync(Dictionary<string, object> values, EntityInspection inspection)
        {
            if (Computation == null)
            {
                return;
            }

            var (proxy, entity) = EntityProxy<TTemplate>.Create(values, EntityModel);
            var observedEntity = inspection.HasOperationContexts
                ? EntityProxy<TTemplate>.Create(values, EntityModel).Item2
                : entity;
            var result = await inspection.ComputedFieldAsync<TTemplate, TField>(
                observedEntity, Name, () => Task.FromResult(Computation(entity)));
            values[Name.GetFieldKey()] = result;
            EntityContextValues.SetFieldDependencies(values, Name, proxy.ReadFields.Where(fieldName => fieldName != Name));
        }
    }

    internal class MutationModel
    {
        public Type MutationType { get; set; }

        public string Key { get; set; }

        public Delegate MutationAction { get; set; }
        
        public Func<Dictionary<string, object>, BehaviorContext, EntityInspection, object, Task> InvokeAsync { get; set; }
    }

    internal class InitializerModel
    {
        public Type InitializationEventType { get; set; }

        public string Key { get; set; }

        public Delegate InitializerAction { get; set; }

        public Action<Dictionary<string, object>, object> Invoke { get; set; }
    }

    internal class ProjectionModel
    {
        public Type ProjectionType { get; set; }

        public Delegate ProjectionAction { get; set; }

        public Func<Dictionary<string, object>, EntityInspection, Task<object>> InvokeAsync { get; set; }

        public Func<object, EventHolder> CreateResponse { get; set; }

        public PublishScope PublishScope { get; set; } = PublishScope.None;
    }

    internal class QueryModel
    {
        public Type ResultType { get; set; }
        public Func<Dictionary<string, object>, EntityInspection, object, Task<EventHolder>> InvokeAsync { get; set; }
    }
}
