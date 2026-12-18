using Asp.Versioning;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults;
using SimSwap.ServiceDefaults.Messaging;
using SimSwapApi;
using SimSwapApi.Camara;
using SimSwapApi.Data;
using SimSwapApi.Events;
using SimSwapApi.Security;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddOptions<SimSwapOptions>()
    .Bind(builder.Configuration.GetSection(SimSwapOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// Store, built from consumed events.
var connectionString = builder.Configuration.GetConnectionString("SimSwap")
    ?? throw new InvalidOperationException("ConnectionStrings:SimSwap is not set.");
builder.Services.AddDbContext<SimSwapDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddScoped<SimSwapStore>();
builder.Services.AddHealthChecks().AddNpgSql(connectionString, name: "postgres", tags: [Extensions.ReadyTag]);

builder.AddKafka();
builder.AddKafkaConsumer<SimChanged, SimChangedHandler>();

// OAuth 2.0 bearer tokens (RFC 6749, RFC 6750), as JWTs (RFC 7519).
builder.Services.AddOptions<AuthOptions>()
    .Bind(builder.Configuration.GetSection(AuthOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddSingleton<IConfigureOptions<JwtBearerOptions>, ConfigureJwtBearer>();
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Scopes.Check, Scopes.RequireAnyOf(Scopes.Check, Scopes.All))
    .AddPolicy(Scopes.RetrieveDate, Scopes.RequireAnyOf(Scopes.RetrieveDate, Scopes.All));

builder.Services.AddApiRateLimiting(builder.Configuration);

// Server-to-server API: no browser origin is allowed unless configured.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
    .WithOrigins(allowedOrigins)
    .WithMethods("POST")
    .WithHeaders("authorization", "content-type", CorrelatorHeader.Name)
    .WithExposedHeaders(CorrelatorHeader.Name, "RateLimit", "RateLimit-Policy", "Retry-After")));

builder.Services.AddApiVersioning(options =>
{
    options.ApiVersionReader = new UrlSegmentApiVersionReader();
    options.ReportApiVersions = true;
});
builder.Services.AddOpenApi("v2", options => options.AddDocumentTransformer<CamaraOpenApiTransformer>());

var app = builder.Build();

// Unhandled errors: CAMARA ErrorInfo on CAMARA paths, RFC 9457 Problem Details elsewhere.
app.UseExceptionHandler(errorApp => errorApp.Run(context =>
{
    var feature = context.Features.Get<IExceptionHandlerFeature>();
    if (feature?.Path.StartsWith("/sim-swap", StringComparison.Ordinal) == true)
    {
        return CamaraError.Internal().WriteAsync(context);
    }

    return Results.Problem(statusCode: StatusCodes.Status500InternalServerError).ExecuteAsync(context);
}));
app.UseStatusCodePages();

app.UseCors();
app.UseAuthentication();
app.UseRateLimitHeaders();
app.UseRateLimiter();
app.UseAuthorization();

app.MapSimSwapApi();
app.MapDefaultEndpoints();
if (app.Configuration.GetValue("OpenApi:Enabled", app.Environment.IsDevelopment()))
{
    app.MapOpenApi("/openapi/{documentName}.json");
}

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<SimSwapDbContext>().Database.MigrateAsync();
}

await app.RunAsync();

/// <summary>Entry point, visible to integration tests.</summary>
public partial class Program;
