using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The send-time check of a queued sign-up confirmation, against a real database. An email that
/// waited in the queue goes out only while its link works and its address is not suppressed.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SignupConfirmationGateTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly string _address = $"gate-{Guid.NewGuid():N}@example.test";
    private readonly Guid _subscriberId = Guid.NewGuid();
    private readonly List<Guid> _extraSubscriberIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = _subscriberId, EmailNormalised = _address, Origin = "Anonymous", CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = _extraSubscriberIds.Append(_subscriberId).ToList();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
    }

    private static string NewHash() => SubscriberTokenService.HashForLookup(Guid.NewGuid().ToString("N"))!;

    private async Task<string> AddTokenAsync(
        DateTime? usedAt = null, DateTime? revokedAt = null, TimeSpan? lifetime = null, string? address = null)
    {
        var hash = NewHash();
        await using var ctx = fixture.CreateContext();
        ctx.SubscriberTokens.Add(new SubscriberToken
        {
            Id = Guid.NewGuid(), SubscriberId = _subscriberId, TokenHash = hash,
            EmailNormalised = address ?? _address,
            Scope = nameof(SubscriberTokenScope.ConfirmAddress),
            CreatedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = DateTime.UtcNow + (lifetime ?? TimeSpan.FromHours(1)),
            UsedAtUtc = usedAt, RevokedAtUtc = revokedAt
        });
        await ctx.SaveChangesAsync();
        return hash;
    }

    private async Task<bool> WantedAsync(string hash, string? address = null)
    {
        await using var ctx = fixture.CreateContext();
        var email = new SignupConfirmationEmail
        {
            Kind = SignupConfirmationKind.List, Email = address ?? _address, Title = "News",
            ConfirmUrl = "/notifications/confirm/x", Target = "list news", TokenHash = hash
        };
        return await new SignupConfirmationGate(ctx).IsStillWantedAsync(email, CancellationToken.None);
    }

    private SignupConfirmationEmail EmailFor(string hash) => new()
    {
        Kind = SignupConfirmationKind.List, Email = _address, Title = "News",
        ConfirmUrl = "/notifications/confirm/x", Target = "list news", TokenHash = hash
    };

    private async Task<SubscriberToken> TokenAsync(string hash)
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.SubscriberTokens.AsNoTracking().SingleAsync(t => t.TokenHash == hash);
    }

    // A link whose email went is kept for a repeat request, however old it is.
    [Fact]
    public async Task RecordSent_MarksTheLinkEmailed()
    {
        var hash = await AddTokenAsync();

        await using (var ctx = fixture.CreateContext())
        {
            await new SignupConfirmationGate(ctx).RecordSentAsync(EmailFor(hash), CancellationToken.None);
        }

        var token = await TokenAsync(hash);
        Assert.NotNull(token.EmailedAtUtc);
        Assert.Null(token.RevokedAtUtc);
    }

    // A link whose send failed is marked, not revoked. A repeat request then sends a fresh link, an
    // admin can still resend the email from the log, and a send that timed out but did reach the
    // inbox keeps a link that works.
    [Fact]
    public async Task RecordNotSent_MarksTheLinkFailed_AndLeavesItWorking()
    {
        var hash = await AddTokenAsync();

        await using (var ctx = fixture.CreateContext())
        {
            await new SignupConfirmationGate(ctx).RecordNotSentAsync(EmailFor(hash), CancellationToken.None);
        }

        var token = await TokenAsync(hash);
        Assert.NotNull(token.EmailFailedAtUtc);
        Assert.Null(token.RevokedAtUtc);
        Assert.Null(token.EmailedAtUtc);
    }

    // The mailer answers MayHaveGone when a send timed out and the email may have reached the
    // inbox. The sender then does not revoke the link: a link that was delivered still works, and a
    // repeat request sends a fresh one at once. The worst case is two confirmation emails.
    [Fact]
    public async Task Sender_WhenTheEmailMayHaveGone_StampsTheFailure_AndLeavesTheLinkUsable()
    {
        var hash = await AddTokenAsync();
        var mailer = Substitute.For<INotificationMailer>();
        mailer.SendListConfirmationAsync(default!, default!, default!, default!, default)
            .ReturnsForAnyArgs(DirectSendResult.MayHaveGone);

        await using (var ctx = fixture.CreateContext())
        {
            await new SignupConfirmationSender(mailer, new SignupConfirmationGate(ctx),
                NullLogger<SignupConfirmationSender>.Instance).SendAsync(EmailFor(hash), CancellationToken.None);
        }

        var token = await TokenAsync(hash);
        Assert.NotNull(token.EmailFailedAtUtc);
        Assert.Null(token.RevokedAtUtc);
        Assert.Null(token.EmailedAtUtc);
        Assert.True(await WantedAsync(hash));
    }

    [Fact]
    public async Task ALiveLinkForAnUnsuppressedAddress_IsWanted() =>
        Assert.True(await WantedAsync(await AddTokenAsync()));

    // The row moved to another address after the link was minted for the old one.
    [Fact]
    public async Task ALinkMintedForAnAddressTheRowHasLeft_IsNotWanted() =>
        Assert.False(await WantedAsync(await AddTokenAsync(address: $"old-{Guid.NewGuid():N}@example.test")));

    [Fact]
    public async Task AnUnknownLink_IsNotWanted() =>
        Assert.False(await WantedAsync(NewHash()));

    [Fact]
    public async Task ALinkThatWasUsed_IsNotWanted() =>
        Assert.False(await WantedAsync(await AddTokenAsync(usedAt: DateTime.UtcNow)));

    [Fact]
    public async Task ALinkThatWasRevoked_IsNotWanted() =>
        Assert.False(await WantedAsync(await AddTokenAsync(revokedAt: DateTime.UtcNow)));

    [Fact]
    public async Task ALinkThatExpired_IsNotWanted() =>
        Assert.False(await WantedAsync(await AddTokenAsync(lifetime: TimeSpan.FromMinutes(-1))));

    [Fact]
    public async Task ALinkOfAnotherScope_IsNotWanted()
    {
        var hash = NewHash();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.SubscriberTokens.Add(new SubscriberToken
            {
                Id = Guid.NewGuid(), SubscriberId = _subscriberId, TokenHash = hash,
                Scope = nameof(SubscriberTokenScope.ManagePreferences),
                CreatedAtUtc = DateTime.UtcNow, ExpiresAtUtc = DateTime.UtcNow.AddHours(1)
            });
            await ctx.SaveChangesAsync();
        }

        Assert.False(await WantedAsync(hash));
    }

    [Fact]
    public async Task ALiveLinkForASuppressedAddress_IsNotWanted()
    {
        var hash = await AddTokenAsync();
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Subscribers.Where(s => s.Id == _subscriberId)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow));
        }

        Assert.False(await WantedAsync(hash));
    }

    [Fact]
    public async Task AnAddressSuppressedOnAnotherRow_IsNotWanted()
    {
        // Suppression is by address. A bounce is recorded on whichever row the send resolved to.
        var hash = await AddTokenAsync();
        var otherId = Guid.NewGuid();
        _extraSubscriberIds.Add(otherId);
        await using (var ctx = fixture.CreateContext())
        {
            ctx.Subscribers.Add(new Subscriber
            {
                Id = otherId, UserSub = $"gate-sub-{otherId:N}", EmailNormalised = _address, Origin = "SignedIn",
                CreatedAtUtc = DateTime.UtcNow, SuppressedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        Assert.False(await WantedAsync(hash));
    }
}
