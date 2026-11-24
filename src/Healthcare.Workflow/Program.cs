using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Healthcare.Workflow.Application;
using Healthcare.Workflow.Domain;
using Healthcare.Workflow.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Yarp.ReverseProxy.Configuration;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;
var service = configuration["SERVICE"] ?? "gateway";
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
builder.Services.AddHealthChecks();
builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService($"healthcare-{service}"))
    .WithTracing(tracing => tracing.AddAspNetCoreInstrumentation().AddOtlpExporter())
    .WithMetrics(metrics => metrics.AddAspNetCoreInstrumentation().AddOtlpExporter());

if (service == "gateway")
{
    var targets = new Dictionary<string, string>
    {
        ["access"] = configuration["ACCESS_URL"] ?? "http://access:8080",
        ["clinical"] = configuration["CLINICAL_URL"] ?? "http://clinical:8080",
        ["revenue"] = configuration["REVENUE_URL"] ?? "http://revenue:8080",
        ["fhir"] = configuration["FHIR_URL"] ?? "http://api:8080",
        ["portal"] = configuration["PORTAL_URL"] ?? "http://portal:8080"
    };
    var routes = targets.Keys.Select(key => new RouteConfig
    {
        RouteId = key, ClusterId = key,
        Match = new RouteMatch { Path = key switch { "portal" => "/{**rest}", "fhir" => "/fhir/{**rest}", _ => $"/api/{key}/{{**rest}}" } },
        AuthorizationPolicy = key == "fhir" ? "fhir" : null
    }).ToArray();
    var clusters = targets.Select(target => new ClusterConfig
    {
        ClusterId = target.Key, Destinations = new Dictionary<string, DestinationConfig>
        {
            ["primary"] = new() { Address = target.Value }
        }
    }).ToArray();
    builder.Services.AddReverseProxy().LoadFromMemory(routes, clusters);
}
if (service is "gateway" or "access" or "clinical" or "revenue")
{
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
    {
        options.Authority = configuration["OIDC_AUTHORITY"] ?? "http://localhost:8180/realms/healthcare";
        if (configuration["OIDC_METADATA"] is { } metadata)
            options.MetadataAddress = metadata;
        options.RequireHttpsMetadata = configuration.GetValue("OIDC_REQUIRE_HTTPS", true);
        options.Audience = "healthcare-api";
        options.MapInboundClaims = false;
        options.TokenValidationParameters.RoleClaimType = "roles";
        options.TokenValidationParameters.ValidIssuer = options.Authority;
    });
    builder.Services.AddAuthorization(options => options.AddPolicy("fhir",
        policy => policy.RequireRole("access", "clinical", "billing")));
}
if (service is "access" or "clinical" or "revenue")
{
    builder.Services.AddDbContext<Store>(options => options.UseNpgsql(
        configuration.GetConnectionString("Workflow") ?? throw new InvalidOperationException("Workflow database is missing."))
        .ConfigureWarnings(warnings => warnings.Ignore(
            Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));
    builder.Services.AddSingleton(new Runtime(service, configuration["KAFKA"] ?? "kafka:9092",
        configuration["SIMULATOR_URL"] ?? "http://simulator:8080"));
    builder.Services.AddHostedService<EventBus>();
    builder.Services.AddHttpClient<IWorkflowIntegrations, SimulatorClient>(client => client.Timeout = TimeSpan.FromSeconds(5));
    builder.Services.AddHttpClient("advisory", client =>
    {
        client.Timeout = TimeSpan.FromSeconds(12);
        client.MaxResponseContentBufferSize = 64 * 1024;
    });
    builder.Services.AddSingleton<IAdvisoryAgent, AdvisoryAgent>();
    builder.Services.AddScoped<WorkflowCoordinator>();
}

if (service == "interop")
{
    builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(configuration.GetConnectionString("Fhir")
        ?? throw new InvalidOperationException("FHIR database is missing.")));
    builder.Services.AddSingleton<FhirProjection>();
    builder.Services.AddSingleton(new Runtime(service, configuration["KAFKA"] ?? "kafka:9092", ""));
    builder.Services.AddHostedService<EventBus>();
}

var app = builder.Build();
app.MapHealthChecks("/health");
if (service == "gateway")
    app.MapReverseProxy();

if (service == "simulator")
{
    app.MapPost("/payer/270", (Exchange request) =>
    {
        var eligible = request.Coverage is "SYN-STANDARD" or "SYN-AUTH";
        return new EligibilityResult(eligible, request.Coverage == "SYN-AUTH", $"271|{request.Id:N}|{(eligible ? "ACTIVE" : "INACTIVE")}");
    });
    app.MapPost("/payer/278", (Exchange request) =>
        request.Coverage == "SYN-AUTH"
            ? Results.Ok(new AuthorizationResult($"SYN-AUTH-{request.Id:N}", $"278|{request.Id:N}|APPROVED"))
            : Results.BadRequest());

    app.MapPost("/clearinghouse/837", (Exchange request) =>
    {
        var control = $"{request.Id:N}-{request.Attempt}";
        var accepted = request.Amount > 0 && (request.Code is "SYN-001" or "SYN-002");
        return new ClearinghouseResult(control, accepted, $"999|277CA|{control}|{(accepted ? "ACCEPTED" : "REJECTED")}");
    });
    app.MapPost("/payer/adjudicate", (Exchange request) =>
    {
        var denied = request.Code == "SYN-002" && !request.Appealed;
        var payment = denied ? 0 : decimal.Round(request.Amount * 0.70m, 2);
        var adjustment = denied ? 0 : decimal.Round(request.Amount * 0.15m, 2);
        return new PayerResult($"{request.Id:N}-{request.Attempt}", denied, payment, adjustment,
            denied ? "SYN-CO-16 Missing supporting documentation" : null, $"835|{payment:0.00}|{adjustment:0.00}");
    });
}

