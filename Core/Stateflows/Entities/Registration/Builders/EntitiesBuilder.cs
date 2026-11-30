using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Extensions;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Utilities;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Engine;
using Stateflows.Entities.Enums;
using Stateflows.Entities.Registration.Interfaces;
using Stateflows.Payloads;

namespace Stateflows.Entities.Registration.Builders
{
    internal class EntitiesBuilder(EntitiesRegister register, BehaviorClass? ownerClass = null, BehaviorClass? parentClass = null) : IEntitiesBuilder
    {
        private static readonly MethodInfo AddTypedEntityRegistrationMethod = typeof(IEntitiesRegister)
            .GetMethods()
            .Single(method =>
                method.Name == nameof(IEntitiesRegister.AddEntity) &&
                method.IsGenericMethodDefinition &&
                method.GetGenericArguments().Length == 1 &&
                method.GetParameters().Length == 4 &&
                method.GetParameters()[2].ParameterType == typeof(Type)
            );

        private static readonly MethodInfo RegisterStoredFieldMethod = typeof(EntitiesBuilder)
            .GetMethod(nameof(RegisterStoredField), BindingFlags.Static | BindingFlags.NonPublic)!;

        private static readonly MethodInfo RegisterComputedFieldMethod = typeof(EntitiesBuilder)
            .GetMethod(nameof(RegisterComputedField), BindingFlags.Static | BindingFlags.NonPublic)!;

        private static readonly MethodInfo RegisterProjectionMethod = typeof(EntitiesBuilder)
            .GetMethod(nameof(RegisterProjection), BindingFlags.Static | BindingFlags.NonPublic)!;

        private static readonly MethodInfo RegisterMutationMethod = typeof(EntitiesBuilder)
            .GetMethod(nameof(RegisterMutation), BindingFlags.Static | BindingFlags.NonPublic)!;

        private static readonly MethodInfo RegisterQueryMethod = typeof(EntitiesBuilder)
            .GetMethod(nameof(RegisterQuery), BindingFlags.Static | BindingFlags.NonPublic)!;

        private static readonly MethodInfo RegisterDefaultInitializerMethod = typeof(EntitiesBuilder)
            .GetMethod(nameof(RegisterDefaultInitializer), BindingFlags.Static | BindingFlags.NonPublic)!;

        private static readonly MethodInfo RegisterInitializerMethod = typeof(EntitiesBuilder)
            .GetMethod(nameof(RegisterInitializer), BindingFlags.Static | BindingFlags.NonPublic)!;

        private static readonly MethodInfo AutoAnalyzeTemplateMethod = typeof(EntitiesBuilder)
            .GetMethod(nameof(AutoAnalyzeTemplate), BindingFlags.Static | BindingFlags.NonPublic)!;

        private static Type GetEntityTemplateType(Type type)
            => type
                .GetInterfaces()
                .FirstOrDefault(@interface =>
                    @interface.IsGenericType &&
                    @interface.GetGenericTypeDefinition() == typeof(IEntity<>)
                )
                ?.GetGenericArguments()
                .SingleOrDefault();

        private sealed class TemplateAnalysis
        {
            public List<PropertyInfo> StoredFields { get; } = [];

            public List<PropertyInfo> ComputedFields { get; } = [];

            public List<PropertyInfo> Projections { get; } = [];

            public List<MethodInfo> Mutations { get; } = [];

            public List<MethodInfo> Queries { get; } = [];

            public List<MethodInfo> DefaultInitializers { get; } = [];

            public List<MethodInfo> Initializers { get; } = [];
        }

        private static EntityBuildAction<TTemplate> AutoAnalyzeTemplate<TTemplate>(EntityBuildAction<TTemplate> buildAction)
            where TTemplate : class
            => builder =>
            {
                RegisterAnnotatedMembers(builder);
                buildAction?.Invoke(builder);
            };

        private static object BuildAutoAnalyzedBuildAction(Type templateType, object buildAction = null)
            => AutoAnalyzeTemplateMethod
                .MakeGenericMethod(templateType)
                .Invoke(null, [buildAction]);

