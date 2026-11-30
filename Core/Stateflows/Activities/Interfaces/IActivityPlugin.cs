namespace Stateflows.Activities
{
    internal interface IActivityPlugin : global::Stateflows.Common.IBehaviorInterceptor, IActivityObserver, IActivityExceptionHandler
    {
        void BindExecutor(Engine.Executor executor);
    }
}