if (service is "access" or "clinical" or "revenue")
{
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<Store>();
        await db.Database.MigrateAsync();
    }

    var role = service == "revenue" ? "billing" : service;
    var api = app.MapGroup($"/api/{service}/cases").RequireAuthorization(policy => policy.RequireRole(role));
    api.MapGet("/{id:guid}", async (Guid id, Store db, HttpContext http, CancellationToken ct) =>
    {
        var row = await db.Snapshots.FindAsync([id], ct);
        if (row is null)
            return Results.NotFound();
        var journey = JsonSerializer.Deserialize<Journey>(row.Data, json)!;
        if (journey.Team != http.User.FindFirst("workflow_team")?.Value)
            return Results.NotFound();
        db.Audit.Add(AuditRow(http, id, id, "read"));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { id, row.Revision, journey });
    });
    api.MapPost("/{id:guid}/{action}", async (Guid id, string action, Input input, HttpContext http,
        Store db, WorkflowCoordinator coordinator, CancellationToken ct) =>
    {
        if (Workflow.Owner(action) != service)
            return Results.NotFound();
        if ((action is "approve" or "decline") && !http.User.IsInRole("reviewer"))
            return Results.Forbid();
        if (!Guid.TryParse(http.Request.Headers["Idempotency-Key"], out var key) || key == Guid.Empty || id == Guid.Empty)
            return Results.BadRequest(new { error = "A nonempty UUID case ID and Idempotency-Key are required." });
        var actor = http.User.FindFirst("sub")?.Value;
        var team = http.User.FindFirst("workflow_team")?.Value;
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(team))
            return Results.Forbid();

        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { id, action, input, actor, team }, json)));
        var previous = await db.Commands.FindAsync([key], ct);
        if (previous is not null)
            return previous.Fingerprint == fingerprint
                ? Results.Content(previous.Result, "application/json")
                : Results.Conflict(new { error = "Idempotency key already used." });

        var snapshot = await db.Snapshots.FindAsync([id], ct);
        if (snapshot is null && action != "register")
            return Results.NotFound(new { error = "Case projection is unavailable. Retry after the previous service publishes." });
        var current = snapshot is null ? new Journey { Team = team } : JsonSerializer.Deserialize<Journey>(snapshot.Data, json)!;

        if (current.Team != team)
            return Results.NotFound();

        (Journey Next, string Event) outcome;
        try { outcome = await coordinator.Execute(id, current, action, input, ct); }
        catch (IntegrationUnavailable)
        {
            return Results.Problem("The simulator is unavailable. Retry with the same idempotency key.", statusCode: 503);
        }
        catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }

        var revision = (snapshot?.Revision ?? 0) + 1;
        var data = JsonSerializer.Serialize(outcome.Next, json);
        if (snapshot is null)
            db.Snapshots.Add(new Snapshot { Id = id, Revision = revision, Data = data });
        else
        {
            snapshot.Revision = revision;
            snapshot.Data = data;
        }
        var correlation = Guid.TryParse(http.Request.Headers["X-Correlation-Id"], out var supplied) ? supplied : id;
        Activity.Current?.SetTag("workflow.correlation_id", correlation.ToString());
        var message = new WorkflowEvent(Guid.NewGuid(), outcome.Event, 1, DateTimeOffset.UtcNow,
            correlation, id, revision, service, outcome.Next);
        var result = JsonSerializer.Serialize(new { id, revision, journey = outcome.Next, eventId = message.EventId, correlationId = correlation }, json);
        db.Outbox.Add(new Outbox { Id = message.EventId, AggregateId = id, Payload = JsonSerializer.Serialize(message, json) });
        db.Commands.Add(new CommandLog { Id = key, Fingerprint = fingerprint, Result = result });
        db.Audit.Add(AuditRow(http, id, correlation, action));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "Case changed. Retry the command." }); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Results.Conflict(new { error = "Case or idempotency key changed. Retry the command." });
        }
        return Results.Content(result, "application/json");
    });
}

app.Run();

static Audit AuditRow(HttpContext http, Guid id, Guid correlation, string action) => new()
{
    Id = Guid.NewGuid(), AggregateId = id, Actor = http.User.FindFirst("sub")?.Value ?? "unknown",
    Action = action, At = DateTimeOffset.UtcNow, CorrelationId = correlation
};
