using System;
using System.Threading;
using Stateflows.Common.Utilities;
using Stateflows.Entities;

namespace Stateflows.Common.Engine
{
    internal sealed class LegacyExecutionScope : IDisposable
    {
        private static readonly AsyncLocal<LegacyExecutionScope?> current = new();
        private readonly LegacyExecutionScope? previous;
        private readonly System.Action afterExecute;
        private bool afterExecuted;

        public static LegacyExecutionScope? Current => current.Value;
        public BehaviorId Id { get; }
        public EventHolder Event { get; }
        public CancellationToken LockLost { get; set; }

        public LegacyExecutionScope(BehaviorId id, EventHolder @event, System.Action afterExecute)
        {
            Id = id;
            Event = @event;
            this.afterExecute = afterExecute;
            previous = current.Value;
            current.Value = this;
        }

        public bool CanDeduplicate =>
            Event.BoxedPayload is not BehaviorOutput &&
            !EventHeaderValues.IsEnabled(Event.Headers, EventHeaderNames.NoDeduplication) &&
            !Attribute.IsDefined(Event.PayloadType, typeof(NoDeduplicationAttribute)) &&
            QueryContract.ResultTypes(Event.PayloadType).Length == 0;

        public void AfterExecute()
        {
            if (afterExecuted)
                return;
            afterExecuted = true;
            afterExecute();
        }

        public void Dispose() => current.Value = previous;
    }
}