        private static void RegisterAnnotatedMembers<TTemplate>(IEntityBuilder<TTemplate> builder)
            where TTemplate : class
        {
            var analysis = AnalyzeTemplate(typeof(TTemplate));

            foreach (var property in analysis.StoredFields.OrderBy(property => property.Name))
            {
                RegisterStoredFieldMethod
                    .MakeGenericMethod(typeof(TTemplate), property.PropertyType)
                    .Invoke(null, [builder, property]);
            }

            foreach (var property in analysis.ComputedFields.OrderBy(property => property.Name))
            {
                RegisterComputedFieldMethod
                    .MakeGenericMethod(typeof(TTemplate), property.PropertyType)
                    .Invoke(null, [builder, property]);
            }

            foreach (var property in analysis.Projections.OrderBy(property => property.Name))
            {
                RegisterProjectionMethod
                    .MakeGenericMethod(typeof(TTemplate), property.PropertyType)
                    .Invoke(null, [builder, property]);
            }

            var typeMapper = (builder as EntityBuilder<TTemplate>)?.Registration.StateflowsBuilder.TypeMapper;
            ThrowOnDuplicateEventNames(typeof(TTemplate), "Mutation", analysis.Mutations, method => method.GetCustomAttribute<MutationAttribute>()!.EventNames, typeMapper);
            ThrowOnDuplicateEventNames(typeof(TTemplate), "Initializer", analysis.Initializers, method => method.GetCustomAttribute<InitializerAttribute>()!.EventNames, typeMapper);

            foreach (var method in analysis.Mutations.OrderBy(method => method.Name))
            {
                var eventNames = method.GetCustomAttribute<MutationAttribute>()!.EventNames;
                if (eventNames.Count != 0)
                {
                    builder.AddPayloadMutation(eventNames,
                        context => DefaultInterfaceImplementationInvoker.Invoke(context.Entity, method, [context.MutationEvent]));
                    continue;
                }

                RegisterMutationMethod
                    .MakeGenericMethod(typeof(TTemplate), method.GetParameters()[0].ParameterType)
                    .Invoke(null, [builder, method]);
            }

            foreach (var method in analysis.Queries.OrderBy(method => method.Name))
            {
                RegisterQueryMethod
                    .MakeGenericMethod(typeof(TTemplate), method.GetParameters()[0].ParameterType, method.ReturnType)
                    .Invoke(null, [builder, method]);
            }

            foreach (var method in analysis.DefaultInitializers.OrderBy(method => method.Name))
            {
                RegisterDefaultInitializerMethod
                    .MakeGenericMethod(typeof(TTemplate))
                    .Invoke(null, [builder, method]);
            }

            foreach (var method in analysis.Initializers.OrderBy(method => method.Name))
            {
                var eventNames = method.GetCustomAttribute<InitializerAttribute>()!.EventNames;
                if (eventNames.Count != 0)
                {
                    builder.AddPayloadInitializer(eventNames,
                        context => DefaultInterfaceImplementationInvoker.Invoke(context.Entity, method, [context.InitializationEvent]));
                    continue;
                }

                RegisterInitializerMethod
                    .MakeGenericMethod(typeof(TTemplate), method.GetParameters()[0].ParameterType)
                    .Invoke(null, [builder, method]);
            }
        }

        private static void ThrowOnDuplicateEventNames(Type templateType, string kind, IEnumerable<MethodInfo> methods,
            Func<MethodInfo, IReadOnlyList<string>> getDeclaredNames, ITypeMapper typeMapper)
        {
            var duplicate = methods
                .SelectMany(method =>
                {
                    var declaredNames = getDeclaredNames(method);
                    var eventNames = declaredNames.Count != 0
                        ? declaredNames
                        : (typeMapper?.GetMappedTypes(method.GetParameters()[0].ParameterType) ?? [method.GetParameters()[0].ParameterType])
                            .Select(Event.GetName)
                            .Distinct();
                    return eventNames.Select(eventName => (eventName, method));
                })
                .GroupBy(entry => entry.eventName, StringComparer.Ordinal)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate != null)
            {
                throw new InvalidOperationException(
                    $"{kind} event '{duplicate.Key}' is declared multiple times on template '{templateType.FullName}' (methods {string.Join(", ", duplicate.Select(entry => $"'{entry.method.Name}'"))})."
                );
            }
        }

