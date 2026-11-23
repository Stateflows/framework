using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using Stateflows.Common;
using Stateflows.Common.Engine;
using Stateflows.Common.Utilities;
using Stateflows.StateMachines;
using Stateflows.StateMachines.Context.Classes;
using Stateflows.StateMachines.Context.Interfaces;
using Stateflows.StateMachines.Exceptions;

namespace Stateflows.Activities
{
    public static class StateMachineActivityExtensions
    {
        [DebuggerHidden]
        internal static Task RunStateActivityAsync(string stateActionName, IStateActionContext context, string activityName)
        {
            if (!context.TryLocateActivity(activityName, $"{context.Behavior.Id.Instance}:{new Random().Next()}", out var a))
            {
                throw new StateMachineRuntimeException($"On{stateActionName}Activity '{activityName}' not found", context.Behavior.Id.BehaviorClass);
            }
            
            var delivery = new Initialize().ToEventHolder();
            delivery.Headers = new Dictionary<string, object>
                {
                    {
                        EventHeaderNames.BehaviorEmbedding,
                        new BehaviorEmbedding()
                        {
                            OwnerId = context.TryGetOwnerBehaviorContext(out var ownerBehavior)
                                ? ownerBehavior.Id
                                : context.Behavior.Id,
                            ParentId = context.Behavior.Id
                        }
                    }
                };
            BehaviorObservation.Dispatch(a.Id, delivery, () => _ = delivery.SendAsync(a, delivery.Headers));

            return Task.CompletedTask;
        }

        [DebuggerHidden]
        internal static Task<bool> RunDeferralGuardActivityAsync<TEvent>(int guardIndex, IDeferralContext<TEvent> context, string activityName)
        {
            var deferralContext = (DeferralContext<TEvent>)context;
            var deferralGuardIdentifier = $"{deferralContext.State.Name}.{Event<TEvent>.Name}.{guardIndex.ToString()}.{activityName}";
            
            var guardResponse = EventHeaderValues.Get<TransitionGuardResponse>(
                context.Headers, EventHeaderNames.TransitionGuardResponse);
            if (guardResponse != null && guardResponse.GuardIdentifier == deferralGuardIdentifier)
            {
                return Task.FromResult(true);
            }
            
            if (!context.TryLocateActivity(activityName, $"{context.Behavior.Id.Instance}:{context.EventId}", out var a))
            {
                throw new StateMachineRuntimeException($"GuardActivity '{activityName}' not found", context.Behavior.Id.BehaviorClass);
            }

            var headers = deferralContext.Context.EventHolder.Headers
                .Where(h => h.Key != EventHeaderNames.DeferralGuardDelegation)
                .ToDictionary();

            headers[EventHeaderNames.DeferralGuardRequest] = new DeferralGuardRequest
            {
                GuardIdentifier = deferralGuardIdentifier,
                StateName = deferralContext.State.Name
            };

            headers[EventHeaderNames.BehaviorEmbedding] = new BehaviorEmbedding
            {
                OwnerId = context.TryGetOwnerBehaviorContext(out var ownerBehavior)
                    ? ownerBehavior.Id
                    : context.Behavior.Id,
                ParentId = context.Behavior.Id
            };
            
            var ev = StateflowsJsonConverter.Clone(context.Event);

            deferralContext.Context.EventHolder.Headers[EventHeaderNames.DeferralGuardDelegation] = new DeferralGuardDelegation
            {
                VertexIdentifier = deferralContext.State.Name,
                EventName = Event<TEvent>.Name
            };

            var delivery = ev.ToTypedEventHolder();
            delivery.Headers = headers;
            BehaviorObservation.Dispatch(a.Id, delivery, () => _ = delivery.SendAsync(a, headers));
            
            return Task.FromResult(false);
        }

        [DebuggerHidden]
        internal static Task<bool> RunTransitionGuardActivityAsync<TEvent>(int guardIndex, ITransitionContext<TEvent> context, string activityName)
        {
            var transitionContext = (TransitionContext<TEvent>)context;
            var edgeGuardIdentifier = $"{transitionContext.Edge.Identifier}.{guardIndex.ToString()}.{activityName}";
            
            var guardResponse = EventHeaderValues.Get<TransitionGuardResponse>(
                context.Headers, EventHeaderNames.TransitionGuardResponse);
            if (guardResponse != null && guardResponse.GuardIdentifier == edgeGuardIdentifier)
            {
                return Task.FromResult(true);
            }
            
            if (!context.TryLocateActivity(activityName, $"{context.Behavior.Id.Instance}:{context.EventId}", out var a))
            {
                throw new StateMachineRuntimeException($"GuardActivity '{activityName}' not found", context.Behavior.Id.BehaviorClass);
            }

            var headers = transitionContext.Context.EventHolder.Headers
                .Where(h => h.Key != EventHeaderNames.TransitionGuardDelegation)
                .ToDictionary();

            headers[EventHeaderNames.TransitionGuardRequest] = new TransitionGuardRequest()
            {
                GuardIdentifier = edgeGuardIdentifier,
                TargetName = transitionContext.Edge.TargetName,
                SourceName = transitionContext.Edge.SourceName,
                EdgeType = transitionContext.Edge.Type
            };

            headers[EventHeaderNames.BehaviorEmbedding] = new BehaviorEmbedding
            {
                OwnerId = context.TryGetOwnerBehaviorContext(out var ownerBehavior)
                    ? ownerBehavior.Id
                    : context.Behavior.Id,
                ParentId = context.Behavior.Id
            };
            
            var ev = StateflowsJsonConverter.Clone(context.Event);

            transitionContext.Context.EventHolder.Headers[EventHeaderNames.TransitionGuardDelegation] = new TransitionGuardDelegation
            {
                EdgeIdentifier = transitionContext.Edge.Identifier
            };

            var delivery = ev.ToTypedEventHolder();
            delivery.Headers = headers;
            BehaviorObservation.Dispatch(a.Id, delivery, () => _ = delivery.SendAsync(a, headers));
            
            return Task.FromResult(false);
        }

        [DebuggerHidden]
        internal static Task RunEffectActivity<TEvent>(ITransitionContext<TEvent> context, string activityName)
        {
            if (!context.TryLocateActivity(activityName, $"{context.Behavior.Id.Instance}:{context.EventId}", out var a))
            {
                throw new StateMachineRuntimeException($"EffectActivity '{activityName}' not found", context.Behavior.Id.BehaviorClass);
            }

            var ev = StateflowsJsonConverter.Clone(context.Event);

            var headers = new Dictionary<string, object>
            {
                {
                    EventHeaderNames.BehaviorEmbedding,
                    new BehaviorEmbedding()
                    {
                        OwnerId = context.TryGetOwnerBehaviorContext(out var ownerBehavior)
                            ? ownerBehavior.Id
                            : context.Behavior.Id,
                        ParentId = context.Behavior.Id
                    }
                }
            };
            
            var delivery = new TokensInput().Add(ev).ToEventHolder();
            delivery.Headers = headers;
            BehaviorObservation.Dispatch(a.Id, delivery, () => _ = delivery.SendAsync(a, headers));
            
            return Task.CompletedTask;
        }
    }
}
