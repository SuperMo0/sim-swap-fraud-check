using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SimEventsProducer.Data;
using SimSwap.Contracts.Events.V1;
using SimSwap.ServiceDefaults.Redaction;

namespace SimEventsProducer.Network;

/// <summary>
/// Stands in for an operator's provisioning system. On first start it
/// activates the configured numbers (with past dates, so the history looks
/// real) and gives the demo numbers a known story; then it swaps a random SIM
/// every <see cref="SimulatorOptions.Interval"/>.
/// </summary>
public sealed partial class NetworkSimulator(
    IServiceScopeFactory scopes,
    IOptions<SimulatorOptions> options,
    TimeProvider clock,
    ILogger<NetworkSimulator> logger) : BackgroundService
{
    public static string Number(int index) => "+9999999" + index.ToString("D4", CultureInfo.InvariantCulture);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        await SeedAsync(settings, stoppingToken);

        using var timer = new PeriodicTimer(settings.Interval, clock);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await SwapRandomSimAsync(settings, stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogTickFailed(e);
            }
        }
    }

    internal async Task SeedAsync(SimulatorOptions settings, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetworkDbContext>();
        if (await db.Subscribers.AnyAsync(cancellationToken))
        {
            return;
        }

        var changes = scope.ServiceProvider.GetRequiredService<SimChangeService>();
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken); // all or nothing
        for (var i = 1; i <= settings.Subscribers; i++)
        {
            var activatedDaysAgo = 30 + RandomNumberGenerator.GetInt32(900);
            await changes.ChangeSimAsync(Number(i), null, ChangeReason.Activation, now.AddDays(-activatedDaysAgo), cancellationToken);
        }

        // A fixed story for the demo accounts: see README, "Try it".
        foreach (var (number, hoursAgo) in DemoHistory(settings))
        {
            await changes.ChangeSimAsync(number, null, ChangeReason.SimSwap, now.AddHours(-hoursAgo), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        LogSeeded(settings.Subscribers);
    }

    /// <summary>The second demo number had its SIM swapped 2 hours ago, the third 10 days ago.</summary>
    internal static IEnumerable<(string Number, int HoursAgo)> DemoHistory(SimulatorOptions settings)
    {
        if (settings.DemoNumbers.Length > 1)
        {
            yield return (settings.DemoNumbers[1], 2);
        }

        if (settings.DemoNumbers.Length > 2)
        {
            yield return (settings.DemoNumbers[2], 240);
        }
    }

    private async Task SwapRandomSimAsync(SimulatorOptions settings, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetworkDbContext>();
        var candidates = await db.Subscribers.AsNoTracking()
            .Where(s => !settings.DemoNumbers.Contains(s.Msisdn))
            .Select(s => s.Msisdn)
            .ToListAsync(cancellationToken);
        if (candidates.Count == 0)
        {
            return;
        }

        var msisdn = candidates[RandomNumberGenerator.GetInt32(candidates.Count)];
        var result = await scope.ServiceProvider.GetRequiredService<SimChangeService>()
            .ChangeSimAsync(msisdn, null, ChangeReason.SimSwap, null, cancellationToken);
        LogSwapped(msisdn, result.Outcome);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded {Count} subscribers")]
    private partial void LogSeeded(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Simulated SIM swap for {Msisdn}: {Outcome}")]
    private partial void LogSwapped([PhoneNumberData] string msisdn, SimChangeOutcome outcome);

    [LoggerMessage(Level = LogLevel.Error, Message = "Simulator tick failed")]
    private partial void LogTickFailed(Exception exception);
}
