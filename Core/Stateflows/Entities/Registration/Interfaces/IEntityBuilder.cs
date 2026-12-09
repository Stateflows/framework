using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Linq.Expressions;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Enums;
using Stateflows.Entities.Registration.Interfaces;
using Stateflows.Common;

namespace Stateflows.Entities
{
    /// <summary>Configures initialization, fields, mutations, projections, and execution hooks for an entity type.</summary>
    /// <typeparam name="TTemplate">The entity template whose fields and values are exposed to operations.</typeparam>
    /// <remarks>See the <see href="https://github.com/Stateflows/framework/wiki/5.7.1.-Fields">entity fields</see>,
    /// <see href="https://github.com/Stateflows/framework/wiki/5.7.2.-Mutations">mutations</see>, and
    /// <see href="https://github.com/Stateflows/framework/wiki/5.7.3.-Projections">projections</see> guides.</remarks>
    public interface IEntityBuilder<TTemplate>
    {
        /// <summary>Registers initialization to run when a default entity instance is created.</summary>
        /// <param name="action">Initialization callback receiving the newly created entity.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddDefaultInitializer(DefaultInitializerAction<TTemplate> action);

        /// <summary>Registers initialization to run when an entity is initialized by an event.</summary>
        /// <typeparam name="TInitializationEvent">The event that triggers this initializer.</typeparam>
        /// <param name="action">Callback that initializes the entity using the event payload.</param>
        /// <returns>This builder for fluent configuration.</returns>
        /// <remarks><typeparamref name="TInitializationEvent"/> may be an <c>ITypeMapper</c> type (OneOf, UnionTypes); the initializer then runs for every mapped type.
        /// <see cref="Payload"/> is rejected; use <see cref="AddPayloadInitializer(IReadOnlyList{string}, InitializerAction{TTemplate, Payload})"/>.</remarks>
        IEntityBuilder<TTemplate> AddInitializer<TInitializationEvent>(InitializerAction<TTemplate, TInitializationEvent> action);

        /// <summary>Registers initialization to run when an entity is initialized by a payload event with one of the given names.</summary>
        /// <param name="eventNames">Payload event names that trigger this initializer.</param>
        /// <param name="action">Callback that initializes the entity using the received <see cref="Payload"/>.</param>
        /// <returns>This builder for fluent configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.6.-Payloads" />
        IEntityBuilder<TTemplate> AddPayloadInitializer(IReadOnlyList<string> eventNames, InitializerAction<TTemplate, Payload> action);

        /// <summary>Registers an entity field and optionally configures its access, default, or computation.</summary>
        /// <typeparam name="TField">The field's value type.</typeparam>
        /// <param name="fieldSelector">A direct member selector identifying a field on the template.</param>
        /// <param name="buildAction">Optional callback for configuring field access, default value, or computation.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddField<TField>(Expression<Func<TTemplate, TField>> fieldSelector, FieldBuildAction<TTemplate, TField> buildAction = null);

        /// <summary>Registers a getter-only list or dictionary field.</summary>
        /// <typeparam name="TField">Value type of the selected field.</typeparam>
        /// <param name="fieldSelector">Direct member selector identifying the field on the containing entity or
        /// structured value.</param>
        /// <param name="buildAction">Optional callback configuring caller access to the selected field.</param>
        /// <returns>The current builder for continued configuration.</returns>
        IEntityBuilder<TTemplate> AddCollectionField<TField>(Expression<Func<TTemplate, TField>> fieldSelector,
            Action<ICollectionFieldBuilder>? buildAction = null);

        /// <summary>Registers a structured field and configures its access and child fields.</summary>
        /// <typeparam name="TField">The structured field interface.</typeparam>
        /// <param name="fieldSelector">A direct selector for the structured field.</param>
        /// <param name="buildAction">Configures the fields exposed by the structured value.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddStructuredField<TField>(
            Expression<Func<TTemplate, TField>> fieldSelector, Action<IStructuredFieldBuilder<TField>> buildAction)
            where TField : class;

