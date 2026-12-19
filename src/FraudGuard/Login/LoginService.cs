using FraudGuard.SimSwap;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SimSwap.ServiceDefaults.Redaction;

namespace FraudGuard.Login;

public enum LoginOutcome
{
    Allowed,
    InvalidCredentials,

    /// <summary>The SIM changed inside the window: the number may be in someone else's hands.</summary>
    SimSwapDetected,

    /// <summary>The operator cannot vouch for this number, so it cannot be cleared.</summary>
    SimSwapUnverifiable,

    /// <summary>The check could not be made. Fail closed: no sign-in without it.</summary>
    SimSwapCheckUnavailable,
}

public sealed record LoginResult(LoginOutcome Outcome, Account? Account = null, Session? Session = null);

/// <summary>
/// Password first, then the SIM swap check: the operator is only asked about
/// numbers whose password was right, and a wrong password reveals nothing about
/// the SIM. Any doubt about the SIM blocks the sign-in.
/// </summary>
public sealed partial class LoginService(
    FraudGuardDbContext db,
    SimSwapClient simSwap,
    IPasswordHasher<Account> hasher,
    TimeProvider clock,
    ILogger<LoginService> logger)
{
    /// <summary>A SIM change within this many hours blocks sign-in.</summary>
    public const int SimSwapWindowHours = 24;

    public static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(30);

    // Checked when the number is unknown, so both cases take as long.
    private static readonly Account NoAccount = new() { PhoneNumber = "+99900000000", DisplayName = string.Empty };
    private static readonly string NoAccountHash = new PasswordHasher<Account>().HashPassword(NoAccount, Guid.NewGuid().ToString());

    public async Task<LoginResult> LoginAsync(string phoneNumber, string password, CancellationToken cancellationToken)
    {
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.PhoneNumber == phoneNumber, cancellationToken);
        var verification = hasher.VerifyHashedPassword(account ?? NoAccount, account?.PasswordHash ?? NoAccountHash, password);
        if (account is null || verification == PasswordVerificationResult.Failed)
        {
            LogOutcome(phoneNumber, LoginOutcome.InvalidCredentials);
            return new(LoginOutcome.InvalidCredentials);
        }

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            account.PasswordHash = hasher.HashPassword(account, password);
        }

        SimSwapAnswer answer;
        try
        {
            answer = await simSwap.CheckAsync(phoneNumber, SimSwapWindowHours, cancellationToken);
        }
        catch (SimSwapUnavailableException e)
        {
            LogCheckFailed(phoneNumber, e);
            await db.SaveChangesAsync(cancellationToken); // keep a rehashed password
            return new(LoginOutcome.SimSwapCheckUnavailable);
        }

        var outcome = answer switch
        {
            SimSwapAnswer.NotSwapped => LoginOutcome.Allowed,
            SimSwapAnswer.Swapped => LoginOutcome.SimSwapDetected,
            _ => LoginOutcome.SimSwapUnverifiable,
        };
        LogOutcome(phoneNumber, outcome);
        if (outcome != LoginOutcome.Allowed)
        {
            await db.SaveChangesAsync(cancellationToken);
            return new(outcome);
        }

        var now = clock.GetUtcNow();
        var session = new Session { Id = Guid.NewGuid(), PhoneNumber = phoneNumber, CreatedAt = now, ExpiresAt = now + SessionLifetime };
        db.Sessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        return new(LoginOutcome.Allowed, account, session);
    }

    /// <summary>Ends a session on the server, so the cookie stops working everywhere.</summary>
    public Task LogoutAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return db.Sessions
            .Where(s => s.Id == sessionId && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokedReason, Session.RevokedBySignOut), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sign-in for {PhoneNumber}: {Outcome}")]
    private partial void LogOutcome([PhoneNumberData] string phoneNumber, LoginOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "SIM swap check failed for {PhoneNumber}; sign-in refused")]
    private partial void LogCheckFailed([PhoneNumberData] string phoneNumber, Exception exception);
}
