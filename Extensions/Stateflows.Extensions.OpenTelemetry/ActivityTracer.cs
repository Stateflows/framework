using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Microsoft.Extensions.Logging;
using TracingActivity = System.Diagnostics.Activity;
using Stateflows.Common;
using Stateflows.Activities;
using Stateflows.Activities.Context.Interfaces;
using Stateflows.Extensions.OpenTelemetry.Headers;

namespace Stateflows.Extensions.OpenTelemetry
{
    /// <summary>Creates diagnostic activities for activity, node, and flow execution callbacks.</summary>
    /// <param name="logger">The logger used to report activity processing outcomes.</param>
    public class ActivityTracer(ILogger<ActivityTracer> logger) : global::Stateflows.Common.Classes.BehaviorInterceptor, IActivityObserver, IActivityExceptionHandler
    {
        public Task OnActionAsync(IActivityActionObservationContext context, Func<Task> next) => next();
        public Task OnPredicateAsync(IActivityPredicateObservationContext predicateContext, Func<Task<bool>> next) => next();

        private bool Skip = false;

        private TracingActivity? EventProcessingActivity;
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
                    StopProcessingActivity(context, EventStatus.Failed, exception);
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
                            $"Activity '{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}' processing '{Event.GetName(context.Event).ToShortName()}'",
                            ActivityKind.Internal,
                            parentContext: activityHeader.ActivityContext
                        );
                    }

                    EventProcessingActivity ??= StateMachineTracer.Source.StartActivity(
                        $"Activity '{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}' processing '{Event.GetName(context.Event).ToShortName()}'"
                    );

                    EventProcessingActivity?.AddTag("ActivityId", $"{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}");
                    EventProcessingActivity?.AddTag("Event", Event.GetName(context.Event).ToShortName());

                    logger.LogTrace(
                        message: "Activity '{ActivityId}' received event '{Event}', processing",
                        $"{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}",
                        Event.GetName(context.Event).ToShortName()
                    );
                }

            }

            void After(global::Stateflows.Common.Context.Interfaces.IEventContext<TEvent> context, EventStatus eventStatus)
            {
                lock (ExecutionActivities)
                {
                    ExecutionActivities.Clear();
                }

                EventProcessingActivity?.AddTag("EventStatus", eventStatus);

                lock (FlowActivationActivities)
                {
                    FlowActivationActivities.Clear();
                    // NodeIncomingFlowsActivities.Clear();
                }

                if (!Skip)
                {
                    if (eventStatus != EventStatus.Failed)
                    {
                        StopProcessingActivity(context, eventStatus);
                    }
                }
            }
        }

        private void StopProcessingActivity(IBehaviorActionContext context, EventStatus eventStatus, Exception exception = null!)
        {
            if (exception == null!)
            {
                logger.LogTrace(
                    message: "Activity '{ActivityId}' processed event '{Event}' with result '{EventStatus}'",
                    $"{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}",
                    context.ExecutionTrigger is { } trigger ? Event.GetName(trigger).ToShortName() : context.ExecutionMode.ToString(),
                    eventStatus
                );
            }
            else
            {
                logger.LogError(
                    message: "Activity '{ActivityId}' failed to process event '{Event}'",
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

        private Activity? InitializerActivity;
        private bool ImplicitInitialization;
        /// <inheritdoc/>
        public async Task OnActivityInitializeAsync(IActivityInitializationContext context, bool implicitInitialization, Func<Task<bool>> next)
        {
            Before(context, implicitInitialization);
            var result = await next();
            After(context, implicitInitialization, result);

            void Before(IActivityInitializationContext context, bool implicitInitialization)
            {
                ImplicitInitialization = implicitInitialization;
                if (Skip && !ImplicitInitialization) return;

                if (EventProcessingActivity == null)
                {
                    var activityHeader = context.Headers == null ? null :
                        EventHeaderValues.Get<ActivityHeader>(context.Headers, EventHeaderNames.OpenTelemetryActivity);
                    if (activityHeader != null)
                    {
                        InitializerActivity = StateMachineTracer.Source.StartActivity(
                            $"Activity '{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}' initialized{(ImplicitInitialization ? " implicitly" : "")}",
                            ActivityKind.Internal,
                            parentContext: activityHeader.ActivityContext
                        );
                    }

                    InitializerActivity ??= StateMachineTracer.Source.StartActivity(
                        $"Activity '{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}' initialized{(ImplicitInitialization ? " implicitly" : "")}"
                    );

                    EventProcessingActivity = InitializerActivity;
                }
                else
                {
                    var traceName = $"Activity initialized{(ImplicitInitialization ? " implicitly" : "")}";
                    InitializerActivity = StateMachineTracer.Source.StartActivity(traceName);
                }
            }

            void After(IActivityInitializationContext context, bool implicitInitialization, bool initialized)
            {
                if (Skip && !implicitInitialization) return;

                if (InitializerActivity != null)
                {
                    if (!initialized)
                    {
                        InitializerActivity.DisplayName =
                            $"Activity '{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}' not initialized";
                    }

                    InitializerActivity.Stop();
                }
            }
        }

        private Activity? FinalizerActivity;
        /// <inheritdoc/>
        public async Task OnActivityFinalizeAsync(IActivityFinalizationContext context, Func<Task> next)
        {
            Before(context);
            await next();
            After(context);

            void Before(IActivityFinalizationContext context)
            {
                if (Skip) return;

                if (EventProcessingActivity != null)
                {
                    FinalizerActivity = StateMachineTracer.Source.StartActivity(
                        $"Activity '{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}' finalized",
                        ActivityKind.Internal,
                        EventProcessingActivity.Context
                    );
                }

                FinalizerActivity ??= StateMachineTracer.Source.StartActivity(
                    $"Activity '{context.Behavior.Id.Name.ToShortName()}:{context.Behavior.Id.InstanceText}' finalized"
                );
            }

            void After(IActivityFinalizationContext context)
            {
                if (Skip) return;

                if (FinalizerActivity != null)
                {
                    FinalizerActivity.Stop();
                    FinalizerActivity = null;
                }
            }
        }

        private readonly Dictionary<string, TracingActivity> InitializationActivities = new Dictionary<string, TracingActivity>();
        /// <inheritdoc/>
        public async Task OnNodeInitializeAsync(IActivityNodeContext context, Func<Task> next)
        {
            Before(context);
            await next();
            After(context);

            void Before(IActivityNodeContext context)
            {
                var activity = StateMachineTracer.Source.StartActivity($"Node ({context.Node.Name.ToShortName()})");
                if (activity == null) return;
                lock (InitializationActivities)
                {
                    InitializationActivities.TryAdd(context.Node.Name, activity);
                }
            }

            void After(IActivityNodeContext context)
            {
                lock (InitializationActivities)
                {
                    if (InitializationActivities.TryGetValue(context.Node.Name, out var activity))
                    {
                        activity.DisplayName += " initialized";
                        activity.Stop();
                        InitializationActivities.Remove(context.Node.Name);
                    }
                }
            }
        }

        private readonly Dictionary<string, TracingActivity> FinalizationActivities = new Dictionary<string, TracingActivity>();
        /// <inheritdoc/>
        public async Task OnNodeFinalizeAsync(IActivityNodeContext context, Func<Task> next)
        {
            Before(context);
            await next();
            After(context);

            void Before(IActivityNodeContext context)
            {
                TracingActivity? parentActivity = null;
                lock (ExecutionActivities)
                {
                    ExecutionActivities.TryGetValue(context.Node.Name, out parentActivity);
                }

                var traceName = $"Node ({context.Node.Name.ToShortName()})";
                var activity = parentActivity == null
                    ? StateMachineTracer.Source.StartActivity(traceName)
                    : StateMachineTracer.Source.StartActivity(
                        traceName,
                        ActivityKind.Internal,
                        parentActivity.Context
                    );

                if (activity == null) return;
                lock (FinalizationActivities)
                {
                    FinalizationActivities.TryAdd(context.Node.Name, activity);
                }
            }

            void After(IActivityNodeContext context)
            {
                lock (FinalizationActivities)
                    if (FinalizationActivities.TryGetValue(context.Node.Name, out var activity))
                    {
                        activity.DisplayName += " finalized";
                        activity.Stop();
                        FinalizationActivities.Remove(context.Node.Name);
                    }
            }
        }

        private readonly Dictionary<string, TracingActivity> ActivationActivities = new Dictionary<string, TracingActivity>();
        private readonly List<string> ActivatedEventAcceptNodes = new List<string>();
        /// <inheritdoc/>
        public async Task OnNodeActivateAsync(IActivityNodeContext context, bool activated, Func<Task> next)
        {
            Before(context, activated);
            await next();
            After(context);

            void Before(IActivityNodeContext context, bool activated)
            {
                if (!activated)
                {
                    TracingActivity? parentActivity = null;
                    if (context.Node.TryGetCurrentFlow(out var flow))
                    {
                        var tokenName = flow.TokenNames.Count == 0 ? flow.TokenType.GetTokenName() : string.Join("|", flow.TokenNames);
                        var flowIdentifier = $"{flow.SourceNode.Name}-{tokenName}->{flow.TargetNode.Name}";
                        lock (FlowActivationActivities)
                        {
                            FlowActivationActivities.TryGetValue(flowIdentifier, out parentActivity);
                        }
                    }

                    var traceName = $"Node ({context.Node.Name.ToShortName()})";
                    var flowCount = context.Node.IncomingFlows.Count();
                    var activatedFlowCount = context.Node.IncomingFlows.Count(f => f.Activated);
                    traceName += $" omitted: {activatedFlowCount} of {flowCount} flows activated";

                    var activity = parentActivity != null
                        ? StateMachineTracer.Source.StartActivity(
                            traceName,
                            ActivityKind.Internal,
                            parentActivity.Context
                        )
                        : StateMachineTracer.Source.StartActivity(traceName);

                    if (activity == null) return;

                    lock (ActivationActivities)
                    {
                        ActivationActivities.TryAdd(context.Node.Name, activity);
                    }

                    return;
                }

                if (
                    context.Node.NodeType == NodeType.AcceptEventAction ||
                    context.Node.NodeType == NodeType.TimeEventAction
                )
                {
                    TracingActivity? parentActivity = null;
                    if (context.Node.IncomingFlows.Any() &&
                        context.Node.TryGetCurrentFlow(out var flow) &&
                        flow.TargetNode.Name == context.Node.Name
                    )
                    {
                        var tokenName = flow.TokenNames.Count == 0 ? flow.TokenType.GetTokenName() : string.Join("|", flow.TokenNames);
                        var flowIdentifier = $"{flow.SourceNode.Name}-{tokenName}->{flow.TargetNode.Name}";
                        lock (FlowActivationActivities)
                        {
                            FlowActivationActivities.TryGetValue(flowIdentifier, out parentActivity);
                        }
                    }

                    if (parentActivity == null && context.Node.TryGetParentNode(out var parentNode))
                    {
                        lock (InitializationActivities)
                        {
                            InitializationActivities.TryGetValue(parentNode.Name, out parentActivity);
                        }
                    }

                    // lock (ActivatedEventAcceptNodes)
                    // {
                    //     if (ActivatedEventAcceptNodes.Contains(context.Node.Name))
                    //     {
                            var traceName =
                                $"Node ({context.Node.Name.ToShortName()}) activated, awaiting for incoming event";

                            var activity = parentActivity != null
                                ? StateMachineTracer.Source.StartActivity(
                                    traceName,
                                    ActivityKind.Internal,
                                    parentActivity.Context
                                )
                                : StateMachineTracer.Source.StartActivity(traceName);

                            if (activity == null) return;

                            lock (ActivationActivities)
                            {
                                ActivationActivities.TryAdd(context.Node.Name, activity);
                            }

                            // activity?.Stop();

                            // ActivatedEventAcceptNodes.Remove(context.Node.Name);
                        }
                    // }

                    // lock (ActivatedEventAcceptNodes)
                    // {
                    //     ActivatedEventAcceptNodes.Add(context.Node.Name);
                    // }
                // }
            }

            void After(IActivityNodeContext context)
            {
                // TracingActivity? parentActivity = null;
                // if (context.Node.TryGetCurrentFlow(out var flow) && flow.SourceNode.Name == context.Node.Name)
                // {
                //     var flowIdentifier = $"{flow.SourceNode.Name}-{flow.TokenType.GetTokenName()}->{flow.TargetNode.Name}";
                //     lock (FlowActivationActivities)
                //     {
                //         FlowActivationActivities.TryGetValue(flowIdentifier, out parentActivity);
                //     }
                // }

                // if (
                //     context.Node.NodeType == NodeType.AcceptEventAction ||
                //     context.Node.NodeType == NodeType.TimeEventAction
                // )
                // {
                //     if (parentActivity == null && context.Node.TryGetParentNode(out var parentNode))
                //     {
                //         lock (InitializationActivities)
                //         {
                //             InitializationActivities.TryGetValue(parentNode.Name, out parentActivity);
                //         }
                //     }
                //
                //     lock (ActivatedEventAcceptNodes)
                //     {
                //         if (ActivatedEventAcceptNodes.Contains(context.Node.Name))
                //         {
                //             var traceName =
                //                 $"Node ({context.Node.Name.ToShortName()}) activated, awaiting for incoming event";
                //
                //             var activity = parentActivity != null
                //                 ? StateMachineTracer.Source.StartActivity(
                //                     traceName,
                //                     ActivityKind.Internal,
                //                     parentActivity.Context
                //                 )
                //                 : StateMachineTracer.Source.StartActivity(traceName);
                //
                //             activity?.Stop();
                //
                //             ActivatedEventAcceptNodes.Remove(context.Node.Name);
                //         }
                //     }
                // }

                lock (ActivationActivities)
                {
                    if (ActivationActivities.TryGetValue(context.Node.Name, out var activity))
                    {
                        activity.Stop();
                        ActivationActivities.Remove(context.Node.Name);
                    }
                }
            }
        }

        private readonly Dictionary<string, TracingActivity> ExecutionActivities = new Dictionary<string, TracingActivity>();
        /// <inheritdoc/>
        public async Task OnNodeExecuteAsync(IActivityNodeContext context, Func<Task> next)
        {
            Before(context);
            await next();
            After(context);

            void Before(IActivityNodeContext context)
            {
                if (context.Node.NodeType == NodeType.AcceptEventAction)
                {
                    lock (ActivatedEventAcceptNodes)
                    {
                        if (ActivatedEventAcceptNodes.Contains(context.Node.Name))
                        {
                            ActivatedEventAcceptNodes.Remove(context.Node.Name);
                        }
                    }
                }

                TracingActivity? parentActivity = null;
                if (context.Node.TryGetCurrentFlow(out var flow))
                {
                    var tokenName = flow.TokenNames.Count == 0 ? flow.TokenType.GetTokenName() : string.Join("|", flow.TokenNames);
                    var flowIdentifier = $"{flow.SourceNode.Name}-{tokenName}->{flow.TargetNode.Name}";
                    lock (FlowActivationActivities)
                    {
                        FlowActivationActivities.TryGetValue(flowIdentifier, out parentActivity);
                    }
                }

                if (parentActivity == null &&
                    (
                        context.Node.NodeType == NodeType.Initial ||
                        context.Node.NodeType == NodeType.InputPin
                    ) &&
                    context.Node.TryGetParentNode(out var parentNode)
                   )
                {
                    lock (InitializationActivities)
                    {
                        InitializationActivities.TryGetValue(parentNode.Name, out parentActivity);
                    }
                }

                if (parentActivity == null &&
                    (
                        context.Node.NodeType == NodeType.AcceptEventAction ||
                        context.Node.NodeType == NodeType.TimeEventAction
                    ) &&
                    context.Node.TryGetParentNode(out parentNode)
                   )
                {
                    lock (ExecutionActivities)
                    {
                        ExecutionActivities.TryGetValue(parentNode.Name, out parentActivity);
                    }
                }

                var traceName = $"Node ({context.Node.Name.ToShortName()})";

                var activity = parentActivity != null
                    ? StateMachineTracer.Source.StartActivity(
                        traceName,
                        ActivityKind.Internal,
                        parentActivity.Context
                    )
                    : StateMachineTracer.Source.StartActivity(traceName);

                if (activity == null) return;
                var tokenNames = context.Node.InputPins.Concat(context.Node.OutputPins)
                    .SelectMany(pin => pin.TokenNames)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                if (tokenNames.Length != 0)
                    activity.SetTag("stateflows.token.names", string.Join(",", tokenNames));
                lock (ExecutionActivities)
                {
                    ExecutionActivities.TryAdd(context.Node.Name, activity);
                }
            }

            void After(IActivityNodeContext context)
            {
                lock (ExecutionActivities)
                {
                    if (ExecutionActivities.TryGetValue(context.Node.Name, out var activity))
                    {
                        if (!activity.DisplayName.EndsWith(" executed"))
                        {
                            activity.DisplayName += " executed";
                        }

                        activity.Stop();
                    }
                }
            }
        }

        private readonly Dictionary<string, TracingActivity> FlowActivationActivities = new Dictionary<string, TracingActivity>();
        /// <inheritdoc/>
        public async Task OnFlowActivateAsync(IActivityBeforeFlowContext context, Func<Task<IActivityAfterFlowContext>> next)
        {
            Before(context);
            var result = await next();
            After(result, result.Activated);

            void Before(IActivityBeforeFlowContext context)
            {
                TracingActivity parentActivity;
                lock (ExecutionActivities)
                {
                    ExecutionActivities.TryGetValue(context.SourceNode.Name, out parentActivity);
                }

                if (parentActivity == null)
                {
                    lock (ActivationActivities)
                    {
                        ActivationActivities.TryGetValue(context.SourceNode.Name, out parentActivity);
                    }
                }

                if (parentActivity != null)
                {
                    var tokenName = context.TokenNames.Count == 0
                        ? context.TokenType.GetTokenName()
                        : string.Join("|", context.TokenNames);
                    var flowIdentifier = $"{context.SourceNode.Name}-{tokenName}->{context.TargetNode.Name}";
                    var tokenLabel = context.TokenNames.Count == 0
                        ? tokenName.ToShortName()
                        : string.Join(", ", context.TokenNames);
                    var targetTokenName = context.TargetTokenNames.Count == 0
                        ? context.TargetTokenType.GetTokenName().ToShortName()
                        : string.Join(", ", context.TargetTokenNames);

                    var activity = StateMachineTracer.Source.StartActivity(
                        context.TokenType == typeof(ControlToken)
                            ? $"Control flow ({context.SourceNode.Name.ToShortName()}) 🡢 ({context.TargetNode.Name.ToShortName()})"
                            : tokenLabel == targetTokenName
                                ? $"Flow ({context.SourceNode.Name.ToShortName()}) –{tokenLabel} (passed {context.SourceTokenCount})🡢 ({context.TargetNode.Name.ToShortName()})"
                                : $"Flow ({context.SourceNode.Name.ToShortName()}) –{tokenLabel}/{targetTokenName} (passed {context.SourceTokenCount})🡢 ({context.TargetNode.Name.ToShortName()})",
                        ActivityKind.Internal,
                        parentActivity!.Context
                    );

                    if (activity == null) return;
                    if (context.TokenNames.Count != 0)
                        activity.SetTag("stateflows.token.names", context.TokenNames);
                    if (context.TargetTokenNames.Count != 0)
                        activity.SetTag("stateflows.target_token.names", context.TargetTokenNames);

                    lock (FlowActivationActivities)
                    {
                        FlowActivationActivities.TryAdd(flowIdentifier, activity);
                    }
                }
            }

            void After(IActivityAfterFlowContext context, bool activated)
            {
                var tokenName = context.TokenNames.Count == 0
                    ? context.TokenType.GetTokenName()
                    : string.Join("|", context.TokenNames);
                var flowIdentifier = $"{context.SourceNode.Name}-{tokenName}->{context.TargetNode.Name}";
                lock (FlowActivationActivities)
                    if (FlowActivationActivities.TryGetValue(flowIdentifier, out var activity))
                    {
                        var displayName = activity.DisplayName;
                        activity.Stop();
                        if (!activated)
                        {
                            if (context.Weight > 1)
                            {
                                displayName += $": not activated (offered {context.TokenCount} of {context.Weight})";
                            }
                            else
                            {
                                displayName += $": not activated (offered {context.TokenCount})";
                            }
                        }

                        if (context.SourceTokenCount != context.TargetTokenCount)
                        {
                            displayName = displayName.Replace(
                                $"(passed {context.SourceTokenCount})🡢",
                                $"(passed {context.TargetTokenCount} of {context.SourceTokenCount})🡢"
                            );
                        }

                        activity.DisplayName = displayName;

                        // if (!NodeIncomingFlowsActivities.TryGetValue(context.TargetNode.Name, out var flows))
                        // {
                        //     flows = new List<TracingActivity>();
                        //     NodeIncomingFlowsActivities.Add(context.TargetNode.Name, flows);
                        // }

                        // flows.Add(activity);
                    }
            }
        }

        /// <inheritdoc/>
        public Task OnFlowGuardAsync<TToken>(IGuardContext<TToken> context, Func<Task<bool>> next)
            => next();

        /// <inheritdoc/>
        public Task OnFlowTransformAsync<TToken, TTransformedToken>(ITransformationContext<TToken> context, Func<Task<TTransformedToken>> next)
        {
            if (context.InputTokenNames.Count != 0)
                TracingActivity.Current?.SetTag("stateflows.input_token.names", context.InputTokenNames);
            if (context.OutputTokenNames.Count != 0)
                TracingActivity.Current?.SetTag("stateflows.output_token.names", context.OutputTokenNames);
            return next();
        }

        // public void AfterHydrate(IActivityActionContext context)
        // { }
        //
        // public void BeforeDehydrate(IActivityActionContext context)
        // { }

        /// <inheritdoc/>
        public Task<bool> OnActivityInitializationExceptionAsync(IActivityInitializationContext context, Exception exception)
        {
            if (Skip && !ImplicitInitialization) return Task.FromResult(false);

            if (InitializerActivity != null)
            {
                InitializerActivity.Stop();
                InitializerActivity.SetStatus(ActivityStatusCode.Error);
                InitializerActivity.AddException(exception);
            }

            StopProcessingActivity(context, EventStatus.Failed, exception);
            EventProcessingActivity?.SetStatus(ActivityStatusCode.Error);

            return Task.FromResult(false);
        }

        /// <inheritdoc/>
        public Task<bool> OnActivityFinalizationExceptionAsync(IActivityFinalizationContext context, Exception exception)
            => Task.FromResult(false);

        /// <inheritdoc/>
        public Task<bool> OnNodeInitializationExceptionAsync(IActivityNodeContext context, Exception exception)
            => Task.FromResult(false);

        /// <inheritdoc/>
        public Task<bool> OnNodeFinalizationExceptionAsync(IActivityNodeContext context, Exception exception)
            => Task.FromResult(false);

        /// <inheritdoc/>
        public Task<bool> OnNodeExecutionExceptionAsync(IActivityNodeContext context, Exception exception)
            => Task.FromResult(false);

        /// <inheritdoc/>
        public Task<bool> OnFlowGuardExceptionAsync<TToken>(IGuardContext<TToken> context, Exception exception)
            => Task.FromResult(false);

        /// <inheritdoc/>
        public Task<bool> OnFlowTransformationExceptionAsync<TToken, TTransformedToken>(ITransformationContext<TToken> context, Exception exception)
            => Task.FromResult(false);
    }
}