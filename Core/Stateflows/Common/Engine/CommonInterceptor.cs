using System;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Stateflows.Common.Context;
using Stateflows.Common.Extensions;
using Stateflows.Common.Context.Interfaces;
using Stateflows.Common.Interfaces;

namespace Stateflows.Common.Engine
{
    internal class CommonInterceptor(
        IEnumerable<IBehaviorInterceptor> interceptors,
        IEnumerable<IStateflowsExecutionInterceptor> executionInterceptors,
        IEnumerable<IStateflowsTenantInterceptor> tenantInterceptors,
        ILogger<CommonInterceptor> logger) : IStateflowsInterceptor
    {
        private sealed class ScopedInterceptors
        {
            public IBehaviorInterceptor[] Value = [];
        }

        // Publications and streamed nodes may use different service scopes but share the execution context.
        private static readonly ConditionalWeakTable<StateflowsContext, ScopedInterceptors> scopedInterceptors = new();

        internal static void SetScopedInterceptors(StateflowsContext context, IBehaviorInterceptor[] interceptors)
            => scopedInterceptors.GetOrCreateValue(context).Value = interceptors;

        private static IBehaviorInterceptor[] GetScopedInterceptors(StateflowsContext context)
            => scopedInterceptors.TryGetValue(context, out var scoped) ? scoped.Value : [];

        public async Task<EventStatus> ProcessEventAsync<TEvent>(IEventContext<TEvent> context, Func<Task<EventStatus>> next)
        {
            using var observation = BehaviorObservation.Enter(context.Behavior.Id, context.Behavior.ServiceProvider,
                (context as global::Stateflows.Common.Context.Classes.BaseContext)?.Context);
            if (context.Behavior.Id.Type == BehaviorType.System)
                return await next();
            return await InterceptorPipeline.RunAsync(interceptors.ToArray(), next,
                (interceptor, inner) => interceptor.ProcessEventAsync(context, inner));
        }
        
        public bool BeforeExecute(BehaviorId id, EventHolder eventHolder)
        {
            if (id.Type == BehaviorType.System)
                return true;
            var result = true;
            foreach (var interceptor in executionInterceptors)
            {
                if (!interceptor.BeforeExecute(id, eventHolder))
                {
                    result = false;
                }
            }

            return result;
        }

        public void AfterExecute(BehaviorId id, EventHolder eventHolder)
        {
            if (id.Type == BehaviorType.System)
                return;
            foreach (var interceptor in executionInterceptors.Reverse())
            {
                interceptor.AfterExecute(id, eventHolder);
            }
        }

        public Task ExecuteAsync(string tenantId, Func<Task> next)
            => BehaviorExecutionVisibility.IsSystem ? next()
                : AsyncAroundPipeline.RunAsync(tenantInterceptors.ToArray(), next,
                (interceptor, inner) => interceptor.ExecuteAsync(tenantId, inner));

        public async Task TokenOutputAsync<TToken>(IBehaviorActionContext context, TToken token)
        {
            if (BehaviorExecutionVisibility.IsSystem)
                return;
            foreach (var interceptor in interceptors)
            {
                await interceptor.TokenOutputAsync(context, token);
            }
        }

        internal async Task TokenOutputAsync<TToken>(StateflowsContext state, IBehaviorActionContext context, TToken token)
        {
            if (state.Id.Type == BehaviorType.System)
                return;
            await TokenOutputAsync(context, token);
            foreach (var interceptor in GetScopedInterceptors(state))
                await interceptor.TokenOutputAsync(context, token);
        }

        private static readonly ConcurrentDictionary<Type, Func<CommonInterceptor, StateflowsContext, IBehaviorActionContext, TokenHolder, Task>> TokenOutputDispatchers = new();

        internal Task DoTokenOutputAsync(StateflowsContext state, IBehaviorActionContext context, TokenHolder token)
            => TokenOutputDispatchers.GetOrAdd(token.PayloadType, type => typeof(CommonInterceptor)
                .GetMethod(nameof(DispatchTokenOutputAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type)
                .CreateDelegate<Func<CommonInterceptor, StateflowsContext, IBehaviorActionContext, TokenHolder, Task>>())(this, state, context, token);

        private static Task DispatchTokenOutputAsync<TToken>(CommonInterceptor interceptor, StateflowsContext state, IBehaviorActionContext context, TokenHolder token)
            => interceptor.TokenOutputAsync(state, context, ((TokenHolder<TToken>)token).Payload);

        public async Task NotificationPublishedAsync<TNotification>(IBehaviorActionContext context, TNotification notification, IDictionary<string, object> headers)
        {
            if (BehaviorExecutionVisibility.IsSystem)
                return;
            foreach (var interceptor in interceptors)
            {
                await interceptor.NotificationPublishedAsync(context, notification, headers);
            }
        }

        internal async Task NotificationPublishedAsync<TNotification>(StateflowsContext state, IBehaviorActionContext context, TNotification notification, IDictionary<string, object> headers)
        {
            if (state.Id.Type == BehaviorType.System)
                return;
            await NotificationPublishedAsync(context, notification, headers);
            foreach (var interceptor in GetScopedInterceptors(state))
                await interceptor.NotificationPublishedAsync(context, notification, headers);
        }

        private static readonly ConcurrentDictionary<Type, Func<CommonInterceptor, StateflowsContext, IBehaviorActionContext, EventHolder, Task>> NotificationDispatchers = new();

        internal Task DoNotificationPublishedAsync(StateflowsContext state, IBehaviorActionContext context, EventHolder notification)
            => NotificationDispatchers.GetOrAdd(notification.PayloadType, type => typeof(CommonInterceptor)
                .GetMethod(nameof(DispatchNotificationAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type)
                .CreateDelegate<Func<CommonInterceptor, StateflowsContext, IBehaviorActionContext, EventHolder, Task>>())(this, state, context, notification);

        private static Task DispatchNotificationAsync<TNotification>(CommonInterceptor interceptor, StateflowsContext state,
            IBehaviorActionContext context, EventHolder notification)
            => interceptor.NotificationPublishedAsync(state, context, ((EventHolder<TNotification>)notification).Payload, notification.Headers);

        public async Task RequestRespondedAsync<TRequest, TResponse>(IBehaviorActionContext context, TRequest request, TResponse response)
            where TRequest : IRequest<TResponse>
        {
            if (BehaviorExecutionVisibility.IsSystem)
                return;
            foreach (var interceptor in interceptors)
            {
                await interceptor.RequestRespondedAsync(context, request, response);
            }
        }

        private async Task DispatchRequestRespondedAsync<TRequest, TResponse>(StateflowsContext state, IBehaviorActionContext context, TRequest request, TResponse response)
            where TRequest : IRequest<TResponse>
        {
            if (state.Id.Type == BehaviorType.System)
                return;
            await RequestRespondedAsync(context, request, response);
            foreach (var interceptor in GetScopedInterceptors(state))
                await interceptor.RequestRespondedAsync(context, request, response);
        }

        private static readonly MethodInfo RequestRespondedAsyncMethod =
            typeof(CommonInterceptor).GetMethod(nameof(DispatchRequestRespondedAsync), BindingFlags.Instance | BindingFlags.NonPublic)!;
        
        public Task DoRequestRespondedAsync(StateflowsContext state, IBehaviorActionContext context, EventHolder request, EventHolder response)
            => (Task)RequestRespondedAsyncMethod
                .MakeGenericMethod(request.PayloadType, response.PayloadType)
                .Invoke(this, [state, context, request.BoxedPayload, response.BoxedPayload])!;
    }
}