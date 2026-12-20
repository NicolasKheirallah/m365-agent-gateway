using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Infrastructure.Observability;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Server.Authentication;
using M365Gateway.Server.Endpoints;
using M365Gateway.Server.Mcp;
using M365Gateway.Server.Middleware;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options =>
{
    // Tool arguments and admin payloads are bounded; reject oversized requests at the edge.
    options.Limits.MaxRequestBodySize = 256 * 1024;
});

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = false;
    options.UseUtcTimestamp = true;
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
});

builder.Services.AddGatewayInfrastructure(builder.Configuration, builder.Environment.ContentRootPath);
builder.Services.AddHttpContextAccessor();
builder.Services.AddGatewayMcp();
builder.Services.AddAdminOpenApi();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
});

builder.Services.AddAuthentication(GatewayAuthenticationDefaults.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, GatewayAuthenticationHandler>(
        GatewayAuthenticationDefaults.SchemeName, _ => { });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(GatewayAuthenticationDefaults.AgentPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireAssertion(context => context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Agent)));
    options.AddPolicy(GatewayAuthenticationDefaults.AdminPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireAssertion(context => context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Administrator)));
    options.AddPolicy(GatewayAuthenticationDefaults.AuditReadPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireAssertion(context =>
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Administrator) ||
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Auditor)));
    options.AddPolicy(GatewayAuthenticationDefaults.ApproverPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireAssertion(context =>
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Administrator) ||
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Approver)));
    options.AddPolicy(GatewayAuthenticationDefaults.ApprovalMetadataReadPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireAssertion(context =>
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Administrator) ||
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Approver) ||
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Auditor)));
    options.AddPolicy(GatewayAuthenticationDefaults.OperatorPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireAssertion(context =>
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Administrator) ||
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Operator)));
    // Session identity only: every admin role may read its own role. Agents and roleless tokens never pass.
    options.AddPolicy(GatewayAuthenticationDefaults.SessionReadPolicy, policy =>
        policy.RequireAuthenticatedUser().RequireAssertion(context =>
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Administrator) ||
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Approver) ||
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Auditor) ||
            context.User.IsInRole(M365Gateway.Core.Auth.GatewayRoles.Operator)));
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // Forwarded headers are processed only when explicitly enabled by the deployment operator.
    options.ForwardedHeaders = ForwardedHeaders.None;
});

var earlySettings = builder.Configuration.GetSection(GatewaySettings.SectionName).Get<GatewaySettings>() ?? new GatewaySettings();
var configurationErrors = GatewayConfigurationValidator.Validate(earlySettings, builder.Environment, builder.Configuration["AllowedHosts"]);
if (configurationErrors.Count > 0)
{
    throw new InvalidOperationException(
        $"The gateway refuses to start: {configurationErrors.Count} configuration problem(s) found. Fix every setting listed below and start again (see DEPLOYMENT.md):" +
        string.Concat(configurationErrors.Select(error => $"{Environment.NewLine}- {error}")));
}
var otlpEndpoint = earlySettings.Telemetry.OtlpEndpoint;
var otlpUri = !string.IsNullOrWhiteSpace(otlpEndpoint) && Uri.TryCreate(otlpEndpoint, UriKind.Absolute, out var parsedOtlp) ? parsedOtlp : null;

var otel = builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService(
        serviceName: string.IsNullOrWhiteSpace(earlySettings.Telemetry.ServiceName) ? "m365-agent-gateway" : earlySettings.Telemetry.ServiceName,
        serviceVersion: "0.1.0-alpha"));

otel.WithTracing(tracing =>
{
    tracing.AddSource(GatewayTelemetry.SourceName);
    tracing.AddAspNetCoreInstrumentation(options =>
    {
        options.Filter = context => !context.Request.Path.StartsWithSegments("/health");
    });
    if (otlpUri is not null) tracing.AddOtlpExporter(options => options.Endpoint = otlpUri);
});
otel.WithMetrics(metrics =>
{
    metrics.AddMeter(GatewayTelemetry.SourceName);
    metrics.AddAspNetCoreInstrumentation();
    if (otlpUri is not null) metrics.AddOtlpExporter(options => options.Endpoint = otlpUri);
});

var app = builder.Build();

var bootstrapAdmin = app.Services.GetRequiredService<BootstrapAdminProvider>();
bootstrapAdmin.Initialize(app.Environment, app.Services.GetRequiredService<IOptions<GatewaySettings>>());
await DevDataSeeder.EnsureDatabaseAsync(app.Services);
await DevDataSeeder.SeedAsync(app.Services, app.Environment, app.Configuration);
// AGW-FND-003: approvals left Consumed by a crash are settled Indeterminate before any call is accepted.
await InterruptedApprovalRecovery.RecoverAsync(app.Services, CancellationToken.None);
await LogCredentialHealthWarningsAsync(app);

app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            error = "internal_error",
            message = "The gateway could not complete the request safely.",
        }));
    });
});

