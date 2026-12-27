using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Threading.RateLimiting;
using Duende.AccessTokenManagement;
using FraudGuard;
using FraudGuard.Accounts;
using FraudGuard.Events;
using FraudGuard.Login;
using FraudGuard.Sessions;
using FraudGuard.SimSwap;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults;
using SimSwap.ServiceDefaults.Messaging;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddSingleton(TimeProvider.System);

var connectionString = builder.Configuration.GetConnectionString("FraudGuard")
    ?? throw new InvalidOperationException("ConnectionStrings:FraudGuard is not set.");
builder.Services.AddDbContext<FraudGuardDbContext>(options => options
    .UseSqlServer(connectionString)
    // EF Core would log the whole exception, and SQL Server's duplicate key message names the
    // key: a phone number. The exception is still thrown, so the caller decides what to log.
    .ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.SaveChangesFailed)));
builder.Services.AddHealthChecks().AddSqlServer(connectionString, name: "sqlserver", tags: [Extensions.ReadyTag]);
builder.Services.AddScoped<IPasswordHasher<Account>, PasswordHasher<Account>>();
builder.Services.AddScoped<LoginService>();

// SIM change events revoke sessions.
builder.AddKafka();
builder.AddKafkaConsumer<SimChanged, SimChangedHandler>();

// Calls to the operator's CAMARA SIM Swap API: OAuth 2.0 client credentials
// tokens (cached and refreshed by Duende.AccessTokenManagement) and a Polly
// pipeline: total timeout > retry with jitter > circuit breaker > attempt timeout.
var simSwapSection = builder.Configuration.GetSection(SimSwapApiOptions.SectionName);
builder.Services.AddOptions<SimSwapApiOptions>().Bind(simSwapSection).ValidateDataAnnotations().ValidateOnStart();
var simSwapApi = simSwapSection.Get<SimSwapApiOptions>() ?? new SimSwapApiOptions();
var resilience = simSwapSection.GetSection("Resilience").Get<ResilienceOptions>() ?? new ResilienceOptions();
Validator.ValidateObject(resilience, new ValidationContext(resilience), validateAllProperties: true);
var tokenClient = TokenWarmUp.Client;

builder.Services.AddDistributedMemoryCache();
builder.Services.AddClientCredentialsTokenManagement()
    .AddClient(tokenClient, client =>
    {
        client.TokenEndpoint = new Uri(simSwapApi.TokenEndpoint);
        client.ClientId = ClientId.Parse(simSwapApi.ClientId);
        client.ClientSecret = ClientSecret.Parse(simSwapApi.ClientSecret);
        client.Scope = Scope.Parse(simSwapApi.Scope);
    });
var simSwapHttp = builder.Services.AddHttpClient<SimSwapClient>(http => http.BaseAddress = new Uri(simSwapApi.BaseUrl.TrimEnd('/') + "/"));
simSwapHttp.AddResilienceHandler("simswap-api", pipeline =>
    {
        pipeline.AddTimeout(resilience.TotalTimeout);
        pipeline.AddRetry(new HttpRetryStrategyOptions
        {
            MaxRetryAttempts = resilience.MaxRetries,
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            Delay = resilience.RetryDelay,
        });
        pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
        {
            FailureRatio = 0.5,
            MinimumThroughput = resilience.MinimumThroughput,
            SamplingDuration = TimeSpan.FromSeconds(30),
            BreakDuration = resilience.BreakDuration,
        });
        pipeline.AddTimeout(resilience.AttemptTimeout);
    });
simSwapHttp.AddClientCredentialsTokenHandler(tokenClient); // inside the pipeline, so each retry gets a valid token
builder.Services.AddHostedService<TokenWarmUp>();

// Sessions: an encrypted cookie (ASP.NET Core Data Protection) that names a server-side session,
// checked on every request so a revoked session ends at once.
builder.Services.AddScoped<SessionValidation>();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "__Host-fraudguard";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.ExpireTimeSpan = LoginService.SessionLifetime;
        options.SlidingExpiration = false;
        options.EventsType = typeof(SessionValidation);
    });
builder.Services.AddAuthorization();

// Brute-force protection: a few sign-in attempts per client address per minute.
builder.Services.AddRateLimiter(limiter =>
{
    var permits = builder.Configuration.GetValue("LoginRateLimit:PermitLimit", 10);
    limiter.AddPolicy(LoginEndpoints.RateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    limiter.OnRejected = async (rejected, cancellationToken) =>
    {
        var retryAfter = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)) : 60;
        rejected.HttpContext.Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
        await LoginEndpoints.Problem(StatusCodes.Status429TooManyRequests, "too-many-sign-in-attempts",
                "Too many sign-in attempts", "Wait a minute and try again.")
            .ExecuteAsync(rejected.HttpContext);
    };
});

builder.Services.ConfigureHttpJsonOptions(json =>
{
    json.SerializerOptions.UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow;
    json.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict;
});
builder.Services.AddValidation();
builder.Services.AddOpenApi("v1");

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSecurityHeaders(new HeaderPolicyCollection()
    .AddDefaultSecurityHeaders()
    .AddContentSecurityPolicy(csp =>
    {
        csp.AddDefaultSrc().Self();
        csp.AddScriptSrc().Self();
        csp.AddStyleSrc().Self();
        csp.AddImgSrc().Self();
        csp.AddConnectSrc().Self();
        csp.AddFormAction().Self();
        csp.AddFrameAncestors().None();
        csp.AddBaseUri().None();
        csp.AddObjectSrc().None();
    }));
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapLoginApi();
app.MapDefaultEndpoints();
if (app.Configuration.GetValue("OpenApi:Enabled", app.Environment.IsDevelopment()))
{
    app.MapOpenApi("/openapi/{documentName}.json");
}

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<FraudGuardDbContext>().Database.MigrateAsync();
}

await DemoAccounts.SeedAsync(
    app.Services,
    app.Configuration.GetSection("DemoAccounts").Get<DemoAccount[]>() ?? [],
    CancellationToken.None);

await app.RunAsync();

/// <summary>Entry point, visible to integration tests.</summary>
public partial class Program;
