using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Context;
using Stateflows.Common.Context.Classes;
using Stateflows.Common.Extensions;
using Stateflows.Common.Utilities;
using Stateflows.Common.Subscription;
using Stateflows.Entities.Attributes;
using Stateflows.Entities.Registration;

namespace Stateflows.Entities.Engine
{
    internal class Executor(EntityRegistration registration, StateflowsContext context, IServiceProvider serviceProvider, EntityInspection inspection)
    {
        // ── FieldState<T> / FieldStateRequest<T> reflection caches ───────────────

        // Read Name + Value from an incoming FieldState<T> write event.
        private static readonly ConcurrentDictionary<Type, (PropertyInfo NameProp, PropertyInfo ValueProp)>
            FieldStateReadAccessors = new();

        // Read Name from an incoming FieldStateRequest<T> event.
        private static readonly ConcurrentDictionary<Type, PropertyInfo>
            FieldStateRequestNameProps = new();

        // Build a FieldState<T> response: closed type + compiled factory + Name/Value setters.
        private sealed record FieldStateResponseInfo(
            Func<object> Factory,
            PropertyInfo NameProp,
            PropertyInfo ValueProp
        );

        private static readonly ConcurrentDictionary<Type, FieldStateResponseInfo>
            FieldStateResponseBuilders = new();

        private static readonly MethodInfo ValidatePathValueMethod = typeof(FieldValidation)
            .GetMethod(nameof(FieldValidation.ValidateAsync))!;

        private static FieldStateResponseInfo BuildFieldStateResponseInfo(Type fieldValueType)
        {
            var responseType = typeof(FieldState<>).MakeGenericType(fieldValueType);
            var ctor = responseType.GetConstructor(Type.EmptyTypes)!;
            var factory = Expression.Lambda<Func<object>>(
                Expression.Convert(Expression.New(ctor), typeof(object))
            ).Compile();
            return new FieldStateResponseInfo(
                factory,
                responseType.GetProperty(nameof(FieldState<object>.Name))!,
                responseType.GetProperty(nameof(FieldState<object>.Value))!
            );
        }

        // ─────────────────────────────────────────────────────────────────────────
        public bool Initialized => context.Status == BehaviorStatus.Initialized;

        public BehaviorStatus BehaviorStatus => context.Status;

        public async Task<bool> ValidateFieldWriteAsync<TEvent>(EventHolder<TEvent> eventHolder)
        {
            var type = eventHolder.PayloadType;
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(FieldState<>))
            {
                return true;
            }

            var (nameProperty, valueProperty) = FieldStateReadAccessors.GetOrAdd(type, t => (
                t.GetProperty(nameof(FieldState<object>.Name))!,
                t.GetProperty(nameof(FieldState<object>.Value))!));
            var name = (string)nameProperty.GetValue(eventHolder.BoxedPayload)!;
            var field = registration.Model.Fields.Values
                .FirstOrDefault(field => field.Name == name && field.ValueType == type.GenericTypeArguments[0]);
            if (field == null || !field.Access.HasFlag(FieldAccess.Set))
            {
                return true;
            }

            var validation = await field.ValidateAsync(valueProperty.GetValue(eventHolder.BoxedPayload), context.Values, serviceProvider);
            if (!validation.IsValid)
            {
                eventHolder.Validation = validation;
                Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': invalid field '{name}': {string.Join("; ", validation.ValidationResults.Select(result => result.ErrorMessage))}");
            }
            return validation.IsValid;
        }

        private Dictionary<string, object?> GetTrackedFieldValuesSnapshot()
            => EntityFieldSnapshots.Capture(registration.Model, context.Values);

        private static IReadOnlyCollection<string> GetChangedFieldNames(
            IReadOnlyDictionary<string, object?> oldValues,
            IReadOnlyDictionary<string, object?> newValues)
            => EntityFieldSnapshots.Changed(oldValues, newValues);