app.UseHostFiltering();
app.UseMiddleware<SecurityHeadersMiddleware>();
// Pre-authentication limit (AGW-SEC-012) runs before origin validation and credential work.
app.UseMiddleware<PreAuthenticationRateLimitMiddleware>();
app.UseMiddleware<McpOriginValidationMiddleware>();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => Results.Redirect("/admin/"));
app.MapGet(OAuthProtectedResourceMetadata.EndpointPath, (IOptions<GatewaySettings> gatewayOptions, IHostEnvironment hostEnvironment) =>
{
    var metadata = OAuthProtectedResourceMetadata.TryCreate(gatewayOptions.Value, hostEnvironment.IsDevelopment(), out _);
    return metadata is null ? Results.NotFound() : Results.Json(metadata);
}).AllowAnonymous();
app.MapGet("/health/live", (TimeProvider timeProvider) => Results.Json(new
{
    status = "live",
    service = "m365-agent-gateway",
    version = "0.1.0-alpha",
    timestamp = timeProvider.GetUtcNow(),
}));

app.MapGet("/health/ready", async (GatewayDbContext db, IPolicyEngine policyEngine, TimeProvider timeProvider, ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
{
    var logger = loggerFactory.CreateLogger("ReadinessProbe");
    var databaseOk = false;
    try
    {
        using var dbTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        dbTimeout.CancelAfter(TimeSpan.FromSeconds(2));
        databaseOk = await db.Database.CanConnectAsync(dbTimeout.Token);
    }
    catch (Exception ex)
    {
        logger.LogDebug("Database readiness probe failed ({ErrorType}).", ex.GetType().Name);
        databaseOk = false;
    }

    PolicyEngineHealth policyHealth;
    try
    {
        using var policyTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        policyTimeout.CancelAfter(TimeSpan.FromSeconds(3));
        policyHealth = await policyEngine.CheckHealthAsync(policyTimeout.Token);
    }
    catch (Exception ex)
    {
        logger.LogDebug("Policy readiness probe failed ({ErrorType}).", ex.GetType().Name);
        policyHealth = new PolicyEngineHealth(false, "Policy health check unavailable.", policyEngine.Name, timeProvider.GetUtcNow());
    }

    var ready = databaseOk && policyHealth.Healthy;
    var body = new
    {
        status = ready ? "ready" : "not_ready",
        timestamp = timeProvider.GetUtcNow(),
        checks = new
        {
            database = databaseOk ? "ok" : "unavailable",
            policyEngine = policyHealth.Healthy ? "ok" : "unavailable",
        },
    };
    return Results.Json(body, statusCode: ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
});

app.MapAdminEndpoints();
app.MapDelegatedOAuthEndpoints();
app.MapMcp("/mcp").RequireAuthorization(GatewayAuthenticationDefaults.AgentPolicy);

var wwwRoot = app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot");
app.MapFallback("/admin/{*path:nonfile}", (string? path) =>
{
    var indexPath = Path.Combine(wwwRoot, "admin", "index.html");
    if (!File.Exists(indexPath))
    {
        return Results.Json(new
        {
            error = "admin_console_not_built",
            message = "Build apps/admin-console and publish its dist output to src/M365Gateway.Server/wwwroot/admin.",
        }, statusCode: StatusCodes.Status404NotFound);
    }
    return Results.File(File.ReadAllBytes(indexPath), "text/html; charset=utf-8");
});

app.Run();

static async Task LogCredentialHealthWarningsAsync(WebApplication app)
{
    try
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("CredentialHealthStartup");
        var connections = await db.Connections.AsNoTracking()
            .Where(connection => connection.Provider == "graph" && connection.Status == ConnectionStatus.Active)
            .ToListAsync();
        foreach (var connection in connections)
        {
            var credential = configuration.GetSection($"Gateway:ConnectionCredentials:{connection.Id}").Get<ConnectionCredentialSettings>() ?? new ConnectionCredentialSettings();
            if (!credential.IsConfigured())
            {
                var hasActiveAgent = await db.Agents.AnyAsync(agent => agent.ConnectionId == connection.Id && agent.Status == AgentStatus.Active);
                logger.LogWarning("Credential health finding {Severity} {Code} on connection {ConnectionId}: {Description}",
                    hasActiveAgent ? "high" : "medium", "connection_credential_missing", connection.Id,
                    "No server-side client credential is configured for this active Graph connection. Agents using it will fail closed.");
                continue;
            }
            var finding = AdminEndpoints.BuildCredentialFileFinding(connection.Name, credential, now);
            if (finding is not null)
            {
                logger.LogWarning("Credential health finding {Severity} {Code} on connection {ConnectionId}: {Description}",
                    finding.Severity, finding.Code, connection.Id, finding.Description);
            }
        }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CredentialHealthStartup")
            .LogWarning("Credential health startup check unavailable ({ErrorType}).", ex.GetType().Name);
    }
}

public partial class Program;
