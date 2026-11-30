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
    public static class StateMachineActionExtensions
    {
        [DebuggerHidden]
        internal static async Task RunStateActionAsync(string stateActionName, IStateActionContext context, string actionName,
            BehaviorInstanceIdSelectorAsync<IStateActionContext> instanceIdSelector = null)
        {
            var instance = await EmbeddedBehaviorInstanceId.SelectAsync(context.Behavior.Id.Instance,
                new Random().Next().ToString(), context, instanceIdSelector);
            if (!context.TryLocateAction(actionName, instance, out var a))
            {
                throw new StateMachineRuntimeException($"On{stateActionName}Action '{actionName}' not found", context.Behavior.Id.BehaviorClass);
            }

            var delivery = new TokensInput().ToEventHolder();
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

        }

        [DebuggerHidden]
        internal static async Task<bool> RunDeferralGuardActionAsync<TEvent>(int guardIndex, IDeferralContext<TEvent> context, string actionName,
            BehaviorInstanceIdSelectorAsync<IDeferralContext<TEvent>> instanceIdSelector = null)
        {
            var deferralContext = (DeferralContext<TEvent>)context;
            var deferralGuardIdentifier = $"{deferralContext.State.Name}.{Event<TEvent>.Name}.{guardIndex.ToString()}.{actionName}";
            
            var guardResponse = EventHeaderValues.Get<TransitionGuardResponse>(
                context.Headers, EventHeaderNames.TransitionGuardResponse);
            if (guardResponse != null && guardResponse.GuardIdentifier == deferralGuardIdentifier)
            {
                return true;
            }
            
            var instance = await EmbeddedBehaviorInstanceId.SelectAsync(context.Behavior.Id.Instance,
                context.EventId.ToString(), context, instanceIdSelector);
            if (!context.TryLocateAction(actionName, instance, out var a))
            {
                throw new StateMachineRuntimeException($"GuardAction '{actionName}' not found", context.Behavior.Id.BehaviorClass);
            }

            var headers = deferralContext.Context.EventHolder.Headers
                .Where(h => h.Key != EventHeaderNames.DeferralGuardDelegation)
                .ToDictionary();

            headers[EventHeaderNames.DeferralGuardRequest] = new DeferralGuardRequest
            {
                GuardIdentifier = deferralGuardIdentifier,
                StateName = deferralContext.State.Name,
            };

            headers[EventHeaderNames.BehaviorEmbedding] = new BehaviorEmbedding
            {
                OwnerId = context.TryGetOwnerBehaviorContext(out var ownerBehavior)
                    ? ownerBehavior.Id
                    : context.Behavior.Id,
                ParentId = context.Behavior.Id
            };

            deferralContext.Context.EventHolder.Headers[EventHeaderNames.DeferralGuardDelegation] = new DeferralGuardDelegation
            {
                VertexIdentifier = deferralContext.State.Name,
                EventName = Event<TEvent>.Name
            };

            var delivery = context.Event.ToTypedEventHolder();
            delivery.Headers = headers;
            BehaviorObservation.Dispatch(a.Id, delivery, () => _ = delivery.SendAsync(a, headers));
            
            return false;
        }

        [DebuggerHidden]
        internal static async Task<bool> RunTransitionGuardActionAsync<TEvent>(int guardIndex, ITransitionContext<TEvent> context, string actionName,
            BehaviorInstanceIdSelectorAsync<ITransitionContext<TEvent>> instanceIdSelector = null)
        {
            var transitionContext = (TransitionContext<TEvent>)context;
            var edgeGuardIdentifier = $"{transitionContext.Edge.Identifier}.{guardIndex.ToString()}.{actionName}";
            
            var guardResponse = EventHeaderValues.Get<TransitionGuardResponse>(
                context.Headers, EventHeaderNames.TransitionGuardResponse);
            if (guardResponse != null && guardResponse.GuardIdentifier == edgeGuardIdentifier)
            {
                return true;
            }
            
            var instance = await EmbeddedBehaviorInstanceId.SelectAsync(context.Behavior.Id.Instance,
                context.EventId.ToString(), context, instanceIdSelector);
            if (!context.TryLocateAction(actionName, instance, out var a))
            {
                throw new StateMachineRuntimeException($"GuardAction '{actionName}' not found", context.Behavior.Id.BehaviorClass);
            }

            var headers = transitionContext.Context.EventHolder.Headers
                .Where(h => h.Key != EventHeaderNames.TransitionGuardDelegation)
                .ToDictionary();

            headers[EventHeaderNames.TransitionGuardRequest] = new TransitionGuardRequest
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
            
            transitionContext.Context.EventHolder.Headers[EventHeaderNames.TransitionGuardDelegation] = new TransitionGuardDelegation
            {
                EdgeIdentifier = transitionContext.Edge.Identifier
            };
            
            var ev = StateflowsJsonConverter.Clone(context.Event);

            var delivery = ev.ToTypedEventHolder();
            delivery.Headers = headers;
            BehaviorObservation.Dispatch(a.Id, delivery, () => _ = delivery.SendAsync(a, headers));
            
            return false;
        }

        [DebuggerHidden]
        internal static async Task RunEffectActionAsync<TEvent>(ITransitionContext<TEvent> context, string actionName,
            BehaviorInstanceIdSelectorAsync<ITransitionContext<TEvent>> instanceIdSelector = null)
        {
            var instance = await EmbeddedBehaviorInstanceId.SelectAsync(context.Behavior.Id.Instance,
                context.EventId.ToString(), context, instanceIdSelector);
            if (!context.TryLocateAction(actionName, instance, out var a))
            {
                throw new StateMachineRuntimeException($"EffectAction '{actionName}' not found", context.Behavior.Id.BehaviorClass);
            }

            var ev = StateflowsJsonConverter.Clone(context.Event);

            var delivery = new TokensInput().Add(ev).ToEventHolder();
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

        }
    }
}
