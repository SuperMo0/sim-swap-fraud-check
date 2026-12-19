using Duende.AccessTokenManagement;
using Microsoft.Extensions.Options;

namespace FraudGuard.SimSwap;

/// <summary>
/// Gets the operator token once at start-up when <see cref="SimSwapApiOptions.WarmUpOnStart"/> is on,
/// so the first sign-in finds it cached instead of waiting on a cold authorization server.
/// A failure only logs: sign-in asks for a token itself.
/// </summary>
internal sealed partial class TokenWarmUp(
    IClientCredentialsTokenManager tokens,
    IOptions<SimSwapApiOptions> options,
    ILogger<TokenWarmUp> logger) : BackgroundService
{
    public static readonly ClientCredentialsClientName Client = ClientCredentialsClientName.Parse("simswap-api");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.WarmUpOnStart)
        {
            return;
        }

        try
        {
            var result = await tokens.GetAccessTokenAsync(Client, ct: stoppingToken);
            if (!result.Succeeded)
            {
                LogFailed(result.FailedResult!.Error);
            }
        }
        catch (HttpRequestException e)
        {
            LogUnreachable(e);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Warm-up: the operator refused a token ({Error}); sign-in will ask again")]
    private partial void LogFailed(string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Warm-up: the operator's token endpoint is unreachable; sign-in will ask again")]
    private partial void LogUnreachable(Exception exception);
}