        /// <summary>Registers a mutation event and the operation that changes entity state.</summary>
        /// <typeparam name="TMutationEvent">The event handled by the mutation.</typeparam>
        /// <param name="mutationAction">The mutation operation.</param>
        /// <returns>This builder for fluent configuration.</returns>
        /// <remarks><typeparamref name="TMutationEvent"/> may be an <c>ITypeMapper</c> type (OneOf, UnionTypes); the mutation then handles every mapped type.
        /// <see cref="Payload"/> is rejected; use <see cref="AddPayloadMutation(IReadOnlyList{string}, MutationAction{TTemplate, Payload})"/>.</remarks>
        IEntityBuilder<TTemplate> AddMutation<TMutationEvent>(MutationAction<TTemplate, TMutationEvent> mutationAction);

        /// <summary>Registers a mutation handling payload events with the given names.</summary>
        /// <param name="eventNames">Payload event names handled by the mutation.</param>
        /// <param name="mutationAction">The mutation operation receiving the <see cref="Payload"/>.</param>
        /// <returns>This builder for fluent configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.6.-Payloads" />
        IEntityBuilder<TTemplate> AddPayloadMutation(IReadOnlyList<string> eventNames, MutationAction<TTemplate, Payload> mutationAction);

        /// <summary>Registers a payload mutation implemented by a static-operation type.</summary>
        /// <typeparam name="TMutation">The implementation providing the mutation operation.</typeparam>
        /// <param name="eventNames">Payload event names handled by the mutation.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddPayloadMutation<TMutation>(IReadOnlyList<string> eventNames)
            where TMutation : class, IMutation<TTemplate, Payload>
            => AddPayloadMutation(eventNames, c => TMutation.Mutate(c.Entity, c.MutationEvent));
        
        /// <summary>Registers a mutation implemented by a static-operation type.</summary>
        /// <typeparam name="TMutationEvent">The event handled by the mutation.</typeparam>
        /// <typeparam name="TMutation">The implementation providing the mutation operation.</typeparam>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddMutation<TMutationEvent, TMutation>()
            where TMutation : class, IMutation<TTemplate, TMutationEvent>
            => AddMutation<TMutationEvent>(c => TMutation.Mutate(c.Entity, c.MutationEvent));
        
        /// <summary>Registers a projection computed from the entity template.</summary>
        /// <typeparam name="TProjectionTemplate">The projection value type.</typeparam>
        /// <param name="projectionAction">Computes the projection from the entity.</param>
        /// <param name="publishScope">The audiences to which projection changes are published.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddProjection<TProjectionTemplate>(ProjectionAction<TTemplate, TProjectionTemplate> projectionAction, PublishScope publishScope = PublishScope.None);

        /// <summary>Registers a projection implemented by a static-operation type.</summary>
        /// <typeparam name="TProjectionTemplate">The projection value type.</typeparam>
        /// <typeparam name="TProjection">The implementation providing the projection operation.</typeparam>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddProjection<TProjectionTemplate, TProjection>()
            where TProjection : class, IProjection<TTemplate, TProjectionTemplate>
            => AddProjection(TProjection.Project);

        /// <summary>Registers a synchronous, read-only parameterized query.</summary>
        /// <typeparam name="TQuery">The caller-supplied parameter type.</typeparam>
        /// <typeparam name="TResult">The result type.</typeparam>
        /// <param name="queryAction">Computes the result from the entity and query parameter.</param>
        /// <returns>This builder for fluent configuration.</returns>
        /// <remarks>A query is identified by its concrete runtime type. It runs once per request and must not modify entity fields.</remarks>
        IEntityBuilder<TTemplate> AddQuery<TQuery, TResult>(QueryAction<TTemplate, TQuery, TResult> queryAction)
            where TQuery : IQuery<TResult>;

        /// <summary>Assigns the entity to a named resource group.</summary>
        /// <param name="resourceName">The resource group configured on the host.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> SetResourceName(string resourceName);

        /// <summary>
        /// Adds an observer to the entity. Entity observers run after global observers, in registration order.
        /// </summary>
        /// <param name="observerFactoryAsync">The factory method to create the observer.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddObserver(EntityObserverFactoryAsync observerFactoryAsync);

        /// <summary>
        /// Adds an observer to the entity. Entity observers run after global observers, in registration order.
        /// </summary>
        /// <param name="observerFactory">The factory method to create the observer.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddObserver(EntityObserverFactory observerFactory)
            => AddObserver((serviceProvider, context) => Task.FromResult(observerFactory(serviceProvider, context)));

