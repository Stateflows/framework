namespace Stateflows.Common
{
    /// <summary>Requests the current status and metadata of a behavior instance.</summary>
    [NoTracing, NoDeduplication]
    public sealed class BehaviorInfoRequest : IRequest<BehaviorInfo>
    {
        /// <summary>Allows a runtime to return only the definition version and lifecycle status.</summary>
        /// <remarks>Runtimes may serve this read-only projection while activity work is running. Other metadata may be omitted; runtimes without projection support may return full information.</remarks>
        public bool DefinitionVersionOnly { get; set; }
    }
}
