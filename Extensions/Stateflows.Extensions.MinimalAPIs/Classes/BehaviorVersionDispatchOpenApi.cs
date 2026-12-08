using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Stateflows.Common;

namespace Stateflows.Extensions.MinimalAPIs;

internal sealed class BehaviorVersionDispatchOpenApiOptions : IConfigureNamedOptions<OpenApiOptions>
{
    public void Configure(OpenApiOptions options) => Configure(null, options);
    public void Configure(string? name, OpenApiOptions options)
        => options.AddDocumentTransformer<BehaviorVersionDispatchOpenApi>();
}

internal sealed class BehaviorVersionDispatchOpenApi : IOpenApiDocumentTransformer
{
    private const string VersionsExtension = "x-stateflows-behavior-versions";
    private sealed record Branch(BehaviorVersionDispatchGroup Group, string? Method, OpenApiOperation Operation,
        IReadOnlySet<int> Versions, EmbeddedEndpointDispatchBranch? Embedded);
    private sealed record ContentBranch(IDictionary<string, OpenApiMediaType>? Content, IReadOnlySet<int> Versions);
    private static readonly ConditionalWeakTable<OpenApiDocument, List<Branch>> Captured = new();

    public static void Capture(OpenApiOperation operation, OpenApiOperationTransformerContext context,
        BehaviorVersionDispatchGroup group, IReadOnlySet<int> versions)
    {
        if (!group.RequiresDispatch)
            return;
        if (context.Document == null)
            throw new InvalidOperationException("Version-dispatched OpenAPI operations require a document generation context.");
        // Keep the native operation reference so subsequent user and payload transformers remain effective.
        Captured.GetOrCreateValue(context.Document).Add(new(group, context.Description.HttpMethod, operation, versions,
            context.Description.ActionDescriptor.EndpointMetadata.OfType<EmbeddedEndpointDispatchBranch>().FirstOrDefault()));
    }

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        if (!Captured.TryGetValue(document, out var captured))
            return Task.CompletedTask;
        var published = new HashSet<OpenApiOperation>(
            document.Paths.Values.SelectMany(path => path.Operations?.Values.AsEnumerable() ?? []), ReferenceEqualityComparer.Instance);
        foreach (var group in captured.GroupBy(branch => (branch.Group, branch.Method)))
        {
            var branches = group.ToArray();
            var aggregate = branches.Select(branch => branch.Operation).LastOrDefault(published.Contains);
            if (aggregate == null || branches.Length < 2)
                continue;

            var versions = branches.SelectMany(branch => branch.Versions).Distinct().Order().ToArray();
            var variants = new JsonArray(branches.Select(branch => (JsonNode)new JsonObject
            {
                ["versions"] = VersionArray(branch.Versions),
                ["operation"] = JsonNode.Parse(Serialize(branch.Operation))
            }).ToArray());
            var selection = branches.Any(branch => branch.Embedded != null)
                ? "The instance's definition version and active behavior scope select the operation before parameter binding. " +
                  "The most deeply nested active scope takes precedence; equally deep scopes use registration order. "
                : "The instance's definition version selects the operation before parameter binding. ";
            var description = $"Supported behavior definition versions: {string.Join(", ", versions)}. " + selection +
                "Different version-specific body shapes must be mutually exclusive (oneOf).";
            var details = string.Join("\n\n", branches.Select(branch =>
                $"Versions {string.Join(", ", branch.Versions.Order())}" +
                (branch.Embedded == null ? "" : $", scope {branch.Embedded.Scope ?? "root"}") +
                $": {branch.Operation.Description}"));

            var parameters = branches.SelectMany(branch => branch.Operation.Parameters?.Select(parameter => (Parameter: parameter, branch.Versions)) ?? [])
                .GroupBy(entry => (entry.Parameter.In, entry.Parameter.Name))
                .Select(group =>
                {
                    var source = group.First().Parameter;
                    var parameter = new OpenApiParameter
                    {
                        Name = source.Name, In = source.In, Description = source.Description,
                        Deprecated = source.Deprecated, AllowEmptyValue = source.AllowEmptyValue,
                        Style = source.Style, Explode = source.Explode, AllowReserved = source.AllowReserved,
                        Content = source.Content, Example = source.Example, Examples = source.Examples,
                        Extensions = source.Extensions
                    };
                    parameter.Required = parameter.In == ParameterLocation.Path ||
                        (group.Count() == branches.Length && group.All(entry => entry.Parameter.Required));
                    parameter.Schema = Union(group.Where(entry => entry.Parameter.Schema != null)
                        .Select(entry => (entry.Parameter.Schema!, entry.Versions)));
                    if (parameter.In == ParameterLocation.Header &&
                        string.Equals(parameter.Name, EventHeaderNames.BehaviorVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        parameter.Schema = new OpenApiSchema
                        {
                            Type = JsonSchemaType.Integer, Format = "int32", Minimum = "1",
                            Enum = versions.Select(version => (JsonNode)JsonValue.Create(version)!).ToList()
                        };
                    }
                    return (IOpenApiParameter)parameter;
                }).ToList();
            var requestBodies = branches.Where(branch => branch.Operation.RequestBody != null).ToArray();
            var requestBody = requestBodies.Length == 0 ? null : new OpenApiRequestBody
            {
                Description = requestBodies[0].Operation.RequestBody!.Description,
                Extensions = requestBodies[0].Operation.RequestBody!.Extensions,
                Required = branches.All(branch => branch.Operation.RequestBody?.Required == true),
                Content = MergeContent(requestBodies.Select(branch => new ContentBranch(branch.Operation.RequestBody!.Content, branch.Versions)))
            };
            var responses = new OpenApiResponses();
            foreach (var responseGroup in branches.SelectMany(branch =>
                         branch.Operation.Responses?.Select(response => (response.Key, Response: response.Value, branch.Versions)) ?? [])
                     .GroupBy(entry => entry.Key))
            {
                var source = responseGroup.First().Response;
                responses[responseGroup.Key] = new OpenApiResponse
                {
                    Description = source.Description, Headers = source.Headers, Links = source.Links, Extensions = source.Extensions,
                    Content = MergeContent(responseGroup.Select(entry => new ContentBranch(entry.Response.Content, entry.Versions)))
                };
            }
            var security = branches.SelectMany(branch =>
            {
                var requirements = branch.Operation.Security ?? document.Security;
                return requirements is { Count: > 0 } ? requirements : [new OpenApiSecurityRequirement()];
            }).ToList();

            aggregate.Description = description + "\n\n" + details;
            aggregate.Parameters = parameters;
            aggregate.RequestBody = requestBody;
            aggregate.Responses = responses;
            aggregate.Security = security;
            aggregate.Extensions ??= new Dictionary<string, IOpenApiExtension>();
            aggregate.Extensions[VersionsExtension] = new JsonNodeExtension(VersionArray(versions));
            aggregate.Extensions["x-stateflows-version-operations"] = new JsonNodeExtension(variants);
        }
        Captured.Remove(document);
        return Task.CompletedTask;
    }

