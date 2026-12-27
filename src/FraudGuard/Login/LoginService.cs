using FraudGuard.SimSwap;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SimSwap.ServiceDefaults.Redaction;

namespace FraudGuard.Login;

public enum LoginOutcome
{
    Allowed,
    InvalidCredentials,

    /// <summary>The SIM changed inside the window, says the operator's API or an event: the number may be in someone else's hands.</summary>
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
        var session = outcome == LoginOutcome.Allowed ? await OpenSessionAsync(phoneNumber, cancellationToken) : null;
        if (outcome == LoginOutcome.Allowed && session is null)
        {
            outcome = LoginOutcome.SimSwapDetected;
        }

        LogOutcome(phoneNumber, outcome);
        if (session is null)
        {
            await db.SaveChangesAsync(cancellationToken); // keep a rehashed password
            return new(outcome);
        }

        return new(LoginOutcome.Allowed, account, session);
    }

    /// <summary>
    /// Stores a new session, or returns null when an event has already told this service about a
    /// recent SIM change. The operator's API hears of a change through its own consumer, so it can
    /// be behind and still answer "not swapped".
    /// </summary>
    private async Task<Session?> OpenSessionAsync(string phoneNumber, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // UPDLOCK keeps the account locked until the commit, so an event that arrives now waits and then
        // ends this session. A plain read would not wait, and could miss a change being recorded.
        var simChangedAt = await db.Accounts
            .FromSql($"SELECT * FROM accounts WITH (UPDLOCK) WHERE phone_number = {phoneNumber}")
            .Select(a => a.SimChangedAt)
            .SingleAsync(cancellationToken);
        var now = clock.GetUtcNow();
        if (simChangedAt is not null && now - simChangedAt <= TimeSpan.FromHours(SimSwapWindowHours))
        {
            return null;
        }

        var session = new Session { Id = Guid.NewGuid(), PhoneNumber = phoneNumber, CreatedAt = now, ExpiresAt = now + SessionLifetime };
        db.Sessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return session;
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
