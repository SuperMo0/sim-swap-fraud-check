using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using SimSwap.Testing;

namespace FraudGuard.Tests;

/// <summary>The accounts created at start-up.</summary>
public sealed class DemoAccountsTests(SqlServerFixture sqlServer)
{
    [Fact]
    public async Task Starts_and_logs_no_phone_number_when_another_instance_creates_the_same_account()
    {
        const string number = "+99999990055";
        var connectionString = sqlServer.NewDatabase();
        await using var factory = new FraudGuardFactory(connectionString);
        _ = factory.Server; // creates the database
        await using var other = await OtherInstance.StartAsync(
            connectionString, $"INSERT INTO accounts (phone_number, display_name, password_hash) VALUES ({number}, 'Other', 'hash')", TestContext.Current.CancellationToken);

        var logs = new ConcurrentQueue<string>();
        await using var second = factory.WithWebHostBuilder(builder => builder
            .UseSetting("DemoAccounts:1:PhoneNumber", number)
            .UseSetting("DemoAccounts:1:DisplayName", "Omar")
            .UseSetting("DemoAccounts:1:Password", FraudGuardFactory.Password)
            .ConfigureServices(services => services.AddFakeLogging(options => options.OutputSink = logs.Enqueue)));
        var start = Task.Run(() => second.Server, TestContext.Current.CancellationToken);
        await other.CommitWhenBlockingAsync(start, TestContext.Current.CancellationToken);
        await start;

        Assert.DoesNotContain(logs, log => log.Contains(number, StringComparison.Ordinal));
    }
}
