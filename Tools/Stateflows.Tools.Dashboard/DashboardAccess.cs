using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;

namespace Stateflows.Tools.Dashboard;

internal sealed class DashboardAccess
{
    internal const string Scheme = "Stateflows.Dashboard";
    internal const string TokenKey = "Stateflows:Dashboard:AccessToken";
    internal const string Document = "behavior-openapi";
    internal static readonly object Endpoint = new EndpointMarker();
    private sealed class EndpointMarker;
    private readonly byte[]? hash;

    public DashboardAccess(IConfiguration configuration)
    {
        var token = configuration[TokenKey];
        if (token is null) return;
        if (token.Length < 32 || token.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
            throw new InvalidOperationException($"Set {TokenKey} to a random base64url or hexadecimal token of at least 32 characters.");
        hash = Hash(token);
    }

    internal bool IsConfigured => hash is not null;
    internal bool Matches(string token) => hash is not null && CryptographicOperations.FixedTimeEquals(hash, Hash(token));
    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    internal static void Register(IServiceCollection services)
    {
        services.AddSingleton<DashboardAccess>();
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, Handler>(Scheme, _ => { });
        services.AddAuthorizationBuilder().AddPolicy(Scheme, policy => policy
            .AddAuthenticationSchemes(Scheme)
            .RequireAuthenticatedUser()
            .RequireAssertion(context => context.User.Identities.Any(identity => identity.AuthenticationType == Scheme && identity.IsAuthenticated)));
        services.Configure<AuthorizationOptions>(options =>
        {
            var policy = options.GetPolicy(Scheme)!;
            foreach (var name in new[] { Inspection.InspectionOptions.DefaultReadPolicy, Inspection.InspectionOptions.DefaultLivePolicy })
                if (options.GetPolicy(name) is null) options.AddPolicy(name, policy);
        });
        services.AddOpenApi(Document, options =>
        {
            options.ShouldInclude = description => description.GroupName == Document;
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes[Scheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer" };
                document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(Scheme, document)] = [] }];
                return Task.CompletedTask;
            });
        });
    }

    private sealed class Handler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder, DashboardAccess access) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Context.GetEndpoint()?.Metadata.GetMetadata<EndpointMarker>() is null)
                return Task.FromResult(AuthenticateResult.NoResult());

            const string prefix = "Bearer ";
            var authorization = Request.Headers.Authorization.ToString();
            if (!authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(AuthenticateResult.NoResult());
            if (!access.Matches(authorization[prefix.Length..]))
                return Task.FromResult(AuthenticateResult.Fail("Invalid dashboard access token."));
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, DashboardAccess.Scheme)], DashboardAccess.Scheme);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), DashboardAccess.Scheme)));
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.Headers[HeaderNames.WWWAuthenticate] = "Bearer";
            return base.HandleChallengeAsync(properties);
        }
    }
}
