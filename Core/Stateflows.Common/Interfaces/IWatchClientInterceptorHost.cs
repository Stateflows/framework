using Stateflows.Common.Engine;

namespace Stateflows.Common;

internal interface IWatchClientInterceptorHost
{
    void SetWatchClientInterceptor(ClientInterceptor interceptor);
}