        private static void ValidateEventNames(Type templateType, string kind, MethodInfo method, IReadOnlyList<string> eventNames)
        {
            var isPayload = PayloadNameSet.IsPayloadType(method.GetParameters()[0].ParameterType);
            if (isPayload && eventNames.Count == 0)
            {
                throw new InvalidOperationException(
                    $"{kind} method '{templateType.FullName}.{method.Name}' takes a Payload parameter and must list its event names in the attribute."
                );
            }

            if (!isPayload && eventNames.Count != 0)
            {
                throw new InvalidOperationException(
                    $"{kind} method '{templateType.FullName}.{method.Name}' lists event names, which are allowed only for a Payload parameter."
                );
            }

            if (isPayload)
            {
                try
                {
                    PayloadNameSet.Validate(eventNames, "eventNames");
                }
                catch (ArgumentException ex)
                {
                    throw new InvalidOperationException(
                        $"{kind} method '{templateType.FullName}.{method.Name}' declares invalid event names: {ex.Message}", ex
                    );
                }
            }
        }

        private static TemplateAnalysis AnalyzeTemplate(Type templateType)
        {
            if (!templateType.IsInterface)
            {
                throw new InvalidOperationException(
                    $"Entity template type '{templateType.FullName}' must be an interface."
                );
            }

            var analysis = new TemplateAnalysis();

            var allInterfaceTypes = new[] { templateType }.Concat(templateType.GetInterfaces()).ToArray();

            foreach (var property in allInterfaceTypes.SelectMany(t => t.GetProperties()).Distinct())
            {
                var fieldAttribute = property.GetCustomAttribute<FieldAttribute>();
                var structuredAttribute = property.GetCustomAttribute<StructuredFieldAttribute>();
                if (structuredAttribute != null)
                    fieldAttribute = null;
                var collectionAttribute = property.GetCustomAttribute<CollectionFieldAttribute>();
                var projectionAttribute = property.GetCustomAttribute<ProjectionAttribute>();
                var hasDefaultValue = property.GetCustomAttribute<System.ComponentModel.DefaultValueAttribute>() != null;

                if (fieldAttribute == null && structuredAttribute == null && collectionAttribute == null && projectionAttribute == null)
                {
                    continue;
                }

                if ((fieldAttribute != null ? 1 : 0) + (structuredAttribute != null ? 1 : 0) + (collectionAttribute != null ? 1 : 0) + (projectionAttribute != null ? 1 : 0) > 1)
                {
                    throw new InvalidOperationException(
                        $"Property '{templateType.FullName}.{property.Name}' cannot be marked with both [Field] and [Projection]."
                    );
                }

                if (property.GetIndexParameters().Length != 0)
                {
                    throw new InvalidOperationException(
                        $"Indexed property '{templateType.FullName}.{property.Name}' cannot be used as an entity member."
                    );
                }

                if (structuredAttribute != null)
                {
                    EntityFieldSchema.ValidateStructuredProperty(property, templateType.FullName ?? templateType.Name);
                    if (structuredAttribute.Access.HasFlag(FieldAccess.Set) && property.SetMethod == null)
                        throw new InvalidOperationException($"Structured field '{templateType.FullName}.{property.Name}' must be writable to allow Set access.");
                    EntityFieldSchema.Validate(property.PropertyType, $"{templateType.FullName}.{property.Name}");
                    analysis.StoredFields.Add(property);
                    continue;
                }

                if (collectionAttribute != null)
                {
                    EntityFieldSchema.ValidateCollectionProperty(property, templateType.FullName ?? templateType.Name);
                    EntityFieldSchema.Validate(property.PropertyType, $"{templateType.FullName}.{property.Name}");
                    analysis.StoredFields.Add(property);
                    continue;
                }

                if (fieldAttribute != null)
                {
                    if (fieldAttribute.Access.HasFlag(FieldAccess.Delete))
                        EntityFieldSchema.ValidateDeletableProperty(property);
                    if (EntityFieldSchema.IsCollection(property.PropertyType))
                        throw new InvalidOperationException($"Collection field '{templateType.FullName}.{property.Name}' must use [CollectionField], not [Field].");
                    if (property.GetMethod == null)
                    {
                        throw new InvalidOperationException(
                            $"Field property '{templateType.FullName}.{property.Name}' must declare a getter."
                        );
                    }

                    if (property.PropertyType.IsInterface && !typeof(System.Collections.IEnumerable).IsAssignableFrom(property.PropertyType))
                    {
                        throw new InvalidOperationException($"Structured field '{templateType.FullName}.{property.Name}' must use [StructuredField], not [Field].");
                    }
                    else if (property.SetMethod != null)
                    {
                        if (hasDefaultValue && !property.TryGetValidatedDefaultValueForProperty(out _, out var validationError))
                        {
                            throw new InvalidOperationException(validationError);
                        }

                        analysis.StoredFields.Add(property);
                    }
                    else
                    {
                        if (hasDefaultValue)
                        {
                            throw new InvalidOperationException(
                                $"Computed field property '{templateType.FullName}.{property.Name}' cannot declare [DefaultValue]. Only non-computed [Field] properties support default values."
                            );
                        }

                        if (!DefaultInterfaceImplementationInvoker.HasDefaultImplementation(property.GetMethod))
                        {
                            throw new InvalidOperationException(
                                $"Computed field property '{templateType.FullName}.{property.Name}' must provide a default getter implementation."
                            );
                        }

                        analysis.ComputedFields.Add(property);
                    }

                    continue;
                }

                if (property.GetMethod == null)
                {
                    throw new InvalidOperationException(
                        $"Projection property '{templateType.FullName}.{property.Name}' must declare a getter."
                    );
                }

                if (property.SetMethod != null)
                {
                    throw new InvalidOperationException(
                        $"Projection property '{templateType.FullName}.{property.Name}' must be read-only."
                    );
                }

                if (hasDefaultValue)
                {
                    throw new InvalidOperationException(
                        $"Projection property '{templateType.FullName}.{property.Name}' cannot declare [DefaultValue]. Only non-computed [Field] properties support default values."
                    );
                }

                if (!DefaultInterfaceImplementationInvoker.HasDefaultImplementation(property.GetMethod))
                {
                    throw new InvalidOperationException(
                        $"Projection property '{templateType.FullName}.{property.Name}' must provide a default getter implementation."
                    );
                }

                analysis.Projections.Add(property);
            }

            foreach (var method in allInterfaceTypes.SelectMany(t => t.GetMethods()).Where(method => !method.IsSpecialName).Distinct())
            {
                var hasMutationAttribute = method.GetCustomAttribute<MutationAttribute>() != null;
                var hasQueryAttribute = method.GetCustomAttribute<QueryAttribute>() != null;
                var hasDefaultInitializerAttribute = method.GetCustomAttribute<DefaultInitializerAttribute>() != null;
                var hasInitializerAttribute = method.GetCustomAttribute<InitializerAttribute>() != null;
                if (!hasMutationAttribute && !hasQueryAttribute && !hasDefaultInitializerAttribute && !hasInitializerAttribute)
                {
                    continue;
                }

                if (hasQueryAttribute)
                {
                    var parameters = method.GetParameters();
                    if (method.ReturnType == typeof(void) || method.ReturnType.IsByRef ||
                        method.ReturnType.IsByRefLike || method.ReturnType.IsPointer ||
                        typeof(Task).IsAssignableFrom(method.ReturnType) ||
                        method.ReturnType == typeof(ValueTask) ||
                        (method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(ValueTask<>)) ||
                        method.IsDefined(typeof(AsyncStateMachineAttribute), false) ||
                        method.ContainsGenericParameters)
                    {
                        throw new InvalidOperationException(
                            $"Query method '{templateType.FullName}.{method.Name}' must be non-generic, synchronous and return a value."
                        );
                    }

                    if (parameters.Length != 1 || parameters[0].ParameterType.IsByRef ||
                        parameters[0].ParameterType.IsByRefLike || parameters[0].ParameterType.IsPointer)
                    {
                        throw new InvalidOperationException(
                            $"Query method '{templateType.FullName}.{method.Name}' must declare exactly one non-byref parameter."
                        );
                    }

                    if (!DefaultInterfaceImplementationInvoker.HasDefaultImplementation(method))
                    {
                        throw new InvalidOperationException(
                            $"Query method '{templateType.FullName}.{method.Name}' must provide a default implementation."
                        );
                    }

                    QueryContract.Validate(parameters[0].ParameterType, method.ReturnType);
                    analysis.Queries.Add(method);
                }

                if (hasMutationAttribute)
                {
                    if (method.ReturnType != typeof(void))
                    {
                        throw new InvalidOperationException(
                            $"Mutation method '{templateType.FullName}.{method.Name}' must return void."
                        );
                    }

                    var parameters = method.GetParameters();
                    if (parameters.Length != 1 || parameters[0].ParameterType.IsByRef)
                    {
                        throw new InvalidOperationException(
                            $"Mutation method '{templateType.FullName}.{method.Name}' must declare exactly one non-byref parameter."
                        );
                    }

                    if (!DefaultInterfaceImplementationInvoker.HasDefaultImplementation(method))
                    {
                        throw new InvalidOperationException(
                            $"Mutation method '{templateType.FullName}.{method.Name}' must provide a default implementation."
                        );
                    }

                    ValidateEventNames(templateType, "Mutation", method, method.GetCustomAttribute<MutationAttribute>()!.EventNames);

                    analysis.Mutations.Add(method);
                }

                if (hasDefaultInitializerAttribute)
                {
                    if (method.ReturnType != typeof(void))
                    {
                        throw new InvalidOperationException(
                            $"Default initializer method '{templateType.FullName}.{method.Name}' must return void."
                        );
                    }

                    var parameters = method.GetParameters();
                    if (parameters.Length != 0)
                    {
                        throw new InvalidOperationException(
                            $"Default initializer method '{templateType.FullName}.{method.Name}' must declare no parameters."
                        );
                    }

                    if (!DefaultInterfaceImplementationInvoker.HasDefaultImplementation(method))
                    {
                        throw new InvalidOperationException(
                            $"Default initializer method '{templateType.FullName}.{method.Name}' must provide a default implementation."
                        );
                    }

                    analysis.DefaultInitializers.Add(method);
                }

                if (hasInitializerAttribute)
                {
                    if (method.ReturnType != typeof(void))
                    {
                        throw new InvalidOperationException(
                            $"Initializer method '{templateType.FullName}.{method.Name}' must return void."
                        );
                    }

                    var parameters = method.GetParameters();
                    if (parameters.Length != 1 || parameters[0].ParameterType.IsByRef)
                    {
                        throw new InvalidOperationException(
                            $"Initializer method '{templateType.FullName}.{method.Name}' must declare exactly one non-byref parameter (the initialization event type)."
                        );
                    }

                    if (!DefaultInterfaceImplementationInvoker.HasDefaultImplementation(method))
                    {
                        throw new InvalidOperationException(
                            $"Initializer method '{templateType.FullName}.{method.Name}' must provide a default implementation."
                        );
                    }

                    ValidateEventNames(templateType, "Initializer", method, method.GetCustomAttribute<InitializerAttribute>()!.EventNames);

                    analysis.Initializers.Add(method);
                }
            }

            var duplicateProjectionType = analysis.Projections
                .GroupBy(property => property.PropertyType)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicateProjectionType != null)
            {
                throw new InvalidOperationException(
                    $"Projection type '{duplicateProjectionType.Key.FullName}' is declared multiple times on template '{templateType.FullName}'."
                );
            }

