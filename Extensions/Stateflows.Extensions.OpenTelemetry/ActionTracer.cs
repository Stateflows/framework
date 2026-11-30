using System;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using TracingActivity = System.Diagnostics.Activity;
using Microsoft.Extensions.Logging;
using Stateflows.Actions;
using Stateflows.Actions.Context.Interfaces;
using Stateflows.Common;
using Stateflows.Extensions.OpenTelemetry.Headers;

namespace Stateflows.Extensions.OpenTelemetry
{
    /// <summary>Creates diagnostic activities for action event processing and failures.</summary>
    /// <param name="logger">The logger used to report action processing outcomes.</param>
    public class ActionTracer(ILogger<ActivityTracer> logger) : global::Stateflows.Common.Classes.BehaviorInterceptor, IActionExceptionHandler
    {
        private bool Skip = false;
        
        private TracingActivity? EventProcessingActivity;
        
        // public void AfterHydrate(IActionDelegateContext context)
        // { }
        //
        // public void BeforeDehydrate(IActionDelegateContext context)
        // { }
        
        /// <inheritdoc/>
        public override async Task<EventStatus> ProcessEventAsync<TEvent>(global::Stateflows.Common.Context.Interfaces.IEventContext<TEvent> context, Func<Task<EventStatus>> next)
        {
            Before(context);

            var status = EventStatus.Failed;
            try
            {
                return status = await next();
            }
            catch (Exception exception)
            {
                if (!Skip && EventProcessingActivity != null)
                {
                    EventProcessingActivity.SetTag("EventStatus", EventStatus.Failed);
                    StopProcessingAction(context, EventStatus.Failed, exception);
                }
                throw;
            }
            finally
            {
                After(context, status);
            }

            void Before(global::Stateflows.Common.Context.Interfaces.IEventContext<TEvent> context)
            {
                var noTracing = context.Headers != null &&
                    EventHeaderValues.IsEnabled(context.Headers, EventHeaderNames.NoTracing);

                Skip = noTracing;

                if (!noTracing)
                {
                    var activityHeader = context.Headers == null ? null :
                        EventHeaderValues.Get<ActivityHeader>(context.Headers, EventHeaderNames.OpenTelemetryActivity);
                    if (activityHeader != null)
                    {
                        EventProcessingActivity = StateMachineTracer.Source.StartActivity(
                            $"Action '{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}' processing '{Event.GetName(context.Event).ToShortName()}'",
                            ActivityKind.Internal,
                            parentContext: activityHeader.ActivityContext
                        );
                    }

                    EventProcessingActivity ??= StateMachineTracer.Source.StartActivity(
                        $"Action '{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}' processing '{Event.GetName(context.Event).ToShortName()}'"
                    );

                    EventProcessingActivity?.AddTag("ActionId", $"{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}");
                    EventProcessingActivity?.AddTag("Event", Event.GetName(context.Event).ToShortName());

                    logger.LogTrace(
                        message: "Action '{ActionId}' received event '{Event}', processing",
                        $"{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}",
                        Event.GetName(context.Event).ToShortName()
                    );
                }

            }

            void After(global::Stateflows.Common.Context.Interfaces.IEventContext<TEvent> context, EventStatus eventStatus)
            {
                if (!Skip)
                {
                    if (eventStatus != EventStatus.Failed)
                    {
                        StopProcessingAction(context, eventStatus);
                    }
                }

                EventProcessingActivity?.AddTag("EventStatus", eventStatus);
            }
        }

        private void StopProcessingAction<TEvent>(global::Stateflows.Common.Context.Interfaces.IEventContext<TEvent> context, EventStatus eventStatus, Exception exception = null!)
        {
            if (exception == null!)
            {
                logger.LogTrace(
                    message: "Action '{ActionId}' processed event '{Event}' with result '{EventStatus}'",
                    $"{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}",
                    context.ExecutionTrigger is { } trigger ? Event.GetName(trigger).ToShortName() : context.ExecutionMode.ToString(),
                    eventStatus
                );
            }
            else
            {
                logger.LogError(
                    message: "Action '{ActionId}' failed to process event '{Event}'",
                    exception: exception,
                    args: new object[]
                    {
                        $"{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}",
                        context.ExecutionTrigger is { } trigger ? Event.GetName(trigger).ToShortName() : context.ExecutionMode.ToString()
                    }
                );

                EventProcessingActivity?.SetStatus(ActivityStatusCode.Error);
            }

            if (EventProcessingActivity != null)
            {
                EventProcessingActivity.Stop();
                EventProcessingActivity.DisplayName += $": {eventStatus.ToString()}";
                EventProcessingActivity = null;
            }
        }

        /// <inheritdoc/>
        public Task<bool> OnActionExceptionAsync(IActionDelegateContext context, Exception exception)
        {
            if (Skip) return Task.FromResult(false);

            StopProcessingActivity(context, EventStatus.Failed, exception);
            EventProcessingActivity?.SetStatus(ActivityStatusCode.Error);

            return Task.FromResult(false);
        }

        private void StopProcessingActivity(IActionDelegateContext context, EventStatus eventStatus, Exception exception = null!)
        {
            if (exception == null!)
            {
                logger.LogTrace(
                    message: "Action '{ActionId}' processed event '{Event}' with result '{EventStatus}'",
                    $"{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}",
                    context.ExecutionTrigger is { } trigger ? Event.GetName(trigger).ToShortName() : context.ExecutionMode.ToString(),
                    eventStatus
                );
            }
            else
            {
                logger.LogError(
                    message: "Action '{ActionId}' failed to process event '{Event}'",
                    exception: exception,
                    args: new object[]
                    {
                        $"{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}",
                        context.ExecutionTrigger is { } trigger ? Event.GetName(trigger).ToShortName() : context.ExecutionMode.ToString()
                    }
                );

                EventProcessingActivity?.SetStatus(ActivityStatusCode.Error);
            }

            if (EventProcessingActivity != null)
            {
                EventProcessingActivity.Stop();
                EventProcessingActivity.DisplayName += $": {eventStatus.ToString()}";
                EventProcessingActivity = null;
            }
        }
    }
}