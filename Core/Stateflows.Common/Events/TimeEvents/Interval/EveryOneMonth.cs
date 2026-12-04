using System;

namespace Stateflows.Common
{
    /// <summary>Schedules the event at the first day of the next month.</summary>
    public sealed class EveryOneMonth : IntervalEvent
    {
        /// <inheritdoc />
        protected sealed override DateTime GetIntervalStart(DateTime startedAt)
        {
            return new DateTime(startedAt.Year, startedAt.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
        }

        /// <inheritdoc />
        protected sealed override TimeSpan Interval => TimeSpan.Zero;
    }
}
