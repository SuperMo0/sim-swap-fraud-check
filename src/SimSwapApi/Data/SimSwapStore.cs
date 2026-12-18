using Microsoft.EntityFrameworkCore;

namespace SimSwapApi.Data;

/// <summary>Answers the two CAMARA questions from the stored SIM history.</summary>
public sealed class SimSwapStore(SimSwapDbContext db, TimeProvider clock)
{
    /// <summary>Null when the number is unknown.</summary>
    public async Task<bool?> SwappedWithinAsync(string msisdn, int maxAgeHours, CancellationToken cancellationToken)
    {
        var latest = await LatestChangeAsync(msisdn, cancellationToken);
        return latest is null ? null : clock.GetUtcNow() - latest.Value <= TimeSpan.FromHours(maxAgeHours);
    }

    /// <summary>Null when the number is unknown.</summary>
    public Task<DateTimeOffset?> LatestChangeAsync(string msisdn, CancellationToken cancellationToken) =>
        db.SimCards.AsNoTracking()
            .Where(s => s.Msisdn == msisdn)
            .Select(s => (DateTimeOffset?)s.LatestSimChange)
            .SingleOrDefaultAsync(cancellationToken);
}
