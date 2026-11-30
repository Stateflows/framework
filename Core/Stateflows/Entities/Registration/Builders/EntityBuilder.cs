using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Utilities;
using Stateflows.Entities.Attributes;
using Stateflows.Payloads;
using Stateflows.Entities.Engine;
using Stateflows.Entities.Enums;
using Stateflows.Entities.Models;
using Stateflows.Entities.Registration.Interfaces;

namespace Stateflows.Entities.Registration.Builders
{
    internal class EntityBuilder<TTemplate>(EntityRegistration registration) : IEntityBuilder<TTemplate>
        where TTemplate : class
    {
        public EntityRegistration Registration { get; } = registration;

        public IEntityBuilder<TTemplate> AddDefaultInitializer(DefaultInitializerAction<TTemplate> action)
        {
            // Registration.Model.DefaultInitializer.Add(action);
            Registration.Model.DefaultInitializerInvoke.Add(values =>
            {
                var (_, entity) = EntityProxy<TTemplate>.Create(values, Registration.Model);
                action(new DefaultEntityInitializationContext<TTemplate>(entity));
            });
            
            return this;
        }

        public IEntityBuilder<TTemplate> AddInitializer<TInitializationEvent>(InitializerAction<TTemplate, TInitializationEvent> action)
        {
            RejectPayloadType<TInitializationEvent>("initializer", "AddPayloadInitializer(eventNames, action)");
            return SetInitializer(MappedEventNames<TInitializationEvent>("initializer"), Event.GetName(typeof(TInitializationEvent)), action);
        }

        public IEntityBuilder<TTemplate> AddPayloadInitializer(IReadOnlyList<string> eventNames, InitializerAction<TTemplate, Payload> action)
        {
            eventNames = PayloadNameSet.Validate(eventNames, nameof(eventNames));
            return SetInitializer(eventNames, PayloadNameSet.Key(eventNames), action);
        }

        private IEntityBuilder<TTemplate> SetInitializer<TInitializationEvent>(IEnumerable<string> eventNames, string key,
            InitializerAction<TTemplate, TInitializationEvent> action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            var names = eventNames.ToArray();
            RejectQueryEventConflicts(names, "initializer");
            var model = new InitializerModel
            {
                InitializationEventType = typeof(TInitializationEvent),
                Key = key,
                InitializerAction = action,
                Invoke = (values, eventObj) =>
                {
                    var (_, entity) = EntityProxy<TTemplate>.Create(values, Registration.Model);
                    action(new EntityInitializationContext<TTemplate, TInitializationEvent>(
                        entity,
                        ConvertEvent<TInitializationEvent>(eventObj)
                    ));
                }
            };
            foreach (var eventName in names)
                Registration.Model.Initializers[eventName] = model;

            return this;
        }

        private IEnumerable<string> MappedEventNames<TEvent>(string kind)
        {
            var types = Registration.StateflowsBuilder.TypeMapper.GetMappedTypes(typeof(TEvent)).ToArray();
            var query = types.Prepend(typeof(TEvent))
                .FirstOrDefault(type => QueryContract.ResultTypes(type).Length != 0);
            if (query != null)
                throw new InvalidOperationException($"Query type '{query.FullName}' cannot be used as an entity {kind}.");
            return types.Select(Event.GetName).Distinct().ToArray();
        }

        private void RejectPayloadType<TEvent>(string kind, string alternative)
        {
            if (PayloadNameSet.IsPayloadType(typeof(TEvent)))
                throw new InvalidOperationException(
                    $"Entity '{Registration.Name}': a payload {kind} must declare its event names; use {alternative}.");
        }

        private static TEvent ConvertEvent<TEvent>(object eventObj)
            => eventObj is TEvent typed
                ? typed
                : ImplicitConverter.TryConvert<TEvent>(eventObj, out var converted)
                    ? converted
                    : throw new InvalidOperationException(
                        $"Event of type '{eventObj?.GetType().FullName}' cannot be converted to '{typeof(TEvent).FullName}'.");

        public IEntityBuilder<TTemplate> AddField<TField>(Expression<Func<TTemplate, TField>> fieldSelector, FieldBuildAction<TTemplate, TField> buildAction = null)
            => AddFieldCore(fieldSelector, buildAction, special: false);

        private IEntityBuilder<TTemplate> AddFieldCore<TField>(Expression<Func<TTemplate, TField>> fieldSelector, FieldBuildAction<TTemplate, TField> buildAction, bool special)
        {
            if (fieldSelector.Body is not MemberExpression memberExpression)
                throw new ArgumentException("Field selector must be a simple member access expression (e.g. t => t.MyField)", nameof(fieldSelector));

            var fieldName = memberExpression.Member.Name;
            if (EntityFieldSchema.IsCollection(typeof(TField)) && !special)
                throw new InvalidOperationException($"Collection field '{fieldName}' must be registered with AddCollectionField.");
            if (typeof(TField).IsInterface && !typeof(System.Collections.IEnumerable).IsAssignableFrom(typeof(TField)) && !special)
                throw new InvalidOperationException($"Structured field '{fieldName}' must be registered with AddStructuredField.");
            EntityFieldSchema.Validate(typeof(TField), $"{Registration.Model.TemplateType.FullName}.{fieldName}");
            if (EntityValue.IsFieldInterface(typeof(TField)) && memberExpression.Member is System.Reflection.PropertyInfo property)
                EntityFieldSchema.ValidateStructuredProperty(property, Registration.Model.TemplateType.FullName ?? Registration.Model.TemplateType.Name);

            if (Registration.Model.Fields.ContainsKey(fieldName))
                throw new InvalidOperationException($"Field '{fieldName}' is already registered in entity '{Registration.Name}'");

            var fieldModel = new FieldModel<TTemplate, TField>(Registration.Model, fieldName, FieldAccess.None, memberExpression.Member);
            
            Registration.Model.Fields.Add(fieldName, fieldModel);
            
            buildAction?.Invoke(new FieldBuilder<TTemplate, TField>(fieldModel));
            
            return this;
        }

        public IEntityBuilder<TTemplate> AddStructuredField<TField>(
            Expression<Func<TTemplate, TField>> fieldSelector, Action<IStructuredFieldBuilder<TField>> buildAction)
            where TField : class
        {
            ArgumentNullException.ThrowIfNull(fieldSelector);
            ArgumentNullException.ThrowIfNull(buildAction);
            if (fieldSelector.Body is not MemberExpression { Member: System.Reflection.PropertyInfo property, Expression: ParameterExpression })
                throw new ArgumentException("Field selector must be a direct property.", nameof(fieldSelector));
            EntityFieldSchema.ValidateStructuredProperty(property, typeof(TTemplate).FullName ?? typeof(TTemplate).Name);
            EntityValue.RegisterStructuredType(typeof(TField));
            var schema = new StructuredValueSchema();
            var builder = new StructuredFieldBuilder<TField>(schema, property);
            buildAction(builder);
            AddFieldCore(fieldSelector, null, special: true);
            var model = Registration.Model.Fields[property.Name];
            model.StructuredSchema = schema;
            model.Access = builder.Access;
            return this;
        }

        internal void AddAttributedStructuredField<TField>(Expression<Func<TTemplate, TField>> selector)
            => AddFieldCore(selector, null, special: true);

        public IEntityBuilder<TTemplate> AddCollectionField<TField>(Expression<Func<TTemplate, TField>> selector,
            Action<ICollectionFieldBuilder>? buildAction = null)
        {
            ArgumentNullException.ThrowIfNull(selector);
            if (selector.Body is not MemberExpression { Member: System.Reflection.PropertyInfo property, Expression: ParameterExpression })
                throw new ArgumentException("Field selector must be a direct property.", nameof(selector));
            EntityFieldSchema.ValidateCollectionProperty(property, typeof(TTemplate).FullName ?? typeof(TTemplate).Name);
            var builder = new CollectionFieldBuilder();
            buildAction?.Invoke(builder);
            AddFieldCore(selector, null, special: true);
            Registration.Model.Fields[property.Name].CollectionAccess = builder.Access;
            return this;
        }

        public IEntityBuilder<TTemplate> AddMutation<TMutationEvent>(MutationAction<TTemplate, TMutationEvent> mutationAction)
        {
            RejectPayloadType<TMutationEvent>("mutation", "AddPayloadMutation(eventNames, mutationAction)");
            return SetMutation(MappedEventNames<TMutationEvent>("mutation"), Event.GetName(typeof(TMutationEvent)), mutationAction);
        }

        public IEntityBuilder<TTemplate> AddPayloadMutation(IReadOnlyList<string> eventNames, MutationAction<TTemplate, Payload> mutationAction)
        {
            eventNames = PayloadNameSet.Validate(eventNames, nameof(eventNames));
            return SetMutation(eventNames, PayloadNameSet.Key(eventNames), mutationAction);
        }

        private IEntityBuilder<TTemplate> SetMutation<TMutationEvent>(IEnumerable<string> eventNames, string key,
            MutationAction<TTemplate, TMutationEvent> mutationAction)
        {
            if (mutationAction == null) throw new ArgumentNullException(nameof(mutationAction));
            var names = eventNames.ToArray();
            RejectQueryEventConflicts(names, "mutation");
            var model = new MutationModel
            {
                MutationType = typeof(TMutationEvent),
                Key = key,
                MutationAction = mutationAction,
                InvokeAsync = async (values, behaviorContext, inspection, eventObj) =>
                {
                    var oldValues = EntityFieldSnapshots.Capture(Registration.Model, values);

                    var (_, entity) = EntityProxy<TTemplate>.Create(values, Registration.Model);
                    var mutationEvent = ConvertEvent<TMutationEvent>(eventObj);
                    await inspection.MutationAsync(entity, mutationEvent, () =>
                    {
                        mutationAction(new MutationContext<TTemplate, TMutationEvent>(entity, mutationEvent));
                        return Task.CompletedTask;
                    });

                    var newValues = EntityFieldSnapshots.Capture(Registration.Model, values);
                    var changedFieldNames = EntityFieldSnapshots.Changed(oldValues, newValues);
                    if (changedFieldNames.Count != 0)
                    {
                        var allChangedFields = await EntityContextValues.StabilizeComputedFieldsAsync(Registration.Model, values, inspection, changedFieldNames);
                        await EntityContextValues.RefreshDependentProjectionsAsync(Registration.Model, values, behaviorContext, inspection, allChangedFields);
                    }
                }
            };
            foreach (var eventName in names)
                Registration.Model.Mutations[eventName] = model;

            return this;
        }

        public IEntityBuilder<TTemplate> AddProjection<TProjectionTemplate>(ProjectionAction<TTemplate, TProjectionTemplate> projectionAction, PublishScope publishScope = PublishScope.None)
        {
            Registration.Model.Projections[typeof(TProjectionTemplate)] = new ProjectionModel
            {
                ProjectionType = typeof(TProjectionTemplate),
                ProjectionAction = projectionAction,
                CreateResponse = value => value is EntityValueProxy
                    ? ((TProjectionTemplate)value).ToEventHolder()
                    : value.ToTypedEventHolder(),
                InvokeAsync = async (values, inspection) =>
                {
                    var (proxy, entity) = EntityProxy<TTemplate>.Create(values, Registration.Model, readOnly: true);
                    var observedEntity = inspection.HasOperationContexts
                        ? EntityProxy<TTemplate>.Create(values, Registration.Model).Item2
                        : entity;
                    var projection = await inspection.ProjectionAsync(
                        observedEntity, publishScope, () => Task.FromResult(
                            EntityReadOnlyExecution.Run(Registration.Model, values, () => projectionAction(entity))));
                    EntityContextValues.SetProjectionDependencies(values, typeof(TProjectionTemplate), proxy.ReadFields);
                    EntityContextValues.SetProjectionValue(values, typeof(TProjectionTemplate), projection);
                    return projection;
                },
                PublishScope = publishScope
            };
            
            return this;
        }

        public IEntityBuilder<TTemplate> AddQuery<TQuery, TResult>(QueryAction<TTemplate, TQuery, TResult> queryAction)
            where TQuery : IQuery<TResult>
        {
            if (queryAction == null) throw new ArgumentNullException(nameof(queryAction));
            QueryContract.Validate(typeof(TQuery), typeof(TResult));
            if (typeof(TQuery).IsInterface || typeof(TQuery).IsAbstract)
                throw new InvalidOperationException($"Query type '{typeof(TQuery).FullName}' must be concrete for exact-type routing.");
            if (typeof(Task).IsAssignableFrom(typeof(TResult)) || typeof(TResult) == typeof(ValueTask) ||
                (typeof(TResult).IsGenericType && typeof(TResult).GetGenericTypeDefinition() == typeof(ValueTask<>)) ||
                queryAction.Method.IsDefined(typeof(AsyncStateMachineAttribute), false))
                throw new InvalidOperationException("Query handlers must be synchronous.");
            var key = typeof(TQuery);
            if (Registration.Model.Queries.ContainsKey(key))
                throw new InvalidOperationException($"Query type '{typeof(TQuery).FullName}' is already registered in entity '{Registration.Name}'.");
            var eventName = Event.GetName(key);
            if (Registration.Model.Initializers.ContainsKey(eventName) || Registration.Model.Mutations.ContainsKey(eventName))
                throw new InvalidOperationException($"Query type '{key.FullName}' conflicts with an initializer or mutation event in entity '{Registration.Name}'.");

            Registration.Model.Queries.Add(key, new QueryModel
            {
                ResultType = typeof(TResult),
                InvokeAsync = async (values, inspection, request) =>
                {
                    var (_, entity) = EntityProxy<TTemplate>.Create(values, Registration.Model, readOnly: true);
                    var query = (TQuery)request;
                    var result = await inspection.QueryAsync(entity, query, () => Task.FromResult(
                        EntityReadOnlyExecution.Run(Registration.Model, values, () => queryAction(entity, query))));
                    return result.ToEventHolder();
                }
            });
            return this;
        }

        private void RejectQueryEventConflicts(IEnumerable<string> eventNames, string operation)
        {
            var names = eventNames.ToHashSet(StringComparer.Ordinal);
            var query = Registration.Model.Queries.Keys.FirstOrDefault(type => names.Contains(Event.GetName(type)));
            if (query != null)
                throw new InvalidOperationException($"Entity {operation} conflicts with query type '{query.FullName}' in entity '{Registration.Name}'.");
        }

        public IEntityBuilder<TTemplate> SetResourceName(string resourceName)
        {
            Registration.Model.ResourceName = resourceName;
            var entityClass = new EntityClass(Registration.Name);
            
            if (Registration.StateflowsBuilder.ResourceNames.TryGetValue(resourceName ?? string.Empty, out var existingResourceName))
            {
                Registration.StateflowsBuilder.ResourcesByBehaviorClass[entityClass] = existingResourceName;
            }
            else
            {
                throw new InvalidOperationException($"Resource group {resourceName ?? string.Empty} does not exist");
            }

            return this;
        }

        public IEntityBuilder<TTemplate> AddObserver(EntityObserverFactoryAsync observerFactoryAsync)
        {
            Registration.ObserverFactories.Add(observerFactoryAsync);

            return this;
        }

        public IEntityBuilder<TTemplate> AddObserver<TObserver>()
            where TObserver : class, IEntityObserver
            => AddObserver(async (serviceProvider, context) =>
                await EntitiesRegister.CreateModelElementInstanceAsync<TObserver>(serviceProvider, context, "observer")
            );

        public IEntityBuilder<TTemplate> AddExceptionHandler(EntityExceptionHandlerFactoryAsync exceptionHandlerFactoryAsync)
        {
            Registration.ExceptionHandlerFactories.Add(exceptionHandlerFactoryAsync);

            return this;
        }

        public IEntityBuilder<TTemplate> AddExceptionHandler<THandler>()
            where THandler : class, IEntityExceptionHandler
            => AddExceptionHandler(async (serviceProvider, context) =>
                await EntitiesRegister.CreateModelElementInstanceAsync<THandler>(serviceProvider, context, "exception handler")
            );

        public IEntityBuilder<TTemplate> AddInterceptor(EntityInterceptorFactoryAsync interceptorFactoryAsync)
        {
            Registration.InterceptorFactories.Add(interceptorFactoryAsync);

            return this;
        }

        public IEntityBuilder<TTemplate> AddInterceptor<TInterceptor>()
            where TInterceptor : class, IBehaviorInterceptor
            => AddInterceptor(async (serviceProvider, context) =>
                await EntitiesRegister.CreateModelElementInstanceAsync<TInterceptor>(serviceProvider, context, "interceptor")
            );
    }
}
