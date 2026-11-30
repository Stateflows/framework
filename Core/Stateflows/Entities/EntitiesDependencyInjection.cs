using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common.Extensions;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Registration.Builders;
using Stateflows.Common.Registration.Interfaces;
using Stateflows.Entities.Engine;
using Stateflows.Entities.Registration;
using Stateflows.Entities.Registration.Builders;
using Stateflows.Entities.Registration.Interfaces;
using Stateflows.StateMachines;

namespace Stateflows.Entities
{
    /// <summary>Provides dependency-injection registration for entity behaviors.</summary>
    public static class EntitiesDependencyInjection
    {
        private static readonly Dictionary<IStateflowsBuilder, EntitiesRegister> Registers = new();

        internal static void Cleanup(IStateflowsBuilder builder)
        {
            lock (Registers)
            {
                if (Registers.TryGetValue(builder, out var register) && !register.Entities.Any())
                {
                    var serviceDescriptor = builder.ServiceCollection.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(IEntitiesRegister));
                    builder.ServiceCollection.Remove(serviceDescriptor);
                }
            }
        }

        internal static void Build(IStateflowsBuilder builder)
        {
            var stateflowsBuilder = (StateflowsBuilder)builder;
            lock (Registers)
            {
                if (
                    builder.ServiceCollection.IsServiceRegistered<IEntitiesRegister>() &&
                    Registers.TryGetValue(builder, out var register)
                )
                {
                    var defaultResource = stateflowsBuilder.ResourceNames[string.Empty];

                    foreach (var registration in register.Entities.Values)
                    {
                        var behaviorClass = new BehaviorClass(BehaviorType.Entity, registration.Name);
                        stateflowsBuilder.ResourcesByBehaviorClass[behaviorClass] = defaultResource;
                        ValidateEvents(stateflowsBuilder, registration.Name, "initializer",
                            registration.Model.Initializers.Select(pair => (pair.Key, pair.Value.InitializationEventType)));
                        ValidateEvents(stateflowsBuilder, registration.Name, "mutation",
                            registration.Model.Mutations.Select(pair => (pair.Key, pair.Value.MutationType)));
                        foreach (var queryType in registration.Model.Queries.Keys)
                            stateflowsBuilder.Payloads.RegisterClr(queryType);
                    }
                }
            }
        }

        private static void ValidateEvents(StateflowsBuilder stateflowsBuilder, string entityName, string kind,
            IEnumerable<(string Name, System.Type EventType)> events)
        {
            foreach (var (name, eventType) in events)
            {
                if (typeof(Stateflows.Common.Payload).IsAssignableFrom(eventType))
                {
                    try
                    {
                        stateflowsBuilder.Payloads.GetPayload(name);
                    }
                    catch (System.ArgumentException e)
                    {
                        throw new System.InvalidOperationException(
                            $"Entity '{entityName}' declares {kind} event '{name}' which is not registered.", e);
                    }
                }
                else
                {
                    foreach (var type in stateflowsBuilder.TypeMapper.GetMappedTypes(eventType))
                        stateflowsBuilder.Payloads.RegisterClr(type);
                }
            }
        }

        /// <summary>Registers entity behaviors and their definitions with a Stateflows host.</summary>
        /// <param name="stateflowsBuilder">The host builder to configure.</param>
        /// <param name="buildAction">Configures entity registrations.</param>
        /// <returns>The same builder for fluent registration.</returns>
        [DebuggerHidden]
        public static IStateflowsBuilder AddEntities(this IStateflowsBuilder stateflowsBuilder,
            EntitiesBuildAction buildAction = null)
            => AddEntities(stateflowsBuilder, buildAction, null, null);

        [DebuggerHidden]
        internal static IStateflowsBuilder AddEntities(this IStateflowsBuilder stateflowsBuilder,
            EntitiesBuildAction buildAction, BehaviorClass? ownerClass, BehaviorClass? parentClass)
        {
            var register = stateflowsBuilder.EnsureEntitiesServices();
            buildAction?.Invoke(new EntitiesBuilder(register, ownerClass, parentClass));

            return stateflowsBuilder;
        }

        [DebuggerHidden]
        internal static EntitiesRegister EnsureEntitiesServices(this IStateflowsBuilder stateflowsBuilder)
        {
            lock (Registers)
            {
                if (!Registers.TryGetValue(stateflowsBuilder, out var register))
                {
                    register = new EntitiesRegister((StateflowsBuilder)stateflowsBuilder);
                    Registers.Add(stateflowsBuilder, register);

                    stateflowsBuilder
                        .EnsureStateflowServices()
                        .ServiceCollection
                        .AddSingleton(register)
                        .AddSingleton<IEntitiesRegister>(register)
                        .AddScoped<IEventProcessor, Processor>()
                        .AddTransient<IBehaviorProvider, Provider>()
                        ;
                }

                return register;
            }
        }
    }
}
