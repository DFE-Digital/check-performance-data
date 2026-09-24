namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications.Statistics;

/// <summary>
/// The subscription ledger's backfill cannot be exercised by re-running a migration inside a test,
/// so this reads the migration's own source instead: a static guard that the backfill statements
/// exist, so removing them by accident during a later edit does not go unnoticed.
/// </summary>
public sealed class SubscriptionLedgerMigrationTests
{
    [Fact]
    public void TheMigration_BackfillsBothTables_TaggedAsBackfill()
    {
        var path = FindMigrationFile("AddSubscriptionEvents");
        var text = File.ReadAllText(path);

        Assert.Contains("INSERT INTO subscription_events", text, StringComparison.Ordinal);
        Assert.Contains("'backfill'", text, StringComparison.Ordinal);
        Assert.Contains("FROM page_subscriptions", text, StringComparison.Ordinal);
        Assert.Contains("FROM list_subscriptions", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMigration_CreatesAndDropsBothTriggerFunctions()
    {
        var path = FindMigrationFile("AddSubscriptionEvents");
        var text = File.ReadAllText(path);

        Assert.Contains("CREATE OR REPLACE FUNCTION record_page_subscription_event", text, StringComparison.Ordinal);
        Assert.Contains("CREATE OR REPLACE FUNCTION record_list_subscription_event", text, StringComparison.Ordinal);
        Assert.Contains("CREATE TRIGGER trg_page_subscriptions_record_event", text, StringComparison.Ordinal);
        Assert.Contains("CREATE TRIGGER trg_list_subscriptions_record_event", text, StringComparison.Ordinal);
        Assert.Contains("DROP TRIGGER IF EXISTS trg_page_subscriptions_record_event", text, StringComparison.Ordinal);
        Assert.Contains("DROP TRIGGER IF EXISTS trg_list_subscriptions_record_event", text, StringComparison.Ordinal);
        Assert.Contains("DROP FUNCTION IF EXISTS record_page_subscription_event", text, StringComparison.Ordinal);
        Assert.Contains("DROP FUNCTION IF EXISTS record_list_subscription_event", text, StringComparison.Ordinal);
    }

    private static string FindMigrationFile(string nameContains)
    {
        var solutionRoot = FindSolutionRoot(AppContext.BaseDirectory);
        var migrationsDir = Path.Combine(
            solutionRoot, "src", "DfE.CheckPerformanceData.Persistence", "Migrations");
        var match = Directory.GetFiles(migrationsDir, $"*_{nameContains}.cs").SingleOrDefault();
        Assert.True(match is not null,
            $"Expected exactly one migration file matching *_{nameContains}.cs under {migrationsDir}.");
        return match!;
    }

    private static string FindSolutionRoot(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        while (dir is not null)
        {
            if (dir.GetFiles("*.slnx").Length > 0 || dir.GetDirectories("src").Length > 0)
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            $"Could not locate solution root from {startDir} (no .slnx or src/ found in any ancestor).");
    }
}