        /// <summary>
        /// Adds an observer to the entity. Entity observers run after global observers, in registration order.
        /// </summary>
        /// <typeparam name="TObserver">The type of the observer.</typeparam>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddObserver<TObserver>()
            where TObserver : class, IEntityObserver;

        /// <summary>
        /// Adds an exception handler to the entity.
        /// </summary>
        /// <param name="exceptionHandlerFactoryAsync">The factory method to create the exception handler.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddExceptionHandler(EntityExceptionHandlerFactoryAsync exceptionHandlerFactoryAsync);

        /// <summary>
        /// Adds an exception handler to the entity.
        /// </summary>
        /// <param name="exceptionHandlerFactory">The factory method to create the exception handler.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddExceptionHandler(EntityExceptionHandlerFactory exceptionHandlerFactory)
            => AddExceptionHandler((serviceProvider, context) => Task.FromResult(exceptionHandlerFactory(serviceProvider, context)));

        /// <summary>
        /// Adds an exception handler to the entity.
        /// </summary>
        /// <typeparam name="THandler">The type of the exception handler.</typeparam>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddExceptionHandler<THandler>()
            where THandler : class, IEntityExceptionHandler;

        /// <summary>
        /// Adds an interceptor to the entity. Entity interceptors run after global interceptors, in registration order.
        /// </summary>
        /// <param name="interceptorFactoryAsync">The factory method to create the interceptor.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddInterceptor(EntityInterceptorFactoryAsync interceptorFactoryAsync);

        /// <summary>
        /// Adds an interceptor to the entity. Entity interceptors run after global interceptors, in registration order.
        /// </summary>
        /// <param name="interceptorFactory">The factory method to create the interceptor.</param>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddInterceptor(EntityInterceptorFactory interceptorFactory)
            => AddInterceptor((serviceProvider, context) => Task.FromResult(interceptorFactory(serviceProvider, context)));

