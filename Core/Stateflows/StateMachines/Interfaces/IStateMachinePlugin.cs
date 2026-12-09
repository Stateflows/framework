namespace Stateflows.StateMachines
{
    internal interface IStateMachinePlugin : global::Stateflows.Common.IBehaviorInterceptor, IStateMachineObserver, IStateMachineExceptionHandler
    {
        void BindExecutor(Engine.Executor executor);
    }
}
