using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace SimSwap.ServiceDefaults.Security;

/// <summary>
/// Loads the authorization server's discovery document and signing keys once at start-up,
/// instead of on the first request, so the first caller doesn't wait for them.
/// A failure only logs: the bearer handler loads them again when a token arrives.
/// </summary>
internal sealed partial class SigningKeysWarmUp(
    IOptionsMonitor<JwtBearerOptions> bearer,
    ILogger<SigningKeysWarmUp> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var configuration = bearer.Get(JwtBearerDefaults.AuthenticationScheme).ConfigurationManager;
        if (configuration is null)
        {
            return;
        }

        try
        {
            await configuration.GetConfigurationAsync(stoppingToken);
        }
        catch (InvalidOperationException e)
        {
            LogFailed(e);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Warm-up: could not load the authorization server's signing keys; the first request will try again")]
    private partial void LogFailed(Exception exception);
}