        /// <summary>
        /// Adds an interceptor to the entity. Entity interceptors run after global interceptors, in registration order.
        /// </summary>
        /// <typeparam name="TInterceptor">The type of the interceptor.</typeparam>
        /// <returns>This builder for fluent configuration.</returns>
        IEntityBuilder<TTemplate> AddInterceptor<TInterceptor>()
            where TInterceptor : class, IBehaviorInterceptor;
    }

    /// <summary>Registers child fields of a structured field.</summary>
    /// <typeparam name="TStructured">The structured field interface.</typeparam>
    public interface IStructuredFieldBuilder<TStructured>
    {
        /// <summary>Sets caller access to the structured field.</summary>
        /// <param name="fieldAccess">Read and write operations callers are allowed to perform on this field.</param>
        /// <returns>The current builder for continued configuration.</returns>
        IStructuredFieldBuilder<TStructured> SetAccess(FieldAccess fieldAccess);

        /// <summary>Registers a scalar or collection child field.</summary>
        /// <typeparam name="TField">Value type of the selected field.</typeparam>
        /// <param name="fieldSelector">The child field to register.</param>
        /// <param name="buildAction">Optionally configures caller access to the child.</param>
        /// <returns>The current builder for continued configuration.</returns>
        IStructuredFieldBuilder<TStructured> AddField<TField>(Expression<Func<TStructured, TField>> fieldSelector,
            Action<IStructuredValueFieldBuilder>? buildAction = null);

        /// <summary>Registers a getter-only list or dictionary child field.</summary>
        /// <typeparam name="TField">Value type of the selected field.</typeparam>
        /// <param name="fieldSelector">Direct member selector identifying the field on the containing entity or
        /// structured value.</param>
        /// <param name="buildAction">Optional callback configuring caller access to the selected field.</param>
        /// <returns>The current builder for continued configuration.</returns>
        IStructuredFieldBuilder<TStructured> AddCollectionField<TField>(Expression<Func<TStructured, TField>> fieldSelector,
            Action<ICollectionFieldBuilder>? buildAction = null);

        /// <summary>Registers a structured child field.</summary>
        /// <typeparam name="TField">Interface describing the structured child field.</typeparam>
        /// <param name="fieldSelector">Direct member selector identifying the field on the containing entity or
        /// structured value.</param>
        /// <param name="buildAction">Callback defining the child fields and access policy of the structured
        /// value.</param>
        /// <returns>The current builder for continued configuration.</returns>
        IStructuredFieldBuilder<TStructured> AddStructuredField<TField>(
            Expression<Func<TStructured, TField>> fieldSelector, Action<IStructuredFieldBuilder<TField>> buildAction)
            where TField : class;
    }

    /// <summary>Configures caller access to a collection field.</summary>
    public interface ICollectionFieldBuilder
    {
        /// <summary>Sets the collection access flags.</summary>
        /// <param name="access">Allowed operations: reading the collection or its elements, inserting, replacing,
        /// and deleting elements.</param>
        /// <returns>The current builder for continued configuration.</returns>
        ICollectionFieldBuilder SetAccess(CollectionFieldAccess access);
    }

    /// <summary>Configures caller access to a field within a structured value.</summary>
    public interface IStructuredValueFieldBuilder
    {
        /// <summary>Sets caller access to this child field.</summary>
        /// <param name="fieldAccess">Read and write operations callers are allowed to perform on this field.</param>
        /// <returns>The current builder for continued configuration.</returns>
        IStructuredValueFieldBuilder SetAccess(FieldAccess fieldAccess);
    }

    /// <summary>Configures access, computation, and default values for a registered entity field.</summary>
    /// <typeparam name="TTemplate">The entity template type.</typeparam>
    /// <typeparam name="TFieldType">The field value type.</typeparam>
    public interface IFieldBuilder<out TTemplate, in TFieldType>
    {
        /// <summary>Sets which operations may read or write the field.</summary>
        /// <param name="fieldAccess">The access policy for the field.</param>
        /// <returns>This field builder for fluent configuration.</returns>
        IFieldBuilder<TTemplate, TFieldType> SetAccess(FieldAccess fieldAccess);
        
        /// <summary>Defines a computation that derives the field value from the entity.</summary>
        /// <param name="computation">The calculation invoked when the field is initialized or invalidated.</param>
        void AddComputation(FieldComputation<TTemplate, TFieldType> computation);
        
        /// <summary>Defines the field computation using a static-operation type.</summary>
        /// <typeparam name="TComputation">The type providing the computation operation.</typeparam>
        void AddComputation<TComputation>()
            where TComputation : IComputation<TTemplate, TFieldType>
            => AddComputation(TComputation.Compute);
        
        /// <summary>Sets the field's initial value when no computation supplies it.</summary>
        /// <param name="defaultValue">The value assigned during initialization.</param>
        void AddDefaultValue(TFieldType defaultValue);
    }

    /// <summary>Exposes an entity and the event currently being applied by a mutation.</summary>
    /// <typeparam name="TTemplate">The entity template type.</typeparam>
    /// <typeparam name="TMutationEvent">The mutation event type.</typeparam>
    public interface IMutationContext<out TTemplate, out TMutationEvent>
    {
        /// <summary>Gets the entity being mutated.</summary>
        TTemplate Entity { get; }
        /// <summary>Gets the event that triggered the mutation.</summary>
        TMutationEvent MutationEvent { get; }
    }

    /// <summary>Exposes the entity used to compute a projection.</summary>
    /// <typeparam name="TTemplate">The entity template type.</typeparam>
    public interface IProjectionContext<out TTemplate>
    {
        /// <summary>Gets the entity whose projection is being calculated.</summary>
        TTemplate Entity { get; }
    }

    /// <summary>Exposes an entity during default-instance initialization.</summary>
    /// <typeparam name="TTemplate">The entity template type.</typeparam>
    public interface IDefaultEntityInitializationContext<out TTemplate>
    {
        /// <summary>Gets the entity being initialized.</summary>
        TTemplate Entity { get; }
    }

    /// <summary>Exposes an entity and triggering event during entity initialization.</summary>
    /// <typeparam name="TTemplate">The entity template type.</typeparam>
    /// <typeparam name="TInitializationEvent">The initialization event type.</typeparam>
    public interface IEntityInitializationContext<out TTemplate, out TInitializationEvent>
    {
        /// <summary>Gets the entity being initialized.</summary>
        TTemplate Entity { get; }
        /// <summary>Gets the event that triggered initialization.</summary>
        TInitializationEvent InitializationEvent { get; }
    }
}
