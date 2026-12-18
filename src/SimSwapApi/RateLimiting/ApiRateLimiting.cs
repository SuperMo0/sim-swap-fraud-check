using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using SimSwapApi.Camara;

namespace SimSwapApi;

/// <summary>Per-client quota, from the <c>RateLimiting</c> section.</summary>
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    [Range(1, 1_000_000)]
    public int PermitLimit { get; set; } = 100;

    /// <summary>Window length in whole seconds.</summary>
    [Range(1, 86_400)]
    public int WindowSeconds { get; set; } = 60;
}

/// <summary>
/// A fixed-window quota per OAuth client (the token's <c>azp</c> or
/// <c>client_id</c>), falling back to the caller's IP address. Throttled calls
/// get 429 (RFC 6585) with <c>Retry-After</c>; every call gets the
/// <c>RateLimit-Policy</c> and <c>RateLimit</c> fields from the IETF httpapi
/// RateLimit header draft.
/// </summary>
public static class ApiRateLimiting
{
    private const string PolicyId = "per-client";

    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RateLimitingOptions>()
            .Bind(configuration.GetSection(RateLimitingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IConfigureOptions<RateLimiterOptions>, ConfigureLimiter>();
        services.AddRateLimiter(_ => { });
        return services;
    }

    /// <summary>Only the CAMARA endpoints are throttled; health checks and docs are not.</summary>
    public static bool IsThrottled(HttpContext context) =>
        context.Request.Path.StartsWithSegments("/sim-swap", StringComparison.Ordinal);

    /// <summary>Adds the RateLimit fields to every throttled-path response, rejected or not.</summary>
    public static IApplicationBuilder UseRateLimitHeaders(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            if (IsThrottled(context))
            {
                var limiter = context.RequestServices.GetRequiredService<IOptions<RateLimiterOptions>>().Value.GlobalLimiter;
                var options = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
                context.Response.OnStarting(() =>
                {
                    var remaining = limiter?.GetStatistics(context)?.CurrentAvailablePermits ?? 0;
                    context.Response.Headers["RateLimit-Policy"] =
                        string.Create(CultureInfo.InvariantCulture, $"\"{PolicyId}\";q={options.PermitLimit};w={options.WindowSeconds}");
                    context.Response.Headers["RateLimit"] =
                        string.Create(CultureInfo.InvariantCulture, $"\"{PolicyId}\";r={remaining}");
                    return Task.CompletedTask;
                });
            }

            return next(context);
        });

    internal static string PartitionKey(HttpContext context) =>
        context.User.FindFirst("azp")?.Value
        ?? context.User.FindFirst("client_id")?.Value
        ?? $"ip:{context.Connection.RemoteIpAddress}";

    private sealed class ConfigureLimiter(IOptions<RateLimitingOptions> options) : IConfigureOptions<RateLimiterOptions>
    {
        public void Configure(RateLimiterOptions limiter)
        {
            var quota = options.Value;
            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                IsThrottled(context)
                    ? RateLimitPartition.GetFixedWindowLimiter(PartitionKey(context), _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = quota.PermitLimit,
                        Window = TimeSpan.FromSeconds(quota.WindowSeconds),
                        QueueLimit = 0,
                    })
                    : RateLimitPartition.GetNoLimiter(string.Empty));
            limiter.OnRejected = async (rejected, _) =>
            {
                var context = rejected.HttpContext;
                var retryAfter = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait)
                    ? Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds))
                    : quota.WindowSeconds;
                context.Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
                await CamaraError.TooManyRequests().WriteAsync(context);
            };
        }
    }
}
