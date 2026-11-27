using System;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Activities.Models;
using Stateflows.Activities.Context.Classes;
using Stateflows.Activities.Context.Interfaces;

namespace Stateflows.Activities.Engine
{
    internal class AcceptEvents : ActivityPlugin
    {
        private RootContext Context { get; set; }

        private void RegisterTimeEvent(Node node)
        {
            if (Context.NodeTimeEvents.ContainsKey(node.Identifier))
            {
                return;
            }

            foreach (var eventType in node.ActualEventTypes)
            {
                if (!eventType.IsSubclassOf(typeof(TimeEvent)))
                {
                    continue;
                }

                var timeEvent = Activator.CreateInstance(eventType) as TimeEvent;
                timeEvent.SetTriggerTime(DateTime.UtcNow);
                timeEvent.ConsumerSignature = node.Identifier;
                Context.Context.PendingTimeEvents.Add(timeEvent.Id, timeEvent);
                Context.NodeTimeEvents[node.Identifier] = timeEvent.Id;
            }
        }

        private void ClearTimeEvent(Node node)
        {
            if (Context.NodeTimeEvents.TryGetValue(node.Identifier, out var timeEventId))
            {
                Context.Context.PendingTimeEvents.Remove(timeEventId);
                Context.NodeTimeEvents.Remove(node.Identifier);
            }
        }

        private void RegisterStartupEvent(Node node)
        {
            if (Context.NodeStartupEvents.ContainsKey(node.Identifier))
            {
                return;
            }

            var startupEvent = new Startup()
            {
                ConsumerSignature = node.Identifier
            };

            Context.Context.PendingStartupEvents.Add(startupEvent.Id, startupEvent);
            Context.NodeStartupEvents[node.Identifier] = startupEvent.Id;
        }

        private void ClearStartupEvent(Node node)
        {
            if (Context.NodeStartupEvents.TryGetValue(node.Identifier, out var startupEventId))
            {
                Context.Context.PendingStartupEvents.Remove(startupEventId);
                Context.NodeStartupEvents.Remove(node.Identifier);
            }
        }

        public void RegisterAcceptEventNode(Node node, Guid threadId)
        {
            lock (Context.ActiveNodes)
            {
                if (Context.ActiveNodes.Keys.Contains(node.Identifier))
                {
                    return;
                }

                Context.ActiveNodes.Add(node.Identifier, threadId);

                if (node.ActualEventTypes.Any(type => type.IsSubclassOf(typeof(TimeEvent))))
                {
                    RegisterTimeEvent(node);
                }

                if (node.ActualEventTypes.Any(type => type == typeof(TimeEvent)))
                {
                    RegisterStartupEvent(node);
                }
            }
        }

        private void UnregisterAcceptEventNodes(IEnumerable<Node> nodes)
        {
            lock (Context.ActiveNodes)
            {
                foreach (var node in nodes)
                {
                    Context.ActiveNodes.Remove(node.Identifier);

                    ClearTimeEvent(node);

                    ClearStartupEvent(node);
                }
            }
        }

        public void UnregisterAcceptEventNode(Node node)
        {
            lock (Context.ActiveNodes)
            {
                Context.ActiveNodes.Remove(node.Identifier);

                ClearTimeEvent(node);

                ClearStartupEvent(node);
            }
        }

        public override async Task OnActivityFinalizeAsync(IActivityFinalizationContext context, Func<Task> next)
        {
            Context = ((IRootContext)context).Context;
            await next();
            UnregisterAcceptEventNodes(((IRootContext)context).Context.Executor.Graph.DanglingTimeEventActionNodes);
        }

        public override async Task OnNodeFinalizeAsync(IActivityNodeContext context, Func<Task> next)
        {
            // A resumed checkpoint continuation can finalize nodes without first processing an event.
            Context = ((IRootContext)context).Context;
            await next();
            UnregisterAcceptEventNodes(((ActionContext)context).Node.DanglingTimeEventActionNodes);
        }

        public override async Task<EventStatus> ProcessEventAsync<TEvent>(IEventContext<TEvent> context, Func<Task<EventStatus>> next)
        {
            if (!Before(context)) return EventStatus.Undelivered;

            var status = EventStatus.Failed;
            try
            {
                return status = await next();
            }
            finally
            {
                After(context, status);
            }

            bool Before(IEventContext<TEvent> context)
            {
                var result = true;

                Context = ((IRootContext)context).Context;

                if (context.Event is TimeEvent timeEvent)
                {
                    result = Context.Context.PendingTimeEvents.ContainsKey(timeEvent.Id);
                }

                if (context.Event is Startup startupEvent)
                {
                    result = Context.Context.PendingStartupEvents.ContainsKey(startupEvent.Id);
                }

                if (result)
                {
                    Trace.WriteLine($"⦗→s⦘ Activity '{context.Behavior.Id.Name}:{context.Behavior.Id.Instance}': received event '{Event.GetName(context.Event)}', processing");
                }

                return result;
            }

            void After(IEventContext<TEvent> context, EventStatus eventStatus)
            {
                Trace.WriteLine($"⦗→s⦘ Activity '{context.Behavior.Id.Name}:{context.Behavior.Id.Instance}': processed event '{Event.GetName(context.Event)}' with result '{eventStatus}'");

                Context = ((BaseContext)context).Context;

                if (Context.Context.PendingTimeEvents.Any())
                {
                    Context.Context.TriggerTime = Context.Context.PendingTimeEvents.Values
                        .OrderBy(timeEvent => timeEvent.TriggerTime)
                        .First()
                        .TriggerTime;
                }
                else
                {
                    Context.Context.TriggerTime = null;
                }

                Context.Context.TriggerOnStartup = Context.Context.PendingStartupEvents.Any();
            }
        }

        public override async Task OnActivityInitializeAsync(IActivityInitializationContext context, bool implicitInitialization, Func<Task<bool>> next)
        {
            var initialized = await next();
            if (!initialized) return;

            var rootContext = (IRootContext)context;
            Context = rootContext.Context;
            var currentNode = rootContext.Context.Executor.Graph;
            foreach (var node in currentNode.DanglingAcceptEventActionNodes)
            {
                var actionContext = new ActionContext(rootContext.Context, rootContext.NodeScope, node, Array.Empty<TokenHolder>());
                await Context.Executor.Inspector.OnNodeActivateAsync(actionContext, true, () =>
                {
                    RegisterAcceptEventNode(node, Guid.NewGuid());
                    return Task.CompletedTask;
                });
            }
        }

        public override async Task OnNodeInitializeAsync(IActivityNodeContext context, Func<Task> next)
        {
            Context = ((IRootContext)context).Context;
            await next();

            var currentNode = ((ActionContext)context).Node;
            var rootContext = (IRootContext)context;

            foreach (var node in currentNode.DanglingAcceptEventActionNodes)
            {
                var actionContext = new ActionContext(rootContext.Context, rootContext.NodeScope, node, Array.Empty<TokenHolder>());
                await Context.Executor.Inspector.OnNodeActivateAsync(actionContext, true, () =>
                {
                    RegisterAcceptEventNode(node, Guid.NewGuid());
                    return Task.CompletedTask;
                });
            }
        }

    }
}
