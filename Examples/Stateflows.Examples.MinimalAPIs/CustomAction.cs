using Stateflows.Actions;
using Stateflows.Extensions.MinimalAPIs;

namespace Stateflows.Examples.MinimalAPIs;

public sealed class CustomAction : IActionEndpoints
{
    public Task ExecuteAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public static void RegisterEndpoints(IEndpointsBuilder endpoints)
        => endpoints.AddGet("/about", () => Results.Ok(new { description = "Action custom endpoint" }));
}
