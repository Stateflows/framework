using Stateflows.Activities.Models;

namespace Stateflows.Activities.Registration;

internal sealed class OutputPinBuilder(Node node) : IOutputPinBuilder
{
    public IOutputPinBuilder SetStreaming(bool streaming = true)
    {
        node.StreamingOutput = streaming;
        return this;
    }
}
