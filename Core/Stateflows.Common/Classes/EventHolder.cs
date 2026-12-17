using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Stateflows.Common.Interfaces;

namespace Stateflows.Common
{
    /// <summary>Provides the transport envelope and delivery metadata for an event payload.</summary>
    /// <remarks>
    /// Identity, retention, time-to-live, send time and sender are read from <see cref="Headers"/>.
    /// Persisted envelopes must contain these headers; separate legacy metadata fields are not restored.
    /// </remarks>
    public abstract class EventHolder
    {
        private Dictionary<string, object> headers = [];
        private static readonly JsonSerializerOptions headerJsonOptions = new() { PropertyNameCaseInsensitive = true };

        /// <summary>Gets the identifier stored in the event-id header.</summary>
        public Guid Id
        {
            get
            {
                if (!Headers.TryGetValue(EventHeaderNames.EventId, out var value))
                    return Guid.Empty;

                if (value is Guid id)
                    return id;

                if (value is string text && Guid.TryParse(text, out id))
                    return id;
                if (value is JsonElement element && element.ValueKind == JsonValueKind.String && element.TryGetGuid(out id))
                    return id;

                throw new InvalidOperationException($"Header '{EventHeaderNames.EventId}' must contain a GUID.");
            }
        }

        /// <summary>Gets the event name represented by this envelope.</summary>
        public abstract string Name { get; }

        /// <summary>Gets or sets headers attached to this delivery.</summary>
        public Dictionary<string, object> Headers
        {
            get => headers;
            set
            {
                var existingEventId = headers.ContainsKey(EventHeaderNames.EventId)
                    ? Id
                    : (Guid?)null;
                headers = value ?? [];
                if (!headers.ContainsKey(EventHeaderNames.EventId) && existingEventId.HasValue)
                    headers[EventHeaderNames.EventId] = existingEventId.Value;
            }
        }

        internal EventHolder CopyForDispatch()
        {
            var copy = (EventHolder)MemberwiseClone();
            copy.headers = new Dictionary<string, object>(headers);
            return copy;
        }

        internal EventHolder CopyForNotificationDelivery()
        {
            var copy = CopyForDispatch();
            copy.Headers[EventHeaderNames.DeliveryId] = Guid.NewGuid();
            return copy;
        }
        
        /// <summary>Gets the delivery time-to-live in seconds from the headers.</summary>
        [JsonIgnore]
        public int TimeToLive => EventHeaderValues.GetInt32(Headers, EventHeaderNames.TimeToLive);
        
        /// <summary>Gets whether this event is retained by the notification store.</summary>
        [JsonIgnore]
        public bool Retained => EventHeaderValues.IsEnabled(Headers, EventHeaderNames.Retain);

        /// <summary>Gets the send time from the headers, or the default date when absent.</summary>
        [JsonIgnore]
        public DateTime SentAt
        {
            get
            {
                if (!Headers.TryGetValue(EventHeaderNames.SentAt, out var value))
                    return default;
                if (value is DateTime sentAt)
                    return sentAt;
                if (value is string text && DateTime.TryParse(text, CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out sentAt))
                    return sentAt;
                if (value is JsonElement element && element.ValueKind == JsonValueKind.String && element.TryGetDateTime(out sentAt))
                    return sentAt;
                throw new InvalidOperationException($"Header '{EventHeaderNames.SentAt}' must contain a date and time.");
            }
        }

        /// <summary>Gets the sending behavior identifier from the headers, when available.</summary>
        [JsonIgnore]
        public BehaviorId? SenderId
        {
            get
            {
                if (!Headers.TryGetValue(EventHeaderNames.SenderId, out var value))
                    return null;
                if (value is BehaviorId senderId)
                    return senderId;
                if (value is JObject jsonObject)
                    return jsonObject.ToObject<BehaviorId>();
                if (value is JsonElement element && element.ValueKind == JsonValueKind.Object)
                    return element.Deserialize<BehaviorId>(headerJsonOptions);
                throw new InvalidOperationException($"Header '{EventHeaderNames.SenderId}' must contain a behavior identifier.");
            }
        }

        /// <summary>Gets or sets the validation result for the current delivery.</summary>
        /// <remarks>The result includes payload validation performed before the event is processed.</remarks>
        [JsonIgnore]
        public EventValidation Validation { get; set; } = new EventValidation(true);

        private object boxedPayload;

        /// <summary>Gets the payload boxed as an object.</summary>
        [JsonIgnore]
        public object BoxedPayload => boxedPayload ??= GetBoxedPayload();

        /// <summary>Returns the payload boxed as an object.</summary>
        /// <returns>The payload value.</returns>
        protected abstract object GetBoxedPayload();

