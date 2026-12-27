using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FraudGuard.Accounts;

/// <summary>Accounts created on startup for local runs, from <c>DemoAccounts</c>. Empty in production.</summary>
public sealed class DemoAccount
{
    public string PhoneNumber { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;
}

public static class DemoAccounts
{
    /// <summary>SQL Server's error number for a row that breaks a primary key.</summary>
    private const int DuplicateKey = 2627;

    public static async Task SeedAsync(IServiceProvider services, IEnumerable<DemoAccount> accounts, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FraudGuardDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Account>>();
        foreach (var demo in accounts)
        {
            if (await db.Accounts.AnyAsync(a => a.PhoneNumber == demo.PhoneNumber, cancellationToken))
            {
                continue;
            }

            var account = new Account { PhoneNumber = demo.PhoneNumber, DisplayName = demo.DisplayName };
            account.PasswordHash = hasher.HashPassword(account, demo.Password);
            db.Accounts.Add(account);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (e.InnerException is SqlException { Number: DuplicateKey })
        {
            // Another instance started at the same moment and created the same accounts.
        }
    }
}
