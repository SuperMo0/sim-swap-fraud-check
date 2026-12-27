using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SimEventsProducer.Api;
using SimEventsProducer.Data;
using SimEventsProducer.Network;
using SimEventsProducer.Outbox;
using SimSwap.Contracts;
using SimSwap.ServiceDefaults;
using SimSwap.ServiceDefaults.Messaging;
using SimSwap.ServiceDefaults.Security;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddSingleton(TimeProvider.System);

var connectionString = builder.Configuration.GetConnectionString("Network")
    ?? throw new InvalidOperationException("ConnectionStrings:Network is not set.");
builder.Services.AddDbContext<NetworkDbContext>(options => options
    .UseSqlServer(connectionString)
    // EF Core would log the whole exception, and SQL Server's duplicate key message names the
    // key: a phone number. The exception is still thrown, so the caller decides what to log.
    .ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.SaveChangesFailed)));
builder.Services.AddHealthChecks().AddSqlServer(connectionString, name: "sqlserver", tags: [Extensions.ReadyTag]);
builder.Services.AddScoped<SimChangeService>();
builder.Services.AddScoped<IdempotencyKey>();

builder.AddKafka();
builder.Services.AddSingleton(new KafkaTopic(Topics.SimChanges));
builder.Services.AddHostedService<SchemaRegistryInitializer>();
builder.Services.AddOptions<OutboxOptions>().Bind(builder.Configuration.GetSection(OutboxOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddHostedService<OutboxRelay>();
builder.Services.AddHostedService<Housekeeping>();
builder.Services.AddOptions<SimulatorOptions>().Bind(builder.Configuration.GetSection(SimulatorOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddHostedService<NetworkSimulator>();

// OAuth 2.0 bearer tokens from the authorization server; writes need the sim-events:write scope.
builder.AddBearerTokens();
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(SimChangeEndpoints.WriteScope, BearerTokens.RequireAnyScope(SimChangeEndpoints.WriteScope));

// Request bodies: undeclared properties and numbers in strings are errors; attributes are validated.
builder.Services.ConfigureHttpJsonOptions(json =>
{
    json.SerializerOptions.UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow;
    json.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict;
});
builder.Services.AddValidation();

builder.Services.AddOpenApi("v1");

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages(); // empty 401/403/404 bodies become RFC 9457 problem details
app.UseAuthentication();
app.UseAuthorization();

app.MapSimChangeApi();
app.MapDefaultEndpoints();
if (app.Configuration.GetValue("OpenApi:Enabled", app.Environment.IsDevelopment()))
{
    app.MapOpenApi("/openapi/{documentName}.json");
}

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<NetworkDbContext>().Database.MigrateAsync();
}

await app.RunAsync();

/// <summary>Entry point, visible to integration tests.</summary>
public partial class Program;
