using System.Threading.Tasks;

namespace Stateflows.Activities.Registration.Interfaces.Base
{
    /// <summary>Configures cross-cutting activity behavior and resource metadata.</summary>
    /// <typeparam name="TReturn">Fluent builder type returned after this Activity element is configured.</typeparam>
    /// <remarks>Global settings apply to the activity definition being registered; they do not replace per-node
    /// configuration.</remarks>
    /// <seealso href="https://github.com/Stateflows/framework/wiki/4.5.-Observability">Observability documentation</seealso>
    public interface IActivityUtils<out TReturn>
    {
        /// <summary>Adds an asynchronously constructed behavior interceptor.</summary>
        /// <param name="interceptorFactory">Factory that creates the Activity-local component using the current execution's
        /// service provider.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.5.-Observability" />
        TReturn AddInterceptor(ActivityInterceptorFactoryAsync interceptorFactory);

        /// <summary>Adds a synchronously constructed behavior interceptor.</summary>
        /// <param name="interceptorFactory">Factory that creates the Activity-local component using the current execution's
        /// service provider.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.5.-Observability" />
        TReturn AddInterceptor(ActivityInterceptorFactory interceptorFactory)
            => AddInterceptor(serviceProvider => Task.FromResult(interceptorFactory(serviceProvider)));

        /// <summary>Adds an interceptor implementation type constructed through the Stateflows activation services.
        /// </summary>
        /// <typeparam name="TInterceptor">Typed Activity behavior interceptor implementing <see cref="global::Stateflows.Common.IBehaviorInterceptor" />
        /// .</typeparam>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.5.-Observability" />
        TReturn AddInterceptor<TInterceptor>()
            where TInterceptor : class, global::Stateflows.Common.IBehaviorInterceptor;

        /// <summary>Adds an asynchronously constructed activity observer.</summary>
        /// <param name="observerFactory">Factory that creates the Activity-local component using the current execution's
        /// service provider.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.5.-Observability" />
        TReturn AddObserver(ActivityObserverFactoryAsync observerFactory);
        
        /// <summary>Adds a synchronously constructed activity observer.</summary>
        /// <param name="observerFactory">Factory that creates the Activity-local component using the current execution's
        /// service provider.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.5.-Observability" />
        TReturn AddObserver(ActivityObserverFactory observerFactory)
            => AddObserver(serviceProvider => Task.FromResult(observerFactory(serviceProvider)));

        /// <summary>Adds an observer implementation type constructed through the Stateflows activation services.</summary>
        /// <typeparam name="TObserver">Typed Activity observer implementing <see cref="IActivityObserver" />.</typeparam>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.5.-Observability" />
        TReturn AddObserver<TObserver>()
            where TObserver : class, IActivityObserver;

        /// <summary>Registers a node- or scope-level handler for exceptions raised during Activity graph execution.
        /// </summary>
        /// <param name="exceptionHandlerFactory">Factory that creates the Activity-local component using the current
        /// execution's service provider.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.5.-Observability" />
        TReturn AddExceptionHandler(ActivityExceptionHandlerFactoryAsync exceptionHandlerFactory);

        /// <summary>Registers a node- or scope-level handler for exceptions raised during Activity graph execution.
        /// </summary>
        /// <param name="exceptionHandlerFactory">Factory that creates the Activity-local component using the current
        /// execution's service provider.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.5.-Observability" />
        TReturn AddExceptionHandler(ActivityExceptionHandlerFactory exceptionHandlerFactory)
            => AddExceptionHandler(serviceProvider => Task.FromResult(exceptionHandlerFactory(serviceProvider)));

        /// <summary>Registers a node- or scope-level handler for exceptions raised during Activity graph execution.
        /// </summary>
        /// <typeparam name="TExceptionHandler">Typed Activity exception handler implementing
        /// <see cref="IActivityExceptionHandler" />.</typeparam>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.5.-Observability" />
        TReturn AddExceptionHandler<TExceptionHandler>()
            where TExceptionHandler : class, IActivityExceptionHandler;
        
        /// <summary>Sets the resource name associated with the activity definition.</summary>
        /// <param name="resourceName">Resource name used to group Activity executions for resource limits and
        /// observability.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/4.5.-Observability" />
        TReturn SetResourceName(string resourceName);
    }
}
