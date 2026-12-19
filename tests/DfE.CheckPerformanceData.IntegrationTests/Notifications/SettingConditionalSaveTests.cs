using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// Two admins save the unconfirmed sign-up settings from the same loaded form. The check and the
// write are one step under a lock, so exactly one of them wins and the other is told.
[Collection(nameof(PostgresCollection))]
public sealed class SettingConditionalSaveTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string Enabled = SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled;
    private const string Days = SettingKeys.NotificationsUnconfirmedSignupPurgeDays;

    public Task InitializeAsync() => ClearAsync();
    public Task DisposeAsync() => ClearAsync();

    private async Task ClearAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Settings.Where(s => s.Key == Enabled || s.Key == Days).ExecuteDeleteAsync();
    }

    private SettingService NewService() => new(new SettingRepository(fixture.CreateContext()));

    private static Dictionary<string, string?> Loaded() => new()
    {
        [Enabled] = SettingDefinitions.All.Single(d => d.Key == Enabled).DefaultValue,
        [Days] = SettingDefinitions.All.Single(d => d.Key == Days).DefaultValue
    };

    private static Dictionary<string, string?> Values(string days) =>
        new() { [Enabled] = "true", [Days] = days };

    [Fact]
    public async Task TwoSavesFromTheSameLoadedForm_OnlyOneWins()
    {
        var results = await Task.WhenAll(
            NewService().SaveManyIfUnchangedAsync(Loaded(), Values("30")),
            NewService().SaveManyIfUnchangedAsync(Loaded(), Values("45")));

        Assert.Equal(1, results.Count(r => r));
        var stored = await NewService().GetValueAsync(Days);
        Assert.Contains(stored, new[] { "30", "45" });
    }

    [Fact]
    public async Task ASecondSaveFromTheOldFormIsRefused_AndKeepsTheFirstValues()
    {
        Assert.True(await NewService().SaveManyIfUnchangedAsync(Loaded(), Values("30")));

        Assert.False(await NewService().SaveManyIfUnchangedAsync(Loaded(), Values("45")));

        Assert.Equal("30", await NewService().GetValueAsync(Days));
    }
}
