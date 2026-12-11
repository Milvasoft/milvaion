using Asp.Versioning;
using Milvaion.Application.Utils.Projects;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Milvaion.Api.Hubs;
using Milvaion.Api.Services;
using Milvaion.Api.Utils;
using Milvaion.Application.Utils.Extensions;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Logging;
using Milvaion.Infrastructure.Utils.OpenApi;
using Milvasoft.Components.OpenApi;
using Milvasoft.Core.Exceptions;
using Milvasoft.Core.MultiLanguage.Builder;
using Milvasoft.Identity.Builder;
using Milvasoft.Localization.Builder;
using Milvasoft.Localization.Resx;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Debugging;
using System.IdentityModel.Tokens.Jwt;
using System.IO.Compression;
using System.Reflection;
using System.Security.Claims;

namespace Milvaion.Api.AppStartup;

public static partial class StartupExtensions
{
    /// <summary>
    /// Adds authorization services.
    /// </summary>
    /// <param name="services"></param>
    /// <param name="configuration"></param>
    /// <returns></returns>
    public static IServiceCollection AddAuthorization(this IServiceCollection services, IConfigurationManager configuration)
    {
        var identityBuilder = services.AddMilvaIdentity<User, int>(configuration)
                                      .WithOptions()
                                      .WithDefaultTokenManager()
                                      .WithDefaultUserManager();

        services.AddSingleton(identityBuilder.IdentityOptions);

        // Bare [Auth] endpoints authenticate through the same issuer-routing policy scheme as [Auth(permission)] does,
        // so a Keycloak token is only ever handed to the OIDC scheme. Listing the local and OIDC schemes side by side
        // here would make the local scheme try (and reject) the Keycloak token, and its OnAuthenticationFailed
        // short-circuits the request with a 401 before the OIDC result is used. The routing is always on, because an
        // OIDC provider can be added in the panel at any time.
        services.AddAuthorizationBuilder()
                .SetDefaultPolicy(new AuthorizationPolicyBuilder(MultiBearerAuthenticationScheme, ApiKeyAuthenticationDefaults.AuthenticationScheme)
                                      .RequireAuthenticatedUser()
                                      .Build());

        services.AddScoped<ApiKeyStore>();
        services.AddScoped<IApiKeyCacheInvalidator>(sp => sp.GetRequiredService<ApiKeyStore>());
        services.AddScoped<IApiKeyGenerator, ApiKeyGenerator>();

        services.AddSingleton<OidcBearerOptionsCache>();

        var localIssuer = identityBuilder.IdentityOptions.Token.TokenValidationParameters.ValidIssuer;

        // The default bearer handling is a policy scheme that routes each token to the local or the external scheme by
        // its issuer, so a plain [Auth] endpoint accepts both. The api key scheme stays separate (the default
        // authorization policy names it and it is keyed off the X-ApiKey header).
        services.AddAuthentication(option =>
        {
            option.DefaultAuthenticateScheme = MultiBearerAuthenticationScheme;
            option.DefaultChallengeScheme = MultiBearerAuthenticationScheme;
            option.DefaultScheme = MultiBearerAuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            options.RequireHttpsMetadata = false;
            options.Authority = identityBuilder.IdentityOptions.Token.TokenValidationParameters.ValidIssuer;
            options.TokenValidationParameters = identityBuilder.IdentityOptions.Token.TokenValidationParameters;

            options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(60);

            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = ReadHubAccessToken,

                // This event is fired when the token is not provided or after OnForbidden and OnAuthenticationFailed events.
                OnChallenge = context =>
                {
                    // We will add this check and response rewrite when the token is not provided.
                    // At the same time, since I set the response code in the OnForbidden and OnAuthenticationFailed events, it was added in order not to rewrite the response a second time.
                    if (!(context.Response.StatusCode == StatusCodes.Status403Forbidden || context.Response.StatusCode == StatusCodes.Status401Unauthorized))
                    {
                        // Since this scenario will work when a token is not sent to an endpoint that requires authorization, I set the response to 401.
                        context.HttpContext.Response.ThrowWithUnauthorized();
                    }

                    return Task.CompletedTask;
                },
                OnForbidden = context =>
                {
                    return Task.CompletedTask;
                },
                OnAuthenticationFailed = context =>
                {
                    // Following if statement is redirects OnAuthenticationFailed again on 419.
                    // An anonymous endpoint (login, token refresh...) has no use for the token, so a stale one must not fail it.
                    if (context.Response.StatusCode is StatusCodes.Status419AuthenticationTimeout or StatusCodes.Status401Unauthorized
                        || context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
                        return Task.CompletedTask;

                    if (context.Exception is SecurityTokenExpiredException)
                    {
                        context.Response.StatusCode = StatusCodes.Status419AuthenticationTimeout;
                        throw new MilvaUserFriendlyException();
                    }
                    else
                    {
                        // Invalid token
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        throw new MilvaUserFriendlyException();
                    }
                }
            };
        })
        .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationDefaults.AuthenticationScheme, _ => { })
        .AddScheme<AuthenticationSchemeOptions, ExternalBearerHandler>(OidcAuthenticationScheme, _ => { })
        .AddPolicyScheme(MultiBearerAuthenticationScheme, MultiBearerAuthenticationScheme, policyOptions =>
        {
            policyOptions.ForwardDefaultSelector = context => SelectBearerScheme(context, localIssuer);
        });

