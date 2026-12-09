using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Stateflows.Common;
using Stateflows.Common.Interfaces;

namespace Stateflows.Extensions.MinimalAPIs;

internal static class BehaviorVersionOpenApi
{
    internal sealed record DefinitionVersions(IReadOnlySet<int> Values);

    public static void Configure(IEndpointConventionBuilder builder, BehaviorClass behaviorClass, bool includeHeader)
    {
        builder.AddOpenApiOperationTransformer((operation, context, cancellationToken) =>
        {
            foreach (var parameter in operation.Parameters?.OfType<OpenApiParameter>() ?? [])
            {
                if (!string.IsNullOrEmpty(parameter.Description))
                    continue;

                parameter.Description = (parameter.In, parameter.Name) switch
                {
                    (ParameterLocation.Path, "instance") =>
                        "Identifier of the behavior instance within this behavior class.",
                    (ParameterLocation.Query, "implicitInitialization") =>
                        "When true, allows automatic initialization of an uninitialized behavior before processing the request. When false, prevents implicit initialization. The default is endpoint-specific.",
                    (ParameterLocation.Query, "stream") =>
                        "When true, returns server-sent events (SSE) using text/event-stream for notifications or updates supported by this endpoint. The connection remains open until the client disconnects. With dispatchOnly=true, returns immediately without a body or subscription instead. When false, returns a non-streaming response.",
                    (ParameterLocation.Query, "dispatchOnly") =>
                        "When true, dispatches the event asynchronously without waiting for processing or a request response, and ignores requestedNotifications. No notification subscriptions are created. Dispatched returns HTTP 202. With stream=true the response has no body; otherwise the standard envelope contains the dispatch result and instance id, with no notifications, response payload, or state snapshot. Defaults to false.",
                    _ => parameter.Description
                };
            }

            if (context.Description.ActionDescriptor.EndpointMetadata
                .OfType<HttpBehaviorVersion.DispatchOnlyEndpoint>().Any(metadata => metadata.Enabled))
            {
                operation.Responses ??= new OpenApiResponses();
                operation.Responses.TryAdd("202", new OpenApiResponse
                {
                    Description = "The event was dispatched without waiting for processing. With stream=true the response is empty; otherwise it contains the standard dispatch-result envelope."
                });
            }

            var endpointVersions = context.Description.ActionDescriptor.EndpointMetadata
                .OfType<DefinitionVersions>().LastOrDefault();
            var versions = (endpointVersions != null
                    ? endpointVersions.Values
                    : context.ApplicationServices.GetServices<IBehaviorProvider>()
                        .Where(provider => provider.IsLocal)
                        .OfType<IVersionedBehaviorProvider>()
                        .SelectMany(provider => provider.BehaviorVersions.TryGetValue(behaviorClass, out var values)
                            ? values : Array.Empty<int>()))
                .Distinct().OrderBy(version => version).ToArray();
            var description = versions.Length > 0
                ? $"Supported behavior definition versions: {string.Join(", ", versions)}."
                : "Supported behavior definition versions are not reported by the provider.";
            operation.Description = string.IsNullOrEmpty(operation.Description)
                ? description
                : $"{operation.Description}\n\n{description}";

            if (includeHeader)
            {
                operation.Parameters ??= [];
                var header = operation.Parameters.FirstOrDefault(parameter =>
                    parameter.In == ParameterLocation.Header &&
                    string.Equals(parameter.Name, EventHeaderNames.BehaviorVersion, StringComparison.OrdinalIgnoreCase));
                if (header == null)
                {
                    operation.Parameters.Add(new OpenApiParameter
                    {
                        Name = EventHeaderNames.BehaviorVersion,
                        In = ParameterLocation.Header,
                        Required = false,
                        Description = "Selects the definition version when initializing a behavior. If omitted, new instances use the newest registered definition and existing instances keep their version. Invalid or unregistered values and values mismatching an existing instance are rejected with HTTP 409. Custom endpoints require an initialized instance; this header does not initialize them. Stateless actions select a version per invocation.",
                        Schema = new OpenApiSchema
                        {
                            Type = JsonSchemaType.Integer,
                            Format = "int32",
                            Minimum = "1",
                            Enum = versions.Length > 0
                                ? versions.Select(version => (JsonNode)JsonValue.Create(version)!).ToList()
                                : null
                        }
                    });
                }
            }

            return Task.CompletedTask;
        });
    }
}
