using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The services refuse a bad name or description themselves. They do not rely on the controller.
[Collection(nameof(PostgresCollection))]
public sealed class NotificationDetailsValidationTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<string> _listKeys = [];
    private readonly List<Guid> _templateIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => _listKeys.Contains(l.Key)).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => _templateIds.Contains(v.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => _templateIds.Contains(t.Id)).ExecuteDeleteAsync();
    }

    private static string Unique() => Guid.NewGuid().ToString("N")[..12];

    private MailingListAdminService Lists(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private EmailTemplateService Templates(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    // ── Mailing lists ───────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ListCreate_WithNoName_IsRefused(string? name)
    {
        await using var ctx = fixture.CreateContext();
        var key = "v-" + Unique();
        _listKeys.Add(key);

        Assert.Null(await Lists(ctx).CreateAsync(key, name!, null, "admin"));
        Assert.False(await ctx.MailingLists.AnyAsync(l => l.Key == key));
    }

    [Fact]
    public async Task ListCreate_WithATooLongNameOrDescription_IsRefused_AndTheLimitsAreAccepted()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Lists(ctx);
        var tooLongKey = "v-" + Unique();
        var longDescKey = "v-" + Unique();
        var okKey = "v-" + Unique();
        _listKeys.AddRange([tooLongKey, longDescKey, okKey]);

        Assert.Null(await sut.CreateAsync(tooLongKey, new string('n', 201), null, "admin"));
        Assert.Null(await sut.CreateAsync(longDescKey, "Name " + Unique(), new string('d', 1001), "admin"));
        Assert.NotNull(await sut.CreateAsync(okKey, new string('n', 180) + Unique(), new string('d', 1000), "admin"));
    }

    [Fact]
    public async Task ListUpdate_WithABadNameOrDescription_IsInvalid_AndChangesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Lists(ctx);
        var key = "v-" + Unique();
        _listKeys.Add(key);
        var name = "Original " + Unique();
        var id = await sut.CreateAsync(key, name, "desc", "admin");

        Assert.Equal(MailingListUpdateResult.Invalid, await sut.UpdateAsync(id!.Value, "  ", "desc", "admin"));
        Assert.Equal(MailingListUpdateResult.Invalid, await sut.UpdateAsync(id.Value, new string('n', 201), "desc", "admin"));
        Assert.Equal(MailingListUpdateResult.Invalid, await sut.UpdateAsync(id.Value, name, new string('d', 1001), "admin"));

        await using var verify = fixture.CreateContext();
        var stored = await verify.MailingLists.SingleAsync(l => l.Id == id);
        Assert.Equal(name, stored.Name);
        Assert.Equal("desc", stored.Description);
    }

    [Fact]
    public async Task ListValidateDetails_GivesTheFieldMessages()
    {
        await using var ctx = fixture.CreateContext();

        var errors = Lists(ctx).ValidateDetails(" ", new string('d', 1001));

        Assert.Equal(
            [("Name", "Enter a name for the list"), ("Description", "Description must be 1,000 characters or fewer")],
            errors.Select(e => (e.Field, e.Message)).ToArray());
        Assert.Equal("Name must be 200 characters or fewer",
            Assert.Single(Lists(ctx).ValidateDetails(new string('n', 201), null)).Message);
        Assert.Empty(Lists(ctx).ValidateDetails("Fine", null));
    }

    // ── Email templates ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TemplateCreate_WithNoName_Throws(string name)
    {
        await using var ctx = fixture.CreateContext();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Templates(ctx).CreateAsync(name, null, EmailTemplateCatalogue.Triggers[0].Trigger, "admin"));
    }

    [Fact]
    public async Task TemplateCreate_WithATooLongNameOrDescription_Throws()
    {
        await using var ctx = fixture.CreateContext();
        var trigger = EmailTemplateCatalogue.Triggers[0].Trigger;

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Templates(ctx).CreateAsync(new string('n', 201), null, trigger, "admin"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Templates(ctx).CreateAsync("Name", new string('d', 1001), trigger, "admin"));
    }

    [Fact]
    public async Task TemplateUpdateDetails_WithABadNameOrDescription_Throws_AndChangesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Templates(ctx);
        var name = "Details " + Unique();
        var id = await sut.CreateAsync(name, "desc", EmailTemplateCatalogue.Triggers[0].Trigger, "admin");
        _templateIds.Add(id);

        await Assert.ThrowsAsync<ArgumentException>(() => sut.UpdateDetailsAsync(id, " ", "desc", "admin"));
        await Assert.ThrowsAsync<ArgumentException>(() => sut.UpdateDetailsAsync(id, new string('n', 201), "desc", "admin"));
        await Assert.ThrowsAsync<ArgumentException>(() => sut.UpdateDetailsAsync(id, name, new string('d', 1001), "admin"));

        await using var verify = fixture.CreateContext();
        Assert.Equal(name, (await verify.EmailTemplates.SingleAsync(t => t.Id == id)).Name);
    }

    [Fact]
    public async Task TemplateValidateDetails_GivesTheFieldMessages()
    {
        await using var ctx = fixture.CreateContext();

        var errors = Templates(ctx).ValidateDetails("", new string('d', 1001));

        Assert.Equal(
            [("Name", "Enter a name"), ("Description", "Description must be 1,000 characters or fewer")],
            errors.Select(e => (e.Field, e.Message)).ToArray());
        Assert.Empty(Templates(ctx).ValidateDetails("Fine", null));
    }
}