        /// <summary>Gets the CLR type of the event payload.</summary>
        [JsonIgnore]
        public Type PayloadType => GetPayloadType();

        /// <summary>Returns the declared CLR type of the event payload.</summary>
        /// <returns>The payload type.</returns>
        protected abstract Type GetPayloadType();

        /// <summary>Passes this envelope to an executor for delivery.</summary>
        /// <param name="executor">The executor that performs event processing.</param>
        /// <returns>The resulting event status.</returns>
        public abstract Task<EventStatus> ExecuteAsync(IStateflowsExecutor executor);

        /// <summary>Processes the event for a behavior as part of an engine execution.</summary>
        /// <param name="engine">The engine processing the event.</param>
        /// <param name="id">The target behavior identifier.</param>
        /// <param name="exceptions">The collection used to report processing exceptions.</param>
        /// <param name="responses">The request-response envelope map used during processing.</param>
        /// <returns>The resulting event status.</returns>
        public abstract Task<EventStatus> ProcessEventAsync(IStateflowsEngine engine, BehaviorId id, List<Exception> exceptions, Dictionary<object, EventHolder> responses);
        
        /// <summary>Sends this event through a behavior handle.</summary>
        /// <param name="behavior">The behavior receiving the event.</param>
        /// <param name="headers">Optional delivery headers.</param>
        /// <returns>The send result.</returns>
        public abstract Task<SendResult> SendAsync(IBehavior behavior, IDictionary<string, object> headers = null);

        /// <summary>Delivers this envelope to a typed notification handler.</summary>
        /// <param name="handler">The handler receiving the notification.</param>
        /// <returns>A task that completes when the handler has processed it.</returns>
        public abstract Task NotifyAsync(ITypedNotificationHandler handler);

        /// <summary>Validates the payload with a validator and collects validation results.</summary>
        /// <param name="validator">The validator to run.</param>
        /// <param name="validationResults">The list to which validation errors are added.</param>
        /// <returns><see langword="true"/> when the payload passes validation.</returns>
        protected abstract Task<bool> InternalValidateAsync(IStateflowsValidator validator, List<ValidationResult> validationResults);
        
        /// <summary>Validates the payload using the supplied validators and updates <see cref="Validation"/>.</summary>
        /// <param name="validators">Validators to run against the payload.</param>
        /// <returns>The aggregate validation result.</returns>
        public async Task<EventValidation> ValidateAsync(IStateflowsValidator[] validators)
        {
            var validationResults = new List<ValidationResult>();
            var isValid = true;
            
            if (!PayloadType.IsClass) return Validation = new EventValidation(true, validationResults);
            
            foreach (var validator in validators)
            {
                if (!await InternalValidateAsync(validator, validationResults))
                {
                    isValid = false;
                }
            }

            return Validation = new EventValidation(isValid, validationResults);
        }
    }

    /// <summary>An event envelope that retains the payload's compile-time type.</summary>
    /// <typeparam name="TEvent">The payload type.</typeparam>
    public sealed class EventHolder<TEvent> : EventHolder
    {
        private string name;

        /// <summary>Gets the payload's declared name, or the standard event name for the payload type.</summary>
        public override string Name => Payload is Payload payload
            ? payload.Name
            : name ??= Event<TEvent>.Name;

        /// <summary>Gets or sets the event payload.</summary>
        public TEvent Payload { get; set; } = default;

        /// <inheritdoc />
        protected override object GetBoxedPayload()
            => Payload;

        /// <inheritdoc />
        protected override Type GetPayloadType()
            => typeof(TEvent);

        /// <inheritdoc />
        public override bool Equals(object obj)
            => obj is EventHolder holder && holder.Id == Id;

        /// <inheritdoc />
        public override int GetHashCode()
            => Id.GetHashCode();

        /// <inheritdoc />
        [DebuggerHidden]
        public override Task<EventStatus> ExecuteAsync(IStateflowsExecutor executor)
            => executor.DoProcessAsync(this);

        /// <inheritdoc />
        [DebuggerHidden]
        public override Task<EventStatus> ProcessEventAsync(IStateflowsEngine engine, BehaviorId id, List<Exception> exceptions, Dictionary<object, EventHolder> responses)
            => engine.ProcessEventAsync(id, this, exceptions, responses);

        /// <inheritdoc />
        public override Task<SendResult> SendAsync(IBehavior behavior, IDictionary<string, object> headers = null)
            => behavior.SendAsync(this, headers);

        /// <inheritdoc />
        public override Task NotifyAsync(ITypedNotificationHandler handler)
            => handler.HandleNotificationAsync(this);

        /// <inheritdoc />
        protected override Task<bool> InternalValidateAsync(IStateflowsValidator validator,
            List<ValidationResult> validationResults)
            => validator.ValidateAsync(Payload, validationResults);
    }
}
