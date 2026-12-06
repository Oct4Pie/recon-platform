using System.Security.Claims;
using System.Text.Json.Serialization;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.ApplicationInsights;
using Recon.Api;
using Recon.Core;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var demo = builder.Environment.IsDevelopment() && config.GetValue<bool>("Demo:Enabled");
var sql = config.GetConnectionString("Recon") ?? throw new InvalidOperationException("ConnectionStrings:Recon is required.");
builder.Services.AddDbContext<ReconDb>(options => options.UseSqlServer(sql));
builder.Services.AddScoped<Ingestion>();
builder.Services.AddScoped<ReferenceData>();
builder.Services.AddScoped<Reconciliation>();
builder.Services.AddScoped<Workflow>();
builder.Services.AddSingleton<BlobServiceClient>(_ => CloudClients.Storage(config["Storage:Connection"], config["Storage:Uri"], config["Identity:ClientId"]));
builder.Services.AddSingleton<ServiceBusClient>(_ => CloudClients.Bus(config["Bus:Connection"], config["Bus:Namespace"], config["Identity:ClientId"]));
builder.Services.AddProblemDetails();
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));

if (!string.IsNullOrEmpty(config["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
{
    builder.Services.AddApplicationInsightsTelemetry();
    builder.Logging.AddFilter<ApplicationInsightsLoggerProvider>("Recon", LogLevel.Information);
    builder.Services.Configure<ApplicationInsightsLoggerOptions>(options => options.TrackExceptionsAsExceptionTelemetry = false);
}
if (!config.GetValue<bool>("Workers:DisableIngestion"))
    builder.Services.AddHostedService<InboxWorker>();
if (!config.GetValue<bool>("Workers:DisableSchedule"))
{
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddHostedService<DailyWorker>();
}

if (demo)
{
    builder.Services.AddAuthentication("Local").AddScheme<AuthenticationSchemeOptions, LocalIdentity>("Local", _ => { });
}
else
{
    var tenant = config["Entra:TenantId"];
    var audience = config["Entra:ClientId"];
    if (!Guid.TryParse(tenant, out _) || !Guid.TryParse(audience, out _))
        throw new InvalidOperationException("Set Entra:TenantId and Entra:ClientId to GUIDs.");
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
    {
        options.Authority = $"https://login.microsoftonline.com/{tenant}/v2.0";
        options.Audience = audience;
        options.MapInboundClaims = false;
        options.TokenValidationParameters.RoleClaimType = "roles";
        options.TokenValidationParameters.NameClaimType = "name";
    });
}
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("Operator", policy => policy.RequireRole(Identity.Roles).RequireClaim("oid")
        .RequireAssertion(context => demo || context.User.FindFirstValue("scp")?
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("access_as_user", StringComparer.Ordinal) == true))
    .AddPolicy("Admin", policy => policy.RequireRole("Admin").RequireClaim("oid"))
    .AddPolicy("Write", policy => policy.RequireRole("Analyst", "Admin").RequireClaim("oid"));

var app = builder.Build();
if (args.Contains("--migrate"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<ReconDb>().Database.MigrateAsync();
    return;
}
if (demo && config.GetValue<bool>("Demo:Initialize"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<ReconDb>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<BlobServiceClient>()
        .GetBlobContainerClient(FileNotice.Container).CreateIfNotExistsAsync();
}

app.UseExceptionHandler(inner => inner.Run(async context =>
{
    var ex = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    var status = ex switch
    {
        InputException or BadHttpRequestException => 400,
        ForbiddenException => 403,
        MissingException => 404,
        ConflictException => 409,
        _ => 500
    };
    await Results.Problem(statusCode: status, detail: status == 500 ? "Unexpected server error." : ex!.Message)
        .ExecuteAsync(context);
}));
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", async (ReconDb db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ready" }) : Results.StatusCode(503));
app.MapGet("/api/config", () => Results.Ok(new
{
    demo,
    tenantId = config["Entra:TenantId"],
    clientId = config["Entra:SpaClientId"],
    scope = demo ? null : $"api://{config["Entra:ClientId"]}/access_as_user"
}));
app.MapGet("/api/session", (ClaimsPrincipal user) => new
{
    id = Identity.Actor(user),
    name = user.Identity?.Name,
    roles = Identity.Roles.Where(user.IsInRole).ToArray()
}).RequireAuthorization("Operator");

app.MapReconEndpoints();
app.MapGet("/api/{**path}", () => Results.NotFound());
app.MapFallbackToFile("index.html");
await app.RunAsync();

public partial class Program;