        private void InitializeStoredFieldValues()
            => registration.Model.Fields.Values
                .Where(field => !field.IsComputed)
                .ToList()
                .ForEach(field =>
                {
                    var fieldKey = field.Name.GetFieldKey();
                    if (!context.Values.ContainsKey(fieldKey))
                    {
                        if (field.HasDefaultValue)
                        {
                            context.Values[fieldKey] = field.DefaultValue!;
                        }
                        else if (EntityValue.IsFieldInterface(field.ValueType))
                        {
                            context.Values[fieldKey] = EntityValue.CreateData(field.ValueType, field.StructuredSchema);
                        }
                        else if (field.ValueType.IsGenericType)
                        {
                            var definition = field.ValueType.GetGenericTypeDefinition();
                            var arguments = field.ValueType.GenericTypeArguments;
                            if (definition == typeof(IList<>))
                                context.Values[fieldKey] = Activator.CreateInstance(typeof(List<>).MakeGenericType(arguments))!;
                            else if (definition == typeof(IDictionary<,>))
                                context.Values[fieldKey] = Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(arguments))!;
                        }
                    }
                });

        public async Task EnsureInitializedAsync(bool implicitInitialization = true)
        {
            if (Initialized)
            {
                return;
            }

            await inspection.InitializeAsync(implicitInitialization, async () =>
            {
                InitializeStoredFieldValues();

                foreach (var defaultInitializer in registration.Model.DefaultInitializerInvoke)
                {
                    try
                    {
                        defaultInitializer.Invoke(context.Values);
                    }
                    catch (Exception ex)
                    {
                        context.ExecutionExceptions.Enqueue(ex);
                        Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': default initializer threw exception: {ex}");
                        throw;
                    }
                }

                await InitializeComputedFieldValuesAsync();
                await InitializeProjectionValuesAsync();
                context.Status = BehaviorStatus.Initialized;
            });
        }

        public async Task InitializeComputedFieldValuesAsync()
        {
            var oldValues = GetTrackedFieldValuesSnapshot();

            foreach (var field in registration.Model.Fields.Values.Where(f => f.IsComputed).ToList())
            {
                try
                {
                    await field.ComputeAsync(context.Values, inspection);
                }
                catch (Exception ex)
                {
                    context.ExecutionExceptions.Enqueue(ex);
                    Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': computed field '{field.Name}' threw exception: {ex}");
                    throw;
                }
            }

            var newValues = GetTrackedFieldValuesSnapshot();
            var changedFieldNames = GetChangedFieldNames(oldValues, newValues);
            try
            {
                await EntityContextValues.StabilizeComputedFieldsAsync(registration.Model, context.Values, inspection, changedFieldNames);
            }
            catch (Exception ex)
            {
                context.ExecutionExceptions.Enqueue(ex);
                Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': computed field stabilization threw exception: {ex}");
                throw;
            }
        }

        public async Task InitializeProjectionValuesAsync()
        {
            foreach (var projection in registration.Model.Projections.Values)
            {
                try
                {
                    await projection.InvokeAsync(context.Values, inspection);
                }
                catch (Exception ex)
                {
                    context.ExecutionExceptions.Enqueue(ex);
                    Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': projection '{projection.ProjectionType.Name}' threw exception: {ex}");
                    throw;
                }
            }
        }

        public BehaviorStatus ReportedStatus => context.Status == BehaviorStatus.Unknown
            ? BehaviorStatus.NotInitialized
            : context.Status;

        public IEnumerable<string> GetExpectedEventNames()
            => ReportedStatus switch
            {
                BehaviorStatus.NotInitialized => registration.Model.Initializers.Count != 0
                    ? registration.Model.Initializers.Keys.ToArray()
                    : [Event<Initialize>.Name],
                BehaviorStatus.Initialized => registration.Model.Mutations.Keys.ToArray(),
                _ => []
            };

        public EntityInfo GetEntityInfo()
            => new EntityInfo()
            {
                Id = new EntityId(context.Id),
                DefinitionVersion = registration.Version,
                BehaviorStatus = ReportedStatus,
                ExpectedEvents = GetExpectedEventNames()
            };

        // Events that are handled without initializing the entity.
        public static bool IsProcessedWhenNotInitialized<TEvent>(EventHolder<TEvent> eventHolder)
            => eventHolder is EventHolder<BehaviorInfoRequest>
                or EventHolder<EntityInfoRequest>
                or EventHolder<Reset>
                or EventHolder<Subscribe>
                or EventHolder<Unsubscribe>;

        private void Reset(ResetMode resetMode)
        {
            context.Values.Clear();

            if (resetMode != ResetMode.KeepVersionAndSubscriptions)
            {
                context.Version = 0;

                if (resetMode != ResetMode.KeepSubscriptions)
                {
                    context.Deleted = true;
                }
            }

            context.Status = BehaviorStatus.NotInitialized;
        }

        // [DebuggerHidden]
        public async Task<EventStatus> TryInitializeAsync<TEvent>(TEvent @event)
        {
            if (Initialized)
                return EventStatus.NotConsumed;

            if (@event is Initialize)
            {
                try
                {
                    await EnsureInitializedAsync(implicitInitialization: false);
                }
                catch (Exception ex)
                {
                    context.ExecutionExceptions.Enqueue(ex);
                    Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': initialization threw exception: {ex}");
                    return EventStatus.Failed;
                    // Ensure initialized state is set even on exception
                    // if (context.Status != BehaviorStatus.Initialized)
                    // {
                    //     context.Status = BehaviorStatus.Initialized;
                    // }
                }
                
                return EventStatus.Initialized;
            }

            var eventName = @event is Payload payload ? payload.Name : Event.GetName(typeof(TEvent));
            if (registration.Model.Initializers.TryGetValue(eventName, out var initModel) && initModel.Invoke != null)
            {
                try
                {
                    await inspection.InitializeAsync(implicitInitialization: false, async () =>
                    {
                        InitializeStoredFieldValues();
                        initModel.Invoke(context.Values, @event);
                        await InitializeComputedFieldValuesAsync();
                        await InitializeProjectionValuesAsync();
                        context.Status = BehaviorStatus.Initialized;
                    });
                }
                catch (Exception ex)
                {
                    context.ExecutionExceptions.Enqueue(ex);
                    Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': initializer for '{eventName}' threw exception: {ex}");
                    throw;
                }
                return EventStatus.Initialized;
            }

            return EventStatus.NotInitialized;
        }
        
        public async Task<EventStatus> DoProcessAsync<TEvent>(EventHolder<TEvent> eventHolder)
        {
            var eventType = typeof(TEvent);
            using var behaviorContext = new BehaviorContext(context, serviceProvider);
            
            if (eventHolder is EventHolder<EntityInfoRequest> entityInfoRequestHolder)
            {
                entityInfoRequestHolder.Payload.Respond(GetEntityInfo());
                return EventStatus.Consumed;
            }
            else
            if (eventHolder is EventHolder<BehaviorInfoRequest> behaviorInfoRequestHolder)
            {
                var entityInfo = GetEntityInfo();
                behaviorInfoRequestHolder.Payload.Respond(new BehaviorInfo()
                {
                    Id = entityInfo.Id,
                    DefinitionVersion = entityInfo.DefinitionVersion,
                    BehaviorStatus = entityInfo.BehaviorStatus,
                    ExpectedEvents = entityInfo.ExpectedEvents
                });
                return EventStatus.Consumed;
            }
            else
            if (eventHolder.Payload is DeleteField deleteField)
            {
                return await DeleteFieldAsync(eventHolder, deleteField.Name, behaviorContext);
            }
            else
            if (eventHolder is EventHolder<Reset> resetHolder)
            {
                Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': reset ({resetHolder.Payload.Mode}) received");
                Reset(resetHolder.Payload.Mode);
                if (resetHolder.Payload.Mode == ResetMode.Full)
                    await StateflowsSubscriber.ResetPublisherStateAfterCommitAsync(context, serviceProvider);
                return EventStatus.Consumed;
            }
            else
            if (eventHolder is EventHolder<Subscribe> subscribeHolder)
            {
                Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': subscription for {string.Join(", ", subscribeHolder.Payload.NotificationNames.Select(n => $"'{n}'"))} sent from '{subscribeHolder.Payload.BehaviorId.Name}:{subscribeHolder.Payload.BehaviorId.Instance}'");
                var subscribe = subscribeHolder.Payload;
                await StateflowsSubscriber.HandleSubscriptionAsync(context, subscribe, serviceProvider);
                return EventStatus.Consumed;
            }
            else
            if (eventHolder is EventHolder<Unsubscribe> unsubscribeHolder)
            {
                Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': unsubscription for {string.Join(", ", unsubscribeHolder.Payload.NotificationNames.Select(n => $"'{n}'"))} sent from '{unsubscribeHolder.Payload.BehaviorId.Name}:{unsubscribeHolder.Payload.BehaviorId.Instance}'");
                var unsubscribe = unsubscribeHolder.Payload;
                await StateflowsSubscriber.HandleUnsubscriptionAsync(context, unsubscribe, serviceProvider);
                return EventStatus.Consumed;
            }
            else
            if (QueryContract.ResultTypes(eventType).Length != 0)
            {
                if (registration.Model.Queries.TryGetValue(eventType, out var queryModel))
                {
                    try
                    {
                        eventHolder.Respond(await queryModel.InvokeAsync(context.Values, inspection, eventHolder.BoxedPayload));
                        return EventStatus.Consumed;
                    }
                    catch (Exception ex)
                    {
                        context.ExecutionExceptions.Enqueue(ex);
                        Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': query '{eventType.Name}' threw exception: {ex}");
                        return EventStatus.Failed;
                    }
                }
                return EventStatus.NotConsumed;
            }
            else
            if (registration.Model.Mutations.TryGetValue(eventHolder.Payload is Payload mutationPayload ? mutationPayload.Name : Event.GetName(eventType), out var mutationModel) && mutationModel != null)
            {   
                Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': mutation '{mutationModel.Key}' received, processing");
                try
                {
                    await mutationModel.InvokeAsync(context.Values, behaviorContext, inspection, eventHolder.Payload);
                }
                catch (Exception ex)
                {
                    context.ExecutionExceptions.Enqueue(ex);
                    Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': mutation '{mutationModel.Key}' threw exception: {ex}");
                    return EventStatus.Failed;
                }

                Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': mutation '{mutationModel.Key}' processed successfully");
                return EventStatus.Consumed;
            }
            else
            if (eventType.IsSubclassOfRawGeneric(typeof(ProjectionRequest<>)))
            {
                var projectionType = eventType.GenericTypeArguments[0];
                Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': projection '{Event.GetName(projectionType)}' request received, processing");
                if (registration.Model.Projections.TryGetValue(projectionType, out var projectionModel) && projectionModel != null)
                {
                    try
                    {
                        var projection = await projectionModel.InvokeAsync(context.Values, inspection);
                        eventHolder.Respond(projectionModel.CreateResponse(projection));
                        Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': projection '{Event.GetName(projectionType)}' request processed successfully");
                    }
                    catch (Exception ex)
                    {
                        context.ExecutionExceptions.Enqueue(ex);
                        Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': projection '{Event.GetName(projectionType)}' threw exception: {ex}");
                        return EventStatus.Failed;
                        // Respond with null to indicate error
                        // eventHolder.Respond(((object?)null).ToTypedEventHolder());
                    }
                    
                    return EventStatus.Consumed;
                }
            }


            else
            if (eventType.IsGenericType && eventType.GetGenericTypeDefinition() == typeof(AppendField<>))
            {
                var name = (string)eventType.GetProperty(nameof(AppendField<object>.Name))!.GetValue(eventHolder.BoxedPayload)!;
                var value = eventType.GetProperty(nameof(AppendField<object>.Value))!.GetValue(eventHolder.BoxedPayload);
                object? collection;
                if (name != null && name.IndexOfAny(['.', '[']) >= 0)
                {
                    if (!EntityFieldPath.TryResolve(name, registration.Model, context.Values, true, out var path, out var error))
                    {
                        Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': {error}");
                        return EventStatus.Failed;
                    }
                    collection = path!.GetValue();
                }
                else if (name != null && registration.Model.Fields.TryGetValue(name, out var field))
                    context.Values.TryGetValue(field.Name.GetFieldKey(), out collection);
                else
                    return EventStatus.Failed;
                if (collection is not System.Collections.IList list)
                    return EventStatus.Rejected;
                return await WriteFieldPathAsync(eventHolder, $"{name}[{list.Count}]", eventType.GenericTypeArguments[0], value, behaviorContext);
            }
            else
            if (eventType.IsGenericType && eventType.GetGenericTypeDefinition() == typeof(FieldState<>))
            {
                var fieldValueType = eventType.GenericTypeArguments[0];
                var payload = eventHolder.BoxedPayload;

                var (fsNameProp, fsValueProp) = FieldStateReadAccessors.GetOrAdd(eventType, t => (
                    t.GetProperty(nameof(FieldState<object>.Name))!,
                    t.GetProperty(nameof(FieldState<object>.Value))!
                ));
                var name = (string)fsNameProp.GetValue(payload)!;
                var value = fsValueProp.GetValue(payload);

                Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': FieldState write for field '{name}' received");

                if (name != null && name.IndexOfAny(['.', '[']) >= 0)
                    return await WriteFieldPathAsync(eventHolder, name, fieldValueType, value, behaviorContext);

                var field = registration.Model.Fields.Values
                    .FirstOrDefault(f => f.Name == name && f.ValueType == fieldValueType);

                if (field == null)
                    return EventStatus.Failed;

                if (!field.Access.HasFlag(FieldAccess.Set))
                    return EventStatus.Rejected;
                if (!EntityFieldAccess.TryPrepareWrite(field.ValueType, value, field.StructuredSchema, out value))
                    return EventStatus.Rejected;

                try
                {
                    await field.ObserveSetAsync(context.Values, value, inspection, async () =>
                    {
                        var oldValues = GetTrackedFieldValuesSnapshot();
                        context.Values[field.Name.GetFieldKey()] = value!;
                        var newValues = GetTrackedFieldValuesSnapshot();
                        var changedFieldNames = GetChangedFieldNames(oldValues, newValues);
                        if (changedFieldNames.Count != 0)
                        {
                            var allChangedFields = await EntityContextValues.StabilizeComputedFieldsAsync(registration.Model, context.Values, inspection, changedFieldNames);
                            await EntityContextValues.RefreshDependentProjectionsAsync(registration.Model, context.Values, behaviorContext, inspection, allChangedFields);
                        }
                    });

                    Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': FieldState write for field '{name}' processed successfully");
                }
                catch (Exception ex)
                {
                    context.ExecutionExceptions.Enqueue(ex);
                    Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': FieldState write for field '{name}' threw exception: {ex}");
                    return EventStatus.Failed;
                }

                return EventStatus.Consumed;
            }
            else
            if (eventType.IsGenericType && eventType.GetGenericTypeDefinition() == typeof(FieldStateRequest<>))
            {
                var fieldValueType = eventType.GenericTypeArguments[0];
                var payload = eventHolder.BoxedPayload;

                var fsrNameProp = FieldStateRequestNameProps.GetOrAdd(
                    eventType,
                    t => t.GetProperty(nameof(FieldStateRequest<object>.Name))!);
                var name = (string)fsrNameProp.GetValue(payload)!;

                Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': FieldStateRequest read for field '{name}' received");

                if (name != null && name.IndexOfAny(['.', '[']) >= 0)
                    return ReadFieldPath(eventHolder, name, fieldValueType);

                var field = registration.Model.Fields.Values
                    .FirstOrDefault(f => f.Name == name && f.ValueType == fieldValueType);

                if (field == null)
                    return EventStatus.Failed;

                if (!(EntityFieldSchema.IsCollection(field.ValueType)
                    ? field.CollectionAccess.HasFlag(CollectionFieldAccess.Get)
                    : field.Access.HasFlag(FieldAccess.Get)))
                    return EventStatus.Rejected;

                var fieldKey = field.Name.GetFieldKey();
                var fieldValue = context.Values.TryGetValue(fieldKey, out var stored) ? stored : null;
                if (fieldValue is EntityValueData nested)
                    fieldValue = EntityValue.Create(fieldValueType, nested, readOnly: false);
                fieldValue = EntityFieldAccess.FilterRead(fieldValueType, fieldValue, field.StructuredSchema);

                // Coerce the stored value to the declared field type (e.g. Int64→Int32 after JSON round-trip)
                if (fieldValue != null && fieldValue.GetType() != fieldValueType)
                {
                    try
                    {
                        var targetType = Nullable.GetUnderlyingType(fieldValueType) ?? fieldValueType;
                        if (!targetType.IsInstanceOfType(fieldValue))
                        {
                            fieldValue = targetType.IsEnum
                                ? fieldValue is string enumName
                                    ? Enum.Parse(targetType, enumName, ignoreCase: true)
                                    : Enum.ToObject(targetType, fieldValue)
                                : Convert.ChangeType(fieldValue, targetType);
                        }
                    }
                    catch { /* leave as-is; SetValue will surface a clear error if incompatible */ }
                }

                var responseInfo = FieldStateResponseBuilders.GetOrAdd(fieldValueType, BuildFieldStateResponseInfo);
                var response = responseInfo.Factory();
                responseInfo.NameProp.SetValue(response, name);
                responseInfo.ValueProp.SetValue(response, fieldValue);

                eventHolder.Respond(response.ToTypedEventHolder());
                Trace.WriteLine($"⦗→s⦘ Entity '{context.Id.Name}:{context.Id.Instance}': FieldStateRequest read for field '{name}' processed successfully");

                return EventStatus.Consumed;
            }

            return EventStatus.NotConsumed;
        }

        private async Task<EventStatus> DeleteFieldAsync<TEvent>(EventHolder<TEvent> eventHolder, string name, BehaviorContext behaviorContext)
        {
            try
            {
                if (string.IsNullOrEmpty(name))
                {
                    Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': field deletion requires a field name.");
                    return EventStatus.Failed;
                }

                EntityFieldPath? path = null;
                Models.FieldModel? field = null;
                if (name.IndexOfAny(['.', '[']) >= 0)
                {
                    if (!EntityFieldPath.TryResolve(name, registration.Model, context.Values, true, out path, out var error))
                    {
                        Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': {error}");
                        return EventStatus.Failed;
                    }
                    if (!path!.Exists)
                    {
                        Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': field deletion target '{name}' does not exist.");
                        return EventStatus.Failed;
                    }
                    if (path.Indexed)
                    {
                        if (!path.CanDeleteElement || !path.CollectionAccess.HasFlag(CollectionFieldAccess.Delete))
                            return EventStatus.Rejected;
                    }
                    else if (!path.CanWrite || !path.Access.HasFlag(FieldAccess.Delete))
                        return EventStatus.Rejected;
                }
                else
                {
                    if (!registration.Model.Fields.TryGetValue(name, out field))
                    {
                        Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': field deletion target '{name}' is not registered.");
                        return EventStatus.Failed;
                    }
                    if (!field.Access.HasFlag(FieldAccess.Delete) || field.IsComputed ||
                        EntityFieldSchema.IsCollection(field.ValueType))
                        return EventStatus.Rejected;
                }

                if (path == null || !path.Indexed)
                {
                    var validation = path == null
                        ? await field!.ValidateAsync(null, context.Values, serviceProvider)
                        : await (Task<EventValidation>)ValidatePathValueMethod.MakeGenericMethod(path.ValueType)
                            .Invoke(null, [null, path.ValidationProperty, path.Owner, serviceProvider, name])!;
                    if (!validation.IsValid)
                    {
                        eventHolder.Validation = validation;
                        Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': invalid field deletion '{name}': {string.Join("; ", validation.ValidationResults.Select(result => result.ErrorMessage))}");
                        return EventStatus.Invalid;
                    }
                }

                async Task DeleteAndRefresh()
                {
                    var oldValues = GetTrackedFieldValuesSnapshot();
                    if (path == null)
                        context.Values[field!.Name.GetFieldKey()] = null!;
                    else if (path.Indexed)
                        path.DeleteElement();
                    else
                        path.SetValue(null);
                    var changed = GetChangedFieldNames(oldValues, GetTrackedFieldValuesSnapshot());
                    if (changed.Count != 0)
                    {
                        var allChanged = await EntityContextValues.StabilizeComputedFieldsAsync(registration.Model, context.Values, inspection, changed);
                        await EntityContextValues.RefreshDependentProjectionsAsync(registration.Model, context.Values, behaviorContext, inspection, allChanged);
                    }
                }
                var root = path?.Root ?? field!;
                if (path?.Indexed == true)
                    await root.ObserveCollectionChangeAsync(context.Values, name, path.ValueType, null, CollectionChangeKind.Delete, inspection, DeleteAndRefresh);
                else
                    await root.ObserveDeleteAsync(context.Values, name, inspection, DeleteAndRefresh);
                return EventStatus.Consumed;
            }
            catch (Exception ex)
            {
                context.ExecutionExceptions.Enqueue(ex);
                Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': field deletion '{name}' threw exception: {ex}");
                return EventStatus.Failed;
            }
        }

        private async Task<EventStatus> WriteFieldPathAsync<TEvent>(EventHolder<TEvent> eventHolder, string name,
            Type valueType, object? value, BehaviorContext behaviorContext)
        {
            try
            {
                if (!EntityFieldPath.TryResolve(name, registration.Model, context.Values, true, out var path, out var error))
                {
                    Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': {error}");
                    return EventStatus.Failed;
                }
                if (path!.ValueType != valueType)
                    return EventStatus.Failed;
                if (!path.CanWrite || (path.Indexed
                    ? !path.CollectionAccess.HasFlag(path.Exists ? CollectionFieldAccess.Update : CollectionFieldAccess.Insert)
                    : !path.Access.HasFlag(FieldAccess.Set)))
                    return EventStatus.Rejected;
                if (!EntityFieldAccess.TryPrepareWrite(path.ValueType, value, path.StructuredSchema, out value))
                    return EventStatus.Rejected;

                var validation = await (Task<EventValidation>)ValidatePathValueMethod.MakeGenericMethod(valueType)
                    .Invoke(null, [value, path.ValidationProperty, path.Owner, serviceProvider, name])!;
                if (!validation.IsValid)
                {
                    eventHolder.Validation = validation;
                    Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': invalid field '{name}': {string.Join("; ", validation.ValidationResults.Select(result => result.ErrorMessage))}");
                    return EventStatus.Invalid;
                }

                Task ObserveSet() => path.Root.ObservePathSetAsync(context.Values, name, valueType, value, inspection, async () =>
                {
                    var oldValues = GetTrackedFieldValuesSnapshot();
                    path.SetValue(value);
                    var changed = GetChangedFieldNames(oldValues, GetTrackedFieldValuesSnapshot());
                    if (changed.Count != 0)
                    {
                        var allChanged = await EntityContextValues.StabilizeComputedFieldsAsync(registration.Model, context.Values, inspection, changed);
                        await EntityContextValues.RefreshDependentProjectionsAsync(registration.Model, context.Values, behaviorContext, inspection, allChanged);
                    }
                });
                if (path.Indexed)
                    await path.Root.ObserveCollectionChangeAsync(context.Values, name, valueType, value,
                        path.Exists ? CollectionChangeKind.Update : CollectionChangeKind.Insert, inspection, ObserveSet);
                else
                    await ObserveSet();
                return EventStatus.Consumed;
            }
            catch (Exception ex)
            {
                context.ExecutionExceptions.Enqueue(ex);
                Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': field write '{name}' threw exception: {ex}");
                return EventStatus.Failed;
            }
        }

        private EventStatus ReadFieldPath<TEvent>(EventHolder<TEvent> eventHolder, string name, Type valueType)
        {
            try
            {
                if (!EntityFieldPath.TryResolve(name, registration.Model, context.Values, false, out var path, out var error))
                {
                    Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': {error}");
                    return EventStatus.Failed;
                }
                if (path!.ValueType != valueType)
                    return EventStatus.Failed;
                if (!path.Exists)
                    return EventStatus.Failed;
                if (!(path.Indexed || EntityFieldSchema.IsCollection(path.ValueType)
                    ? path.CollectionAccess.HasFlag(CollectionFieldAccess.Get)
                    : path.Access.HasFlag(FieldAccess.Get)))
                    return EventStatus.Rejected;

                var responseInfo = FieldStateResponseBuilders.GetOrAdd(valueType, BuildFieldStateResponseInfo);
                var response = responseInfo.Factory();
                responseInfo.NameProp.SetValue(response, name);
                responseInfo.ValueProp.SetValue(response, EntityFieldAccess.FilterRead(valueType, path.GetValue(), path.StructuredSchema));
                eventHolder.Respond(response.ToTypedEventHolder());
                return EventStatus.Consumed;
            }
            catch (Exception ex)
            {
                context.ExecutionExceptions.Enqueue(ex);
                Trace.WriteLine($"Entity '{context.Id.Name}:{context.Id.Instance}': field read '{name}' threw exception: {ex}");
                return EventStatus.Failed;
            }
        }
    }
}