    private static Dictionary<string, OpenApiMediaType> MergeContent(IEnumerable<ContentBranch> branches)
        => branches.SelectMany(branch => branch.Content?.Select(content => (content.Key, Media: content.Value, branch.Versions)) ?? [])
            .GroupBy(entry => entry.Key)
            .ToDictionary(group => group.Key, group => new OpenApiMediaType(group.First().Media)
            {
                Schema = Union(group.Where(entry => entry.Media.Schema != null).Select(entry => (entry.Media.Schema!, entry.Versions)))
            });

    private static IOpenApiSchema? Union(IEnumerable<(IOpenApiSchema Schema, IReadOnlySet<int> Versions)> alternatives)
    {
        var schemas = alternatives.GroupBy(entry => Serialize(entry.Schema)).ToArray();
        if (schemas.Length == 0)
            return null;
        if (schemas.Length == 1)
            return schemas[0].First().Schema;
        return new OpenApiSchema
        {
            OneOf = schemas.Select(group => (IOpenApiSchema)new OpenApiSchema
            {
                AllOf = [group.First().Schema],
                Extensions = new Dictionary<string, IOpenApiExtension>
                {
                    [VersionsExtension] = new JsonNodeExtension(VersionArray(group.SelectMany(entry => entry.Versions)))
                }
            }).ToList()
        };
    }

    private static JsonArray VersionArray(IEnumerable<int> versions)
        => new(versions.Distinct().Order().Select(version => (JsonNode)JsonValue.Create(version)!).ToArray());

    private static string Serialize(IOpenApiSerializable value)
    {
        using var text = new StringWriter();
        var writer = new OpenApiJsonWriter(text);
        value.SerializeAsV31(writer);
        return text.ToString();
    }
}
