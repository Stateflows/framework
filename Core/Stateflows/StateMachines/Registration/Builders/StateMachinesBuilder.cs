using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Stateflows.Common.Extensions;
using Stateflows.Common.Interfaces;
using Stateflows.StateMachines.Attributes;
using Stateflows.StateMachines.Registration.Interfaces;

namespace Stateflows.StateMachines.Registration.Builders
{
    internal class StateMachinesBuilder(IStateMachinesRegister register, BehaviorClass? ownerClass = null, BehaviorClass? parentClass = null) : IStateMachinesBuilder
    {
        internal Stateflows.Common.Registration.Builders.StateflowsBuilder StateflowsBuilder
            => ((StateMachinesRegister)register).Builder;

        [DebuggerHidden]
        public IStateMachinesBuilder AddFromAssembly(Assembly assembly)
        {
            assembly.GetAttributedTypes<StateMachineBehaviorAttribute>().ToList().ForEach(type =>
            {
                if (
                    typeof(IStateMachine).IsAssignableFrom(type) &&
                    type.GetCustomAttributes(typeof(StateMachineBehaviorAttribute)).FirstOrDefault() is StateMachineBehaviorAttribute attribute)
                {
                    register.AddStateMachine(attribute.Name ?? type.FullName, attribute.Version, type, b =>
                    {
                        if (attribute.ResourceName != null)
                        {
                            b.SetResourceName(attribute.ResourceName);
                        }
                    });
                }
            });

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddFromAssemblies(IEnumerable<Assembly> assemblies)
        {
            foreach (var assembly in assemblies)
            {
                AddFromAssembly(assembly);
            }

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddFromLoadedAssemblies()
            => AddFromAssemblies(AppDomain.CurrentDomain.GetAssemblies());

        [DebuggerHidden]
        public IStateMachinesBuilder AddStateMachine(string stateMachineName, StateMachineBuildAction buildAction)
            => AddStateMachine(stateMachineName, 1, buildAction);

        [DebuggerHidden]
        public IStateMachinesBuilder AddStateMachine(string stateMachineName, int version, StateMachineBuildAction buildAction)
        {
            if (register is IOwnedRegistration registration)
            {
                // Register is a singleton, modify IsSystemRegistration only for the duration of the AddAction call
                var originalOwnerClass = registration.OwnerClass;
                var originalParentClass = registration.ParentClass;
                registration.OwnerClass = ownerClass;
                registration.ParentClass = parentClass;

                try
                {
                    register.AddStateMachine(stateMachineName, version, buildAction);
                }
                finally
                {
                    registration.OwnerClass = originalOwnerClass;
                    registration.ParentClass = originalParentClass;
                }

                return this;
            }

            register.AddStateMachine(stateMachineName, version, buildAction);

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddStateMachine<TStateMachine>(string stateMachineName = null, int version = 1, StateMachineUtilsBuildAction buildAction = null)
            where TStateMachine : class, IStateMachine
        {
            if (register is IOwnedRegistration registration)
            {
                // Register is a singleton, modify IsSystemRegistration only for the duration of the AddAction call
                var originalOwnerClass = registration.OwnerClass;
                var originalParentClass = registration.ParentClass;
                registration.OwnerClass = ownerClass;
                registration.ParentClass = parentClass;

                try
                {
                    register.AddStateMachine<TStateMachine>(stateMachineName ?? StateMachine<TStateMachine>.Name, version, buildAction);
                }
                finally
                {
                    registration.OwnerClass = originalOwnerClass;
                    registration.ParentClass = originalParentClass;
                }

                return this;
            }

            register.AddStateMachine<TStateMachine>(stateMachineName ?? StateMachine<TStateMachine>.Name, version, buildAction);

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddStateMachine<TStateMachine>(int version, StateMachineUtilsBuildAction buildAction = null)
            where TStateMachine : class, IStateMachine
            => AddStateMachine<TStateMachine>(null, version, buildAction);

        #region Observability
        [DebuggerHidden]
        public IStateMachinesBuilder AddInterceptor<TInterceptor>()
            where TInterceptor : class, global::Stateflows.Common.IBehaviorInterceptor
        {
            register.AddInterceptor<TInterceptor>();

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddInterceptor(StateMachineInterceptorFactory interceptorFactory)
        {
            register.AddInterceptor(interceptorFactory);

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddInterceptor(StateMachineInterceptorFactoryAsync interceptorFactoryAsync)
        {
            register.AddInterceptor(interceptorFactoryAsync);

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddExceptionHandler<TExceptionHandler>()
            where TExceptionHandler : class, IStateMachineExceptionHandler
        {
            register.AddExceptionHandler<TExceptionHandler>();

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddExceptionHandler(StateMachineExceptionHandlerFactory exceptionHandlerFactory)
        {
            register.AddExceptionHandler(exceptionHandlerFactory);

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddExceptionHandler(StateMachineExceptionHandlerFactoryAsync exceptionHandlerFactoryAsync)
        {
            register.AddExceptionHandler(exceptionHandlerFactoryAsync);

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddObserver<TObserver>()
            where TObserver : class, IStateMachineObserver
        {
            register.AddObserver<TObserver>();

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddObserver(StateMachineObserverFactory observerFactory)
        {
            register.AddObserver(observerFactory);

            return this;
        }

        [DebuggerHidden]
        public IStateMachinesBuilder AddObserver(StateMachineObserverFactoryAsync observerFactoryAsync)
        {
            register.AddObserver(observerFactoryAsync);

            return this;
        }
        #endregion
    }
}