            return analysis;
        }

        private static void RegisterStoredField<TTemplate, TField>(IEntityBuilder<TTemplate> builder, PropertyInfo property)
            where TTemplate : class
        {
            var selector = CreateFieldSelector<TTemplate, TField>(property);
            if (property.GetCustomAttribute<StructuredFieldAttribute>() != null && builder is EntityBuilder<TTemplate> structuredBuilder)
                structuredBuilder.AddAttributedStructuredField(selector);
            else if (property.GetCustomAttribute<CollectionFieldAttribute>() is { } collection)
                builder.AddCollectionField(selector, field => field.SetAccess(collection.Access));
            else
                builder.AddField(selector);

            if (builder is EntityBuilder<TTemplate> entityBuilder)
            {
                var fieldModel = entityBuilder.Registration.Model.Fields[property.Name];
                var fieldAttribute = property.GetCustomAttribute<FieldAttribute>();
                fieldModel.Access = fieldAttribute?.Access ?? FieldAccess.None;

                if (property.TryGetValidatedDefaultValueForProperty(out var defaultValue, out _))
                {
                    fieldModel.HasDefaultValue = true;
                    fieldModel.DefaultValue = defaultValue;
                }
            }
        }

        private static void RegisterComputedField<TTemplate, TField>(IEntityBuilder<TTemplate> builder, PropertyInfo property)
            where TTemplate : class
        {
            builder.AddField(
                CreateFieldSelector<TTemplate, TField>(property),
                field => field.AddComputation(entity => (TField)DefaultInterfaceImplementationInvoker.Invoke(entity, property.GetMethod!, [])!)
            );

            if (builder is EntityBuilder<TTemplate> entityBuilder)
            {
                var fieldModel = entityBuilder.Registration.Model.Fields[property.Name];
                var fieldAttribute = property.GetCustomAttribute<FieldAttribute>();
                if (fieldAttribute != null)
                    fieldModel.Access = fieldAttribute.Access;
            }
        }

        private static void RegisterProjection<TTemplate, TProjection>(IEntityBuilder<TTemplate> builder, PropertyInfo property)
            where TTemplate : class
            => builder.AddProjection<TProjection>(
                entity => (TProjection)DefaultInterfaceImplementationInvoker.Invoke(entity, property.GetMethod!, [])!,
                property.GetCustomAttribute<ProjectionAttribute>()?.PublishScope ?? PublishScope.None
            );

        private static void RegisterMutation<TTemplate, TMutation>(IEntityBuilder<TTemplate> builder, MethodInfo method)
            where TTemplate : class
            => builder.AddMutation<TMutation>(
                context => DefaultInterfaceImplementationInvoker.Invoke(context.Entity, method, [context.MutationEvent])
            );

        private static void RegisterQuery<TTemplate, TQuery, TResult>(IEntityBuilder<TTemplate> builder, MethodInfo method)
            where TTemplate : class
            where TQuery : IQuery<TResult>
            => builder.AddQuery<TQuery, TResult>(
                (entity, query) => (TResult)DefaultInterfaceImplementationInvoker.Invoke(entity, method, [query])!
            );

        private static void RegisterDefaultInitializer<TTemplate>(IEntityBuilder<TTemplate> builder, MethodInfo method)
            where TTemplate : class
            => builder.AddDefaultInitializer(
                context => DefaultInterfaceImplementationInvoker.Invoke(context.Entity, method, [])
            );

        private static void RegisterInitializer<TTemplate, TInitializationEvent>(IEntityBuilder<TTemplate> builder, MethodInfo method)
            where TTemplate : class
            => builder.AddInitializer<TInitializationEvent>(
                context => DefaultInterfaceImplementationInvoker.Invoke(context.Entity, method, [context.InitializationEvent])
            );

        private static Expression<Func<TTemplate, TField>> CreateFieldSelector<TTemplate, TField>(PropertyInfo property)
            where TTemplate : class
        {
            var entityParameter = Expression.Parameter(typeof(TTemplate), "entity");
            var propertyAccess = Expression.Property(entityParameter, property);
            return Expression.Lambda<Func<TTemplate, TField>>(propertyAccess, entityParameter);
        }

        private void RegisterTypedEntity(Type templateType, string entityName, int version, Type entityType)
        {
            var addEntityMethod = AddTypedEntityRegistrationMethod.MakeGenericMethod(templateType);
            var effectiveBuildAction = BuildAutoAnalyzedBuildAction(templateType);

            if (register is IOwnedRegistration registration)
            {
                var originalOwnerClass = registration.OwnerClass;
                var originalParentClass = registration.ParentClass;
                registration.OwnerClass = ownerClass;
                registration.ParentClass = parentClass;

                addEntityMethod.Invoke(register, [entityName, version, entityType, effectiveBuildAction]);

                registration.OwnerClass = originalOwnerClass;
                registration.ParentClass = originalParentClass;
            }
            else
            {
                addEntityMethod.Invoke(register, [entityName, version, entityType, effectiveBuildAction]);
            }
        }

        [DebuggerHidden]
        public IEntitiesBuilder AddFromAssembly(Assembly assembly)
        {
            assembly.GetAttributedTypes<EntityBehaviorAttribute>().ToList().ForEach(type =>
            {
                var templateType = GetEntityTemplateType(type);

                if (
                    templateType is not null &&
                    !type.IsAbstract &&
                    !type.ContainsGenericParameters &&
                    type.GetCustomAttributes(typeof(EntityBehaviorAttribute)).FirstOrDefault() is EntityBehaviorAttribute attribute
                )
                {
                    var entityName = attribute.Name ?? type.FullName ?? type.Name;
                    RegisterTypedEntity(templateType, entityName, attribute.Version, type);
                }
            });

            return this;
        }

        [DebuggerHidden]
        public IEntitiesBuilder AddFromAssemblies(IEnumerable<Assembly> assemblies)
        {
            foreach (var assembly in assemblies)
            {
                AddFromAssembly(assembly);
            }

            return this;
        }

        [DebuggerHidden]
        public IEntitiesBuilder AddEntity<TTemplate>(string entityName, int version, EntityBuildAction<TTemplate>? buildAction = null)
            where TTemplate : class
        {
            var templateType = GetEntityTemplateType(typeof(TTemplate));

            if (templateType != null)
            {
                if (buildAction != null)
                {
                    throw new InvalidOperationException($"Build action cannot be provided when '{typeof(TTemplate).FullName}' is registered as an entity behavior type.");
                }

                RegisterTypedEntity(templateType, entityName, version, typeof(TTemplate));

                return this;
            }

            if (!typeof(TTemplate).IsInterface)
            {
                throw new InvalidOperationException(
                    $"Entity template type '{typeof(TTemplate).FullName}' must be an interface."
                );
            }

            var effectiveBuildAction = AutoAnalyzeTemplate(buildAction);

            if (register is IOwnedRegistration registration)
            {
                var originalOwnerClass = registration.OwnerClass;
                var originalParentClass = registration.ParentClass;
                registration.OwnerClass = ownerClass;
                registration.ParentClass = parentClass;

                register.AddEntity(entityName, version, effectiveBuildAction);

                registration.OwnerClass = originalOwnerClass;
                registration.ParentClass = originalParentClass;

                return this;
            }

            register.AddEntity(entityName, version, effectiveBuildAction);

            return this;
        }

        [DebuggerHidden]
        public IEntitiesBuilder AddEntity<TTemplate, TEntity>(string entityName, int version, EntityBuildAction<TTemplate>? buildAction = null)
            where TTemplate : class
            where TEntity : class, IEntity<TTemplate>
        {
            if (!typeof(TTemplate).IsInterface)
            {
                throw new InvalidOperationException(
                    $"Entity template type '{typeof(TTemplate).FullName}' must be an interface."
                );
            }

            var effectiveBuildAction = AutoAnalyzeTemplate(buildAction);

            if (register is IOwnedRegistration registration)
            {
                var originalOwnerClass = registration.OwnerClass;
                var originalParentClass = registration.ParentClass;
                registration.OwnerClass = ownerClass;
                registration.ParentClass = parentClass;

                register.AddEntity<TTemplate, TEntity>(entityName ?? Entity<TTemplate, TEntity>.Name, version, effectiveBuildAction);

                registration.OwnerClass = originalOwnerClass;
                registration.ParentClass = originalParentClass;

                return this;
            }

            register.AddEntity<TTemplate, TEntity>(entityName ?? Entity<TTemplate, TEntity>.Name, version, effectiveBuildAction);

            return this;
        }

        [DebuggerHidden]
        public IEntitiesBuilder AddObserver(EntityObserverFactoryAsync observerFactoryAsync)
        {
            register.AddObserver(observerFactoryAsync);

            return this;
        }

        [DebuggerHidden]
        public IEntitiesBuilder AddObserver<TObserver>()
            where TObserver : class, IEntityObserver
        {
            register.AddObserver<TObserver>();

            return this;
        }

        [DebuggerHidden]
        public IEntitiesBuilder AddExceptionHandler(EntityExceptionHandlerFactoryAsync exceptionHandlerFactoryAsync)
        {
            register.AddExceptionHandler(exceptionHandlerFactoryAsync);

            return this;
        }

        [DebuggerHidden]
        public IEntitiesBuilder AddExceptionHandler<THandler>()
            where THandler : class, IEntityExceptionHandler
        {
            register.AddExceptionHandler<THandler>();

            return this;
        }

        [DebuggerHidden]
        public IEntitiesBuilder AddInterceptor(EntityInterceptorFactoryAsync interceptorFactoryAsync)
        {
            register.AddInterceptor(interceptorFactoryAsync);

            return this;
        }

        [DebuggerHidden]
        public IEntitiesBuilder AddInterceptor<TInterceptor>()
            where TInterceptor : class, IBehaviorInterceptor
        {
            register.AddInterceptor<TInterceptor>();

            return this;
        }
    }
}
