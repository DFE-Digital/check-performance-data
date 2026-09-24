using System.Runtime.CompilerServices;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

public sealed class RulesEngineWorkerProgramTests
{
    [Fact]
    public void Program_DoesNotWriteToStdout()
    {
        var src = File.ReadAllText(ResolveProgramPath());

        Assert.DoesNotContain("Console.Write", src);
    }

    [Fact]
    public void Program_GatesDevZendeskFakeOnConfigFlagNotEnvironmentName()
    {
        // The registration chain, including this call, lives in
        // WorkerHostServiceCollectionExtensions — Program.cs just calls it — so that is what
        // this now reads.
        var src = File.ReadAllText(ResolveWorkerHostServicesPath());

        // The dev outbox fake is selected through the Zendesk:UseFake config flag, not the
        // environment name, so the test site (which runs as Development) can be flipped to the
        // real Zendesk client by config alone.
        Assert.Contains("ConfigureFakeZendesk", src);
        Assert.DoesNotContain("IsDevelopment()", src);
    }

    [Fact]
    public void Program_LeavesMailerRegistrationToAddNotifyService()
    {
        var src = File.ReadAllText(ResolveWorkerHostServicesPath());

        // INotificationMailer must be registered exactly where its INotifyEmailClient is — inside
        // AddNotifyService — so the worker can never resolve one without the other, which is the
        // bug this pins against regressing.
        Assert.DoesNotContain("AddScoped<INotificationMailer", src);
        Assert.Contains("AddNotifyService", src);
    }

    private static string ResolveProgramPath([CallerFilePath] string testFile = "") =>
        Path.Combine(RepositoryRoot(testFile), "src", "DfE.CheckPerformanceData.RulesEngineWorker", "Program.cs");

    private static string ResolveWorkerHostServicesPath([CallerFilePath] string testFile = "") =>
        Path.Combine(
            RepositoryRoot(testFile),
            "src", "DfE.CheckPerformanceData.RulesEngineWorker", "WorkerHostServiceCollectionExtensions.cs");

    private static string RepositoryRoot(string testFile)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(testFile)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Makefile")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
        {
            throw new InvalidOperationException("Could not locate repository root from test file path.");
        }

        return dir.FullName;
    }
}
