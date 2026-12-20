using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// The development capture of the emails the console fake "sends". It holds live links, so it is
// on only where dev tools are on, the host is not Production and the fake is chosen by
// configuration, and it keeps only addresses on the reserved .test domain.
public sealed class DevNotifyCaptureTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 3, 4, 10, 0, 0, TimeSpan.Zero));

    private DevNotifyCapture Capture(IDistributedCache? cache = null) =>
        new(cache ?? new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), _clock);

    private static Task RecordAsync(IDevNotifyCapture capture, string email, string body = "body", string? header = null, string? reference = null) =>
        capture.RecordAsync(email, "template-1",
            new Dictionary<string, object> { ["subject"] = "Subject", ["body"] = body },
            reference, header, CancellationToken.None);

    [Fact]
    public async Task ARecordedEmail_ReadsBackWithItsPersonalisationHeaderLinkReferenceAndTime()
    {
        var capture = Capture();

        await RecordAsync(capture, "e2e@example.test", "Go to https://host/x", "https://host/unsubscribe/abc", "ref-1");

        var email = Assert.Single(await capture.ReadAsync("e2e@example.test", CancellationToken.None));
        Assert.Equal("template-1", email.TemplateId);
        Assert.Equal("ref-1", email.ClientReference);
        Assert.Equal("https://host/unsubscribe/abc", email.OneClickUnsubscribeUrl);
        Assert.Equal("Go to https://host/x", email.Personalisation["body"]);
        Assert.Equal("Subject", email.Personalisation["subject"]);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, email.CapturedAtUtc);
    }

    [Fact]
    public async Task Emails_ReadNewestFirst_AndOnlyTheLastTenAreKept()
    {
        var capture = Capture();

        for (var i = 1; i <= 12; i++)
        {
            await RecordAsync(capture, "e2e@example.test", $"email {i}");
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        var emails = await capture.ReadAsync("e2e@example.test", CancellationToken.None);
        Assert.Equal(DevNotifyCapture.MaxEmailsPerAddress, emails.Count);
        Assert.Equal("email 12", emails[0].Personalisation["body"]);
        Assert.Equal("email 3", emails[^1].Personalisation["body"]);
    }

    [Fact]
    public async Task TheAddressMatches_WhateverItsCase()
    {
        var capture = Capture();

        await RecordAsync(capture, "E2E@Example.TEST");

        Assert.Single(await capture.ReadAsync(" e2e@example.test ", CancellationToken.None));
    }

    [Fact]
    public async Task AnotherAddress_SeesNoneOfTheseEmails()
    {
        var capture = Capture();

        await RecordAsync(capture, "one@example.test");

        Assert.Empty(await capture.ReadAsync("two@example.test", CancellationToken.None));
    }

    [Theory]
    [InlineData("staff@education.gov.uk")]
    [InlineData("someone@example.test.gov.uk")]
    [InlineData("no-at-sign.test")]
    public async Task AnAddressNotOnTheReservedTestDomain_IsNeverKept(string email)
    {
        var cache = Substitute.For<IDistributedCache>();
        var capture = Capture(cache);

        await RecordAsync(capture, email);

        await cache.DidNotReceiveWithAnyArgs().SetAsync(default!, default!, default!, default);
        await cache.DidNotReceiveWithAnyArgs().GetAsync(default!, default);
    }

    [Fact]
    public async Task AKeptEmail_ExpiresAnHourAfterTheLastOne()
    {
        var cache = Substitute.For<IDistributedCache>();
        var capture = Capture(cache);

        await RecordAsync(capture, "e2e@example.test");

        await cache.Received(1).SetAsync(
            Arg.Any<string>(),
            Arg.Any<byte[]>(),
            Arg.Is<DistributedCacheEntryOptions>(o => o.AbsoluteExpirationRelativeToNow == TimeSpan.FromHours(1)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheDisabledCapture_KeepsNothing_AndReadsNothing()
    {
        var capture = DevNotifyCapture.Disabled;

        await RecordAsync(capture, "e2e@example.test");

        Assert.False(capture.IsEnabled);
        Assert.Empty(await capture.ReadAsync("e2e@example.test", CancellationToken.None));
    }

    [Fact]
    public void AnEnabledCapture_SaysSo()
    {
        Assert.True(Capture().IsEnabled);
    }

    [Theory]
    [InlineData(true, "Development", "true", true)]
    [InlineData(true, "Review", null, true)]
    [InlineData(false, "Development", "true", false)]
    [InlineData(true, "Production", "true", false)]
    [InlineData(true, "Development", "false", false)]
    public void IsAllowed_NeedsDevToolsAndNotProductionAndTheConfiguredFake(
        bool devTools, string environment, string? useFake, bool expected)
    {
        Assert.Equal(expected, DevNotifyCapture.IsAllowed(Config(devTools, useFake), Env(environment)));
    }

    [Fact]
    public async Task RecordAsync_NeverKeepsTheAddressOrPupilNameValues()
    {
        var capture = Capture();

        await capture.RecordAsync("pat@school.test", "template-1",
            new Dictionary<string, object>
            {
                ["subject"] = "Subject",
                ["email address"] = "pat@school.test",
                ["references"] = "REF1 - Jamie Pupilname - Add"
            },
            null, null, CancellationToken.None);

        var kept = Assert.Single(await capture.ReadAsync("pat@school.test", CancellationToken.None));
        Assert.Equal(["subject"], kept.Personalisation.Keys);
    }

    [Fact]
    public void IsAllowed_IsFalse_WithNoHostEnvironment()
    {
        Assert.False(DevNotifyCapture.IsAllowed(Config(true, "true"), null));
    }

    [Fact]
    public void TheRegisteredCapture_IsOn_WhenAllowed()
    {
        using var provider = Provider(Config(true, "true"), Env("Development"));

        Assert.True(provider.GetRequiredService<IDevNotifyCapture>().IsEnabled);
    }

    [Theory]
    [InlineData(false, "Development", "true")]
    [InlineData(true, "Production", "true")]
    [InlineData(true, "Development", "false")]
    public void TheRegisteredCapture_IsOff_WhenNotAllowed(bool devTools, string environment, string useFake)
    {
        using var provider = Provider(Config(devTools, useFake), Env(environment));

        Assert.False(provider.GetRequiredService<IDevNotifyCapture>().IsEnabled);
    }

    [Fact]
    public void TheRegisteredCapture_IsOff_WhenNoSharedCacheIsRegistered()
    {
        using var provider = Provider(Config(true, "true"), Env("Development"), withCache: false);

        Assert.False(provider.GetRequiredService<IDevNotifyCapture>().IsEnabled);
    }

    private static ServiceProvider Provider(IConfiguration config, IHostEnvironment env, bool withCache = true)
    {
        var services = new ServiceCollection();
        services.AddSingleton(env);
        if (withCache) services.AddDistributedMemoryCache();
        services.AddDevNotifyCapture(config);
        return services.BuildServiceProvider();
    }

    private static IConfiguration Config(bool devTools, string? useFake)
    {
        var values = new Dictionary<string, string?> { ["environment"] = "Development", ["Dev:ToolsEnabled"] = devTools ? "true" : "false" };
        if (useFake is not null) values["Notify:UseFake"] = useFake;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static IHostEnvironment Env(string name)
    {
        var env = Substitute.For<IHostEnvironment>();
        env.EnvironmentName.Returns(name);
        return env;
    }
}