        // Refused requests are written to the audit log.
        services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, AuditingAuthorizationResultHandler>();

        return services;
    }

    /// <summary>
    /// The scheme name for tokens issued by an external OpenID Connect provider, kept alongside the
    /// local bearer scheme and the api key scheme.
    /// </summary>
    public const string OidcAuthenticationScheme = "Oidc";

    /// <summary>
    /// The default bearer scheme: a policy scheme that forwards each token to the local or the external
    /// scheme based on its issuer.
    /// </summary>
    public const string MultiBearerAuthenticationScheme = "MultiBearer";

    /// <summary>
    /// Picks the scheme for the incoming bearer token. Milvaion's own tokens carry no issuer, or the configured one, and
    /// are decided here without consulting the providers, so password sign-in does not depend on them. Non-bearer
    /// requests fall through to the local scheme, which challenges as before.
    /// </summary>
    private static string SelectBearerScheme(HttpContext context, string localIssuer)
    {
        var issuer = ReadBearerIssuer(context);

        return string.IsNullOrEmpty(issuer) || string.Equals(issuer, localIssuer, StringComparison.Ordinal)
            ? JwtBearerDefaults.AuthenticationScheme
            : OidcAuthenticationScheme;
    }

    /// <summary>
    /// Reads the issuer of the request's bearer token without validating it. Null when there is no readable token.
    /// </summary>
    internal static string ReadBearerIssuer(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();

        // Browsers cannot set headers on a WebSocket, so the hub receives its token in the query string.
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? header["Bearer ".Length..].Trim()
            : GetHubAccessToken(context);

        return string.IsNullOrEmpty(token) ? null : TryReadIssuer(token);
    }

    /// <summary>
    /// Returns the <c>access_token</c> query value on hub requests. Limited to the hub so that tokens are not
    /// accepted from, and therefore not put in, the URL of any other endpoint.
    /// </summary>
    private static string GetHubAccessToken(HttpContext context)
        => context.Request.Path.StartsWithSegments(JobsHub.Route) ? context.Request.Query["access_token"].ToString() : null;

    private static Task ReadHubAccessToken(MessageReceivedContext context)
    {
        var token = GetHubAccessToken(context.HttpContext);

        if (!string.IsNullOrEmpty(token))
            context.Token = token;

        return Task.CompletedTask;
    }

    private static string TryReadIssuer(string token)
    {
        try
        {
            var handler = new JwtSecurityTokenHandler();

            return handler.CanReadToken(token) ? handler.ReadJwtToken(token).Issuer : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Claim types only Milvaion may set.</summary>
    private static readonly HashSet<string> _reservedClaimTypes = new(StringComparer.Ordinal)
    {
        ClaimTypes.Role,
        ClaimTypes.Name,
        MilvaionClaimTypes.UserId,
        ApiKeyAuthenticationDefaults.ApiKeyIdClaimName,
        ApiKeyAuthenticationDefaults.ApiKeyProjectIdClaimName
    };

    /// <summary>
    /// Builds the bearer options of an OIDC provider. Tokens are validated against the provider's metadata
    /// and, on validation, the user is provisioned locally and the request principal is enriched with
    /// the permission claims the authorization stack matches on. Identity comes from the provider;
    /// permissions stay owned in Milvaion.
    /// </summary>
    internal static JwtBearerOptions BuildOidcBearerOptions(ResolvedIdentityProvider provider)
    {
        var oidc = provider.Oidc;

        var options = new JwtBearerOptions
        {
            Authority = oidc.Authority,

            // Keep the raw JWT claim names (sub, preferred_username, roles, email, given_name, ...) instead of
            // remapping them to the legacy WS-* URIs, so the provisioning below can read them by their standard
            // names. Without this, FindFirst("sub") returns null because "sub" is remapped to nameidentifier.
            MapInboundClaims = false,
            RequireHttpsMetadata = oidc.RequireHttpsMetadata
        };

        // When the API reaches the provider on a different host than the browser (containerized API vs a
        // browser on the host), discovery and the JWKS come from here instead of the browser-facing Authority.
        if (!string.IsNullOrWhiteSpace(oidc.MetadataAddress))
            options.MetadataAddress = oidc.MetadataAddress;

        if (!string.IsNullOrWhiteSpace(oidc.Audience))
            options.Audience = oidc.Audience;

        // The token issuer can differ from the discovery host in that split setup, so accept the configured list. Empty falls back to the issuer from the discovery document.
        var validIssuers = oidc.GetValidIssuers();

        options.TokenValidationParameters = new TokenValidationParameters
        {
            // The name of the request is the one of the account, added below. The one in the token may be somebody else's.
            NameClaimType = ClaimTypes.Name,
            RoleClaimType = ClaimTypes.Role,
            ValidateAudience = !string.IsNullOrWhiteSpace(oidc.Audience),
            ValidateIssuer = true,
            ValidIssuers = validIssuers.Length > 0 ? validIssuers : null
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = ReadHubAccessToken,

            // Logged under our own category so it is not caught by the JwtBearerHandler log filter that
            // suppresses "ProcessingMessageFailed". Surfaces the real reason (issuer, metadata, signature).
            OnAuthenticationFailed = context =>
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("OidcAuthentication");
                logger.LogWarning(context.Exception, "OIDC bearer authentication failed.");
                return Task.CompletedTask;
            },
            OnTokenValidated = async context =>
            {
                if (context.Principal?.Identity is not ClaimsIdentity identity)
                    return;

                var principal = context.Principal;

                string First(string type) => principal.FindFirst(type)?.Value;

                var subject = First(oidc.SubjectClaim) ?? First("sub");

                // Accepting it would keep whatever role claims the token itself carries.
                if (string.IsNullOrWhiteSpace(subject))
                {
                    context.Fail("The token has no subject.");
                    return;
                }

                var assertedRoles = principal.FindAll(oidc.RolesClaim).Select(c => c.Value).ToList();
                var (roleNames, localRoleNames) = oidc.ResolveRoles(assertedRoles);

                var descriptor = new ExternalIdentityDescriptor
                {
                    Provider = ExternalProvider.Oidc,
                    Issuer = First("iss") ?? oidc.Authority,
                    RoleOwner = oidc.Authority,
                    OwnsUnassignedRoles = string.Equals(provider.Name, IdentityProviderSnapshot.ConfigurationOidcName, StringComparison.OrdinalIgnoreCase),
                    Subject = subject,
                    UserName = First(oidc.NameClaim) ?? First("preferred_username") ?? subject,
                    Email = First("email"),
                    Name = First("given_name") ?? First("name"),
                    Surname = First("family_name"),
                    RoleNames = roleNames,
                    LocalRoleNames = localRoleNames,
                    ProjectGrants = oidc.ResolveProjects(assertedRoles)
                };

                // Cache-first resolve, provisioning under a per-identity distributed lock on a miss, lives in
                // the service: most requests do no database work and the sign-in request burst resolves to a
                // single provision instead of racing inserts.
                var externalIdentityService = context.HttpContext.RequestServices.GetRequiredService<IExternalIdentityService>();

                var claims = await externalIdentityService.GetOrBuildClaimsAsync(descriptor, context.HttpContext.RequestAborted);

                if (claims.Count == 0)
                {
                    context.Fail("The user is locked.");
                    return;
                }

                // Permissions, the account and the project are decided by Milvaion. Claims of the types it trusts for
                // them may only be the ones resolved above, not what the provider put in the token.
                foreach (var claim in identity.Claims.Where(c => _reservedClaimTypes.Contains(c.Type)).ToList())
                    identity.TryRemoveClaim(claim);

                identity.AddClaims(claims);
            }
        };

        // Validates the options and sets up the discovery document and key retrieval, as AddJwtBearer would.
        new JwtBearerPostConfigureOptions().PostConfigure(OidcAuthenticationScheme, options);

        return options;
    }

    /// <summary>
    /// Adds api versioning.
    /// </summary>
    /// <param name="services"></param>
    /// <returns></returns>
    public static IServiceCollection AddVersioning(this IServiceCollection services)
    {
        services.AddApiVersioning(x =>
        {
            x.AssumeDefaultVersionWhenUnspecified = true;
            x.DefaultApiVersion = ApiVersion.Default;
            x.ReportApiVersions = true;
            x.ApiVersionReader = ApiVersionReader.Combine(new QueryStringApiVersionReader("api-version"),
                                                          new HeaderApiVersionReader("api-version"),
                                                          new UrlSegmentApiVersionReader());
        }).AddApiExplorer(x =>
        {
            x.GroupNameFormat = "'v'V";
            x.SubstituteApiVersionInUrl = true;
        });

        return services;
    }

    /// <summary>
    /// Adds api versioning.
    /// </summary>
    /// <param name="services"></param>
    /// <param name="configuration"></param>
    /// <returns></returns>
    public static IServiceCollection AddCorsFromConfiguration(this IServiceCollection services, IConfiguration configuration)
    {
        var corsConfig = configuration.GetSection("Cors").Get<CorsOptionsConfig>() ?? throw new InvalidOperationException("Cors configuration missing");

        if (corsConfig.Policies.Count == 0)
            throw new InvalidOperationException("No CORS policies defined");

        services.AddCors(options =>
        {
            foreach (var (policyName, policy) in corsConfig.Policies)
            {
                options.AddPolicy(policyName, corsBuilder =>
                {
                    // ORIGINS
                    if (policy.Origins.Any(x => x.Equals("All", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (policy.AllowCredentials)
                            throw new InvalidOperationException(
                                $"CORS '{policyName}': When AllowCredentials=true cannot use Origins=All.");

                        corsBuilder.AllowAnyOrigin();
                    }
                    else
                    {
                        corsBuilder.WithOrigins(policy.Origins);
                    }

                    // METHODS
                    if (policy.Methods.Any(x => x.Equals("All", StringComparison.OrdinalIgnoreCase)))
                        corsBuilder.AllowAnyMethod();
                    else
                        corsBuilder.WithMethods(policy.Methods);

                    // HEADERS
                    if (policy.Headers.Any(x => x.Equals("All", StringComparison.OrdinalIgnoreCase)))
                        corsBuilder.AllowAnyHeader();
                    else
                        corsBuilder.WithHeaders(policy.Headers);

                    if (policy.ExposedHeaders.Length != 0)
                        corsBuilder.WithExposedHeaders(policy.ExposedHeaders);

                    // CREDENTIALS
                    if (policy.AllowCredentials)
                        corsBuilder.AllowCredentials();
                    else
                        corsBuilder.DisallowCredentials();
                });
            }
        });

        return services;
    }

    /// <summary>
    /// Adds openapi services.
    /// </summary>
    /// <param name="services"></param>
    /// <param name="assemblies"></param>
    /// <returns></returns>
    public static IServiceCollection AddOpenApi(this IServiceCollection services, Assembly[] assemblies)
    {
        services.AddXmlComponentsForOpenApi(assemblies);

        services.AddOpenApi(GlobalConstant.DefaultApiVersion, options =>
        {
            // Specify the OpenAPI version to use
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_0;
            options.AddDocumentTransformer<ApiInfoTransformer>();
            options.AddSchemaTransformer<ExampleSchemaTransformer>();

            options.AddMilvaTransformers();
        });

        return services;
    }

    /// <summary>
    /// Adds brotli and gzip response compression.
    /// </summary>
    /// <param name="services"></param>
    public static void AddAndConfigureResponseCompression(this IServiceCollection services)
    {
        services.AddResponseCompression(options =>
        {
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });

        services.Configure<BrotliCompressionProviderOptions>(options =>
        {
            options.Level = CompressionLevel.Fastest;
        });

        services.Configure<GzipCompressionProviderOptions>(options =>
        {
            options.Level = CompressionLevel.Fastest;
        });
    }

    /// <summary>
    /// Adds milva multi language services.
    /// </summary>
    /// <param name="services"></param>
    /// <param name="configuration"></param>
    public static void AddMultiLanguageSupport(this IServiceCollection services, IConfigurationManager configuration)
    {
        services.AddMilvaLocalization(configuration)
                .WithResxManager<SharedResource>()
                .PostConfigureResxLocalizationOptions(opt =>
                {
                    opt.ResourcesPath = Path.Combine(GlobalConstant.LocalizationResourcesFolderName, GlobalConstant.ResourcesFolderName);
                    opt.ResourcesFolderPath = Path.Combine(Environment.CurrentDirectory, GlobalConstant.LocalizationResourcesFolderName, GlobalConstant.ResourcesFolderName);
                });

        services.AddMilvaMultiLanguage()
                .WithDefaultMultiLanguageManager();
    }

    /// <summary>
    /// Adds serilog logging services.
    /// </summary>
    /// <param name="builder"></param>
    public static void AddObservibilityAndLogging(this WebApplicationBuilder builder)
    {
        // Serilog logs to console.
        SelfLog.Enable(Console.Error);

        builder.Host.UseSerilog((_, lc) => lc.ReadFrom.Configuration(builder.Configuration).ApplyLoggingFromConfig(builder));

        var enabled = builder.Configuration.GetSection("MilvaionConfig:OpenTelemetry:Enabled").Get<bool>();

        if (!enabled)
            Log.Logger.Information("OpenTelemetry observability disabled.");

        var serviceName = builder.Configuration.GetSection("MilvaionConfig:OpenTelemetry:Service")?.Get<string>() ?? "milvaion-api";
        var environment = builder.Configuration.GetSection("MilvaionConfig:OpenTelemetry:Environment")?.Get<string>() ?? Environment.GetEnvironmentVariable("MILVA_ENV");
        var job = builder.Configuration.GetSection("MilvaionConfig:OpenTelemetry:Job")?.Get<string>() ?? "api";
        var instance = builder.Configuration.GetSection("MilvaionConfig:OpenTelemetry:Instance")?.Get<string>() ?? Environment.MachineName;

        builder.Services.AddOpenTelemetry()
                        .ConfigureResource(resource => resource.AddService(serviceName).AddAttributes(
                        [
                            new KeyValuePair<string, object>("service", serviceName),
                            new KeyValuePair<string, object>("environment", environment),
                            new KeyValuePair<string, object>("job", job),
                            new KeyValuePair<string, object>("instance", instance),
                        ]))
                        .WithMetrics(metricBuilder =>
                        {
                            string[] diagnosticsMetrics =
                            [
                                "System.Net.Http",
                                "System.Net.NameResolution",
                                "System.Threading",
                                "System.Runtime",
                                "Microsoft.EntityFrameworkCore"
                            ];

                            metricBuilder.AddMeter(serviceName)
                                         .ConfigureResource(resource => resource.AddService(serviceName))
                                         .SetExemplarFilter(ExemplarFilterType.TraceBased)
                                         .AddAspNetCoreInstrumentation()
                                         .AddHttpClientInstrumentation()
                                         .AddProcessInstrumentation()
                                         .AddNpgsqlInstrumentation()
                                         .AddMeter(diagnosticsMetrics)
                                         .AddMeter(Infrastructure.Telemetry.BackgroundServiceMetrics.MeterName) // Custom background service metrics
                                         .AddPrometheusExporter(); // Expose metrics via HTTP endpoint
                        })
                        .WithTracing(tracingBuilder =>
                        {
                            tracingBuilder.AddSource(GlobalConstant.ActivitySource.Name)
                                          .ConfigureResource(resource => resource.AddService(serviceName).AddAttributes(
                                          [
                                              new KeyValuePair<string, object>("service", serviceName),
                                              new KeyValuePair<string, object>("environment", environment),
                                              new KeyValuePair<string, object>("job", job),
                                              new KeyValuePair<string, object>("instance", instance),
                                          ]))
                                          .AddAspNetCoreInstrumentation(options =>
                                          {
                                              options.RecordException = true;

                                              // The path of a webhook is its credential.
                                              options.Filter = context => !context.Request.Path.StartsWithSegments(Services.Webhooks.WebhookService.Path);
                                          })
                                          .AddHttpClientInstrumentation()
                                          .AddNpgsql()
                                          .AddEntityFrameworkCoreInstrumentation();
                        });
    }

    private static LoggerConfiguration ApplyLoggingFromConfig(this LoggerConfiguration loggerConfig, WebApplicationBuilder builder)
    {
        var seqEnabled = builder.Configuration.GetSection("MilvaionConfig:Logging:Seq:Enabled").Get<bool>();

        if (seqEnabled)
        {
            var seqUri = builder.Configuration.GetSection("MilvaionConfig:Logging:Seq:Uri").Get<string>();

            if (!string.IsNullOrWhiteSpace(seqUri))
                loggerConfig.WriteTo.Seq(seqUri);
        }

        loggerConfig.Enrich.WithProperty("AppName", "milvaion-api")
                    .Enrich.WithProperty("Environment", MilvaionExtensions.GetCurrentEnvironment())
                    .Enrich.With(new RemoveTypeTagEnricher());

        loggerConfig.Filter.ByExcluding(logEvent => logEvent.Properties.ContainsKey("RequestPath") &&
                                                    GlobalConstant.IgnoringLogPaths.Any(p => logEvent.Properties["RequestPath"].ToString().Contains(p)));

        loggerConfig.Filter.ByExcluding(logEvent =>
            logEvent.Properties.TryGetValue("SourceContext", out var sourceContext)
            && sourceContext.ToString().Contains("JwtBearerHandler")
            && logEvent.Properties.TryGetValue("EventId", out var eventId)
            && eventId.ToString().Contains("ProcessingMessageFailed"));

        return loggerConfig;
    }
}