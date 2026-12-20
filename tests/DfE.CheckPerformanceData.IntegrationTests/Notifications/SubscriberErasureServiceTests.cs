using System.Text.Json;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Erasing every trace of one email address, physically, in one transaction — the highest-risk
/// operation this module has. Each test seeds a unique marker address so the strongest test, which
/// scans every text column in the schema, has something distinctive to look for.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriberErasureServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _listIds = [];
    private readonly List<Guid> _sendIds = [];
    private readonly List<Guid> _pageIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.SubscriptionEvents
            .Where(e => (e.MailingListId != null && _listIds.Contains(e.MailingListId.Value))
                || (e.PageNodeId != null && _pageIds.Contains(e.PageNodeId.Value)))
            .ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private static SubscriberErasureService Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx, TestRateLimiter.For(ctx));

    private async Task<(Guid Id, string Email)> SeedSubscriberAsync(
        string? emailOverride = null, bool signedIn = true)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        var email = emailOverride ?? $"erase-{Guid.NewGuid():N}@example.test";
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = signedIn ? $"dsi-{id:N}" : null, EmailNormalised = email,
            Origin = signedIn ? "SignedIn" : "Anonymous", ConfirmedAtUtc = DateTime.UtcNow,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return (id, email);
    }

    private async Task<Guid> SeedListAsync()
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"erase-{id:N}"[..30], Name = "Erasure test list", CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedPageAsync()
    {
        var id = Guid.NewGuid();
        _pageIds.Add(id);
        var slug = id.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"erase-{slug}", Title = "Erasure test page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedSendWithRecipientAsync(Guid subscriberId, string status = "Sent")
    {
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        var recipientId = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", Subject = "Erasure test", CreatedAtUtc = DateTime.UtcNow
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = recipientId, NotificationSendId = sendId, SubscriberId = subscriberId, Status = status,
            SentAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return recipientId;
    }

    private async Task<NpgsqlConnection> OpenHolderAsync()
    {
        var holder = new NpgsqlConnection(fixture.ConnectionString);
        await holder.OpenAsync();
        return holder;
    }

    // Waits until some backend in this database is parked on a row lock, so a test knows the
    // operation under test has reached the lock the holder is sitting on.
    private async Task WaitUntilABackendIsBlockedAsync()
    {
        await using var probe = await OpenHolderAsync();
        for (var i = 0; i < 100; i++)
        {
            await using var cmd = probe.CreateCommand();
            cmd.CommandText = """
                SELECT count(*) FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                """;
            if ((long)(await cmd.ExecuteScalarAsync())! > 0) return;
            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException("Nothing ever blocked on a row lock.");
    }

    private async Task<ErasureResult> EraseOnAnotherContextAsync(Guid id)
    {
        await using var ctx = fixture.CreateContext();
        return await Sut(ctx).EraseAsync(id, keepBlocked: false, "admin-sub");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // The blocked row an erasure keeps is stamped from the injected clock, so a test can pin it.
    [Fact]
    public async Task EraseKeepingTheAddressBlocked_StampsTheBlockedRowFromTheInjectedClock()
    {
        var pinned = new DateTimeOffset(2041, 5, 6, 7, 8, 9, TimeSpan.Zero);
        var (id, email) = await SeedSubscriberAsync();

        await using (var runCtx = fixture.CreateContext())
        {
            Assert.Equal(ErasureResult.Erased, await new SubscriberErasureService(
                runCtx, TestRateLimiter.For(runCtx), new FixedClock(pinned)).EraseAsync(id, keepBlocked: true, "admin-sub"));
        }

        await using var verify = fixture.CreateContext();
        var blocked = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == email);
        try
        {
            Assert.Equal("Blocked", blocked.Origin);
            Assert.Equal(pinned.UtcDateTime, blocked.CreatedAtUtc);
            Assert.Equal(pinned.UtcDateTime, blocked.SuppressedAtUtc);
        }
        finally
        {
            await verify.Subscribers.Where(s => s.Id == blocked.Id).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Erasure_DeletesThePendingItems()
    {
        var pageId = await SeedPageAsync();
        var (id, _) = await SeedSubscriberAsync();
        var (otherId, _) = await SeedSubscriberAsync();
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        await using (var seed = fixture.CreateContext())
        {
            seed.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = "PageChanged", PageNodeId = pageId, Subject = "Held", CreatedAtUtc = DateTime.UtcNow
            });
            foreach (var subscriberId in new[] { id, otherId })
            {
                var follow = new PageSubscription
                {
                    Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
                };
                seed.PageSubscriptions.Add(follow);
                seed.NotificationDigestItems.Add(new NotificationDigestItem
                {
                    Id = Guid.NewGuid(), NotificationSendId = sendId, PageSubscriptionId = follow.Id,
                    CreatedAtUtc = DateTime.UtcNow
                });
            }
            await seed.SaveChangesAsync();
        }

        await using var runCtx = fixture.CreateContext();
        Assert.Equal(ErasureResult.Erased, await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub"));

        await using var verify = fixture.CreateContext();
        var left = Assert.Single(await verify.NotificationDigestItems.Where(i => i.NotificationSendId == sendId).ToListAsync());
        Assert.Equal(otherId, await verify.PageSubscriptions
            .Where(s => s.Id == left.PageSubscriptionId).Select(s => s.SubscriberId).SingleAsync());
    }

    [Fact]
    public async Task Erase_WhenTheRowMovedToAnotherAddressSinceTheOperatorLookedAtIt_ErasesNothing()
    {
        // The operator confirmed the old mailbox. Before they clicked, the row signed in under a
        // new address that another account also holds. Erasing "this row's address" would now wipe
        // the other account too — it must refuse instead.
        var (id, oldEmail) = await SeedSubscriberAsync();
        var (otherId, newEmail) = await SeedSubscriberAsync();
        await using (var move = fixture.CreateContext())
        {
            await move.Subscribers.Where(x => x.Id == id)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.EmailNormalised, newEmail));
        }

        await using var runCtx = fixture.CreateContext();
        var result = await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub", expectedEmail: oldEmail);

        Assert.Equal(ErasureResult.AddressChanged, result);
        await using var verify = fixture.CreateContext();
        Assert.True(await verify.Subscribers.AnyAsync(x => x.Id == id));
        Assert.True(await verify.Subscribers.AnyAsync(x => x.Id == otherId));
    }

    [Fact]
    public async Task Erase_WhenTheExpectedAddressMatches_Erases()
    {
        var (id, email) = await SeedSubscriberAsync();

        await using var runCtx = fixture.CreateContext();
        var result = await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub", expectedEmail: email.ToUpperInvariant());

        Assert.Equal(ErasureResult.Erased, result);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(x => x.Id == id));
    }

    [Fact]
    public async Task Erase_RemovesEveryRowOnTheAddress_AndTheirSubscriptionsAndTokens()
    {
        var listId = await SeedListAsync();
        var (id, email) = await SeedSubscriberAsync();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow,
                FirstName = "Zebedee", LastName = "Quennell"
            });
            ctx.SubscriberTokens.Add(new SubscriberToken
            {
                Id = Guid.NewGuid(), SubscriberId = id, TokenHash = $"hash-{id:N}", EmailNormalised = email,
                Scope = "UnsubscribeAll", CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using var runCtx = fixture.CreateContext();
        var result = await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub");

        Assert.Equal(ErasureResult.Erased, result);

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.EmailNormalised == email));
        Assert.False(await verify.ListSubscriptions.AnyAsync(m => m.SubscriberId == id));
        Assert.False(await verify.SubscriberTokens.AnyAsync(t => t.SubscriberId == id));
    }

    [Fact]
    public async Task Erase_RemovesTheTokensSentToTheAddress_HeldByARowThatHasMovedAway()
    {
        // A token keeps the address it was sent to. The row it names may now be on another address,
        // so the erasure finds such tokens by their own address.
        var (erased, email) = await SeedSubscriberAsync();
        var (moved, _) = await SeedSubscriberAsync();
        var keptHash = $"kept-{moved:N}";
        await using (var ctx = fixture.CreateContext())
        {
            ctx.SubscriberTokens.Add(new SubscriberToken
            {
                Id = Guid.NewGuid(), SubscriberId = moved, TokenHash = $"old-{moved:N}", EmailNormalised = email,
                Scope = "UnsubscribeAll", CreatedAtUtc = DateTime.UtcNow
            });
            ctx.SubscriberTokens.Add(new SubscriberToken
            {
                Id = Guid.NewGuid(), SubscriberId = moved, TokenHash = keptHash, EmailNormalised = $"other-{moved:N}@example.test",
                Scope = "UnsubscribeAll", CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(erased, keepBlocked: false, "admin-sub");

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.SubscriberTokens.AnyAsync(t => t.EmailNormalised == email));
        Assert.True(await verify.SubscriberTokens.AnyAsync(t => t.TokenHash == keptHash));
        var entry = await verify.AuditEntries
            .SingleAsync(a => a.EntityType == "Subscriber" && a.Action == "Erase" && a.EntityId == erased.ToString());
        using var doc = JsonDocument.Parse(entry.NewValues!);
        Assert.Equal(1, doc.RootElement.GetProperty("tokens").GetInt32());
    }


    // A send row keeps the address it was sent to. The account it names can have moved to another
    // address since, so the erasure finds such rows by their own address too, and leaves the moved
    // account's subscription alone.
    [Fact]
    public async Task Erase_ClearsTheSentToAddress_OnARowOfAnAccountThatHasMovedAway()
    {
        var (erased, email) = await SeedSubscriberAsync();
        var (moved, _) = await SeedSubscriberAsync();
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        var movedRecipientId = Guid.NewGuid();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = "PageChanged", Subject = "Erasure test", CreatedAtUtc = DateTime.UtcNow
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = movedRecipientId, NotificationSendId = sendId, SubscriberId = moved, Status = "Sent",
                SentToEmail = email, SentAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(erased, keepBlocked: false, "admin-sub");

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == movedRecipientId);
        Assert.Null(recipient.SentToEmail);
        Assert.Equal(moved, recipient.SubscriberId);
        Assert.True(await verify.Subscribers.AnyAsync(s => s.Id == moved));
    }
    [Fact]
    public async Task Erase_KeepsRecipientRows_WithNoSubscriber_AndNoLastError()
    {
        var (id, email) = await SeedSubscriberAsync();
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        var recipientId = Guid.NewGuid();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = "PageChanged", Subject = "Erasure test", CreatedAtUtc = DateTime.UtcNow
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = recipientId, NotificationSendId = sendId, SubscriberId = id, Status = "Sent",
                SentAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow, LastError = "a transient error"
            });
            await ctx.SaveChangesAsync();
        }

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub");

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == recipientId);
        Assert.Null(recipient.SubscriberId);
        Assert.Null(recipient.LastError);
        Assert.Equal("Sent", recipient.Status);
    }

    [Fact]
    public async Task Erase_SkipsPendingRecipientRows_AsErased()
    {
        var (id, email) = await SeedSubscriberAsync();
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        var recipientId = Guid.NewGuid();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = "PageChanged", Subject = "Erasure test", CreatedAtUtc = DateTime.UtcNow
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = recipientId, NotificationSendId = sendId, SubscriberId = id, Status = "Pending",
                CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub");

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == recipientId);
        Assert.Equal("Skipped", recipient.Status);
        Assert.Equal("Erased", recipient.SkipReason);
    }

    [Fact]
    public async Task Erase_WhenSkippingTheLastOutstandingRecipientOfASend_StampsTheSendCompletedAtUtc()
    {
        var (id, _) = await SeedSubscriberAsync();
        var (otherId, _) = await SeedSubscriberAsync();
        var drainedSendId = Guid.NewGuid();
        var openSendId = Guid.NewGuid();
        _sendIds.Add(drainedSendId);
        _sendIds.Add(openSendId);
        await using (var ctx = fixture.CreateContext())
        {
            foreach (var sendId in new[] { drainedSendId, openSendId })
            {
                ctx.NotificationSends.Add(new NotificationSend
                {
                    Id = sendId, Kind = "PageChanged", Subject = "Erasure test", CreatedAtUtc = DateTime.UtcNow
                });
                ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
                {
                    Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = id, Status = "Pending",
                    CreatedAtUtc = DateTime.UtcNow
                });
            }
            // A second person is still waiting on the open send, so it must not be stamped.
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = openSendId, SubscriberId = otherId, Status = "Pending",
                CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub");

        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == drainedSendId)).CompletedAtUtc);
        Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == openSendId)).CompletedAtUtc);
    }

    // Sign-up counts against the mailbox, not the address as typed, in two windows. Erasure must
    // forget both keys, built the way sign-up builds them, or the erased address stays limited and a
    // value made from it stays in the rate-limit table.
    [Fact]
    public async Task Erase_ForgetsBothSignupRateLimits_ForTheMailbox()
    {
        var (id, email) = await SeedSubscriberAsync($"erase-{Guid.NewGuid():N}+news@example.test");
        var keys = SignupRateLimitKeys.ForAddress(email);
        Assert.Equal(2, keys.Count);
        Assert.All(keys, key => Assert.DoesNotContain("+news", key));
        await using (var ctx = fixture.CreateContext())
        {
            foreach (var key in keys)
            {
                await TestRateLimiter.For(ctx).AcquireAsync(key, 3, TimeSpan.FromDays(1));
            }
        }

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub");

        // No direct read of the hashed rate-limit table is exposed, so this proves each key starts
        // fresh: a first acquire after erasure reports count 1, not a continuation.
        await using var verify = fixture.CreateContext();
        foreach (var key in keys)
        {
            var decision = await TestRateLimiter.For(verify).AcquireAsync(key, 3, TimeSpan.FromDays(1));
            Assert.Equal(1, decision.Count);
        }
    }

    [Fact]
    public async Task Erase_WritesOneAuditEntry_WithCountsAndNoAddressOrName()
    {
        var listId = await SeedListAsync();
        var (id, email) = await SeedSubscriberAsync();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow,
                FirstName = "Zebedee"
            });
            await ctx.SaveChangesAsync();
        }

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub");

        await using var verify = fixture.CreateContext();
        var entries = await verify.AuditEntries
            .Where(a => a.EntityType == "Subscriber" && a.Action == "Erase" && a.EntityId == id.ToString())
            .ToListAsync();
        var entry = Assert.Single(entries);
        Assert.NotNull(entry.NewValues);
        Assert.DoesNotContain('@', entry.NewValues);
        Assert.DoesNotContain("Zebedee", entry.NewValues);
        Assert.Equal("admin-sub", entry.UserId);

        using var doc = JsonDocument.Parse(entry.NewValues!);
        Assert.Equal(1, doc.RootElement.GetProperty("listSubscriptions").GetInt32());
        Assert.False(doc.RootElement.GetProperty("keptBlocked").GetBoolean());
    }

    [Fact]
    public async Task Erase_DeletesTheAddressesEmailLogRows_AndLeavesOtherAddresses()
    {
        var (id, email) = await SeedSubscriberAsync();
        var otherEmail = $"erase-other-{Guid.NewGuid():N}@example.test";
        // The email log stores each recipient lower-cased (EmailLogTests pins this), as here.
        var mine = new[] { email, email };
        await using (var ctx = fixture.CreateContext())
        {
            foreach (var recipient in mine.Append(otherEmail))
            {
                ctx.EmailLogEntries.Add(new EmailLogEntry
                {
                    Id = Guid.NewGuid(), CreatedAtUtc = DateTime.UtcNow, Source = "Module",
                    TemplateKey = "Generic", Recipient = recipient, Subject = "Erasure test",
                    Outcome = "Sent"
                });
            }
            await ctx.SaveChangesAsync();
        }

        try
        {
            await using var runCtx = fixture.CreateContext();
            await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub");

            await using var verify = fixture.CreateContext();
            Assert.False(await verify.EmailLogEntries.AnyAsync(e => e.Recipient.ToLower() == email));
            Assert.Equal(1, await verify.EmailLogEntries.CountAsync(e => e.Recipient == otherEmail));

            var entry = await verify.AuditEntries
                .SingleAsync(a => a.EntityType == "Subscriber" && a.Action == "Erase" && a.EntityId == id.ToString());
            Assert.DoesNotContain('@', entry.NewValues!);
            using var doc = JsonDocument.Parse(entry.NewValues!);
            Assert.Equal(2, doc.RootElement.GetProperty("emailLogRows").GetInt32());
        }
        finally
        {
            await using var cleanup = fixture.CreateContext();
            await cleanup.EmailLogEntries
                .Where(e => e.Recipient.ToLower() == email || e.Recipient == otherEmail).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Erase_KeepBlocked_LeavesOneBareSuppressedRowWithAFreshId_AndNothingElse()
    {
        var (id, email) = await SeedSubscriberAsync();

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(id, keepBlocked: true, "admin-sub");

        await using var verify = fixture.CreateContext();
        var rows = await verify.Subscribers.Where(s => s.EmailNormalised == email).ToListAsync();
        var row = Assert.Single(rows);
        _subscriberIds.Add(row.Id);
        Assert.NotEqual(id, row.Id);
        Assert.Null(row.UserSub);
        Assert.Null(row.DisplayName);
        Assert.Equal("Blocked", row.Origin);
        Assert.NotNull(row.SuppressedAtUtc);
        Assert.Equal("manual", row.SuppressionReason);
    }

    [Fact]
    public async Task Erase_KeepBlocked_ThenAnonymousSignup_SendsNothing()
    {
        var (id, email) = await SeedSubscriberAsync(signedIn: false);

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(id, keepBlocked: true, "admin-sub");

        await using var verify = fixture.CreateContext();
        var suppressed = await AddressSuppression.IsSuppressedAsync(verify, email);
        Assert.True(suppressed);
        var row = await verify.Subscribers.SingleAsync(s => s.EmailNormalised == email);
        _subscriberIds.Add(row.Id);
    }

    [Fact]
    public async Task Erase_Forget_ThenAnonymousSignup_WorksAsANewPerson()
    {
        var (id, email) = await SeedSubscriberAsync(signedIn: false);

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub");

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.EmailNormalised == email));
        var suppressed = await AddressSuppression.IsSuppressedAsync(verify, email);
        Assert.False(suppressed);
    }

    [Fact]
    public async Task Erase_UnknownId_IsNotFound_AndWritesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var before = await ctx.AuditEntries.CountAsync(a => a.Action == "Erase");

        var result = await Sut(ctx).EraseAsync(Guid.NewGuid(), keepBlocked: false, "admin-sub");

        Assert.Equal(ErasureResult.NotFound, result);
        await using var verify = fixture.CreateContext();
        Assert.Equal(before, await verify.AuditEntries.CountAsync(a => a.Action == "Erase"));
    }

    [Fact]
    public async Task Erase_LeavesNoTraceOfTheAddressOrNamesAnywhere()
    {
        var listId = await SeedListAsync();
        var marker = Guid.NewGuid().ToString("N");
        var email = $"erase-trace-{marker}@example.test";
        var (id, _) = await SeedSubscriberAsync(email);
        await using (var ctx = fixture.CreateContext())
        {
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow,
                FirstName = $"Zebedee{marker}", LastName = $"Quennell{marker}"
            });
            await ctx.SaveChangesAsync();
        }

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub");

        await using var verify = fixture.CreateContext();
        var columns = await verify.Database.SqlQueryRaw<TextColumn>("""
            SELECT table_name AS "TableName", column_name AS "ColumnName"
            FROM information_schema.columns
            WHERE table_schema = 'public' AND data_type IN ('character varying', 'text', 'jsonb', 'json')
            """).ToListAsync();

        // Table and column names cannot be bind parameters, so this interpolates identifiers read
        // straight back from information_schema — never attacker input — into the query text.
#pragma warning disable EF1002
        foreach (var column in columns)
        {
            var hitEmail = await verify.Database.SqlQueryRaw<int>(
                $"""SELECT count(*)::int AS "Value" FROM "{column.TableName}" WHERE "{column.ColumnName}"::text ILIKE '%{email}%'""")
                .SingleAsync();
            Assert.True(hitEmail == 0, $"{column.TableName}.{column.ColumnName} still holds the erased address");

            var hitName = await verify.Database.SqlQueryRaw<int>(
                $"""SELECT count(*)::int AS "Value" FROM "{column.TableName}" WHERE "{column.ColumnName}"::text ILIKE '%Zebedee{marker}%'""")
                .SingleAsync();
            Assert.True(hitName == 0, $"{column.TableName}.{column.ColumnName} still holds the erased first name");

            var hitLastName = await verify.Database.SqlQueryRaw<int>(
                $"""SELECT count(*)::int AS "Value" FROM "{column.TableName}" WHERE "{column.ColumnName}"::text ILIKE '%Quennell{marker}%'""")
                .SingleAsync();
            Assert.True(hitLastName == 0, $"{column.TableName}.{column.ColumnName} still holds the erased last name");
        }
#pragma warning restore EF1002
    }

    private sealed class TextColumn
    {
        public string TableName { get; set; } = string.Empty;
        public string ColumnName { get; set; } = string.Empty;
    }

    [Theory]
    [InlineData(30, "Skipped", "Erased")]
    [InlineData(1, "Sending", null)]
    public async Task Erase_SettlesASendingRow_OnlyOncePastItsLease(int claimedMinutesAgo, string expectedStatus, string? expectedReason)
    {
        // Erasing nulls the recipient's subscriber_id, and the outbox claim never picks up a row
        // with no subscriber — so a Sending row whose worker has died would stay Sending forever.
        // A row still inside its lease belongs to a live worker and is left alone.
        var (id, _) = await SeedSubscriberAsync();
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        var recipientId = Guid.NewGuid();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = "PageChanged", Subject = "Erasure test", CreatedAtUtc = DateTime.UtcNow
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = recipientId, NotificationSendId = sendId, SubscriberId = id, Status = "Sending",
                ClaimedAtUtc = DateTime.UtcNow.AddMinutes(-claimedMinutesAgo), CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using var runCtx = fixture.CreateContext();
        await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub");

        await using var verify = fixture.CreateContext();
        var recipient = await verify.NotificationSendRecipients.SingleAsync(r => r.Id == recipientId);
        Assert.Null(recipient.SubscriberId);
        Assert.Equal(expectedStatus, recipient.Status);
        Assert.Equal(expectedReason, recipient.SkipReason);
    }

    [Fact]
    public async Task Erase_TagsLedgerRemovalsAsErasure_AndDetachesAllTheirLedgerRows()
    {
        var listId = await SeedListAsync();
        var pageId = await SeedPageAsync();
        var (id, _) = await SeedSubscriberAsync();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using (var runCtx = fixture.CreateContext())
        {
            await Sut(runCtx).EraseAsync(id, keepBlocked: false, "admin-sub");
        }

        await using var verify = fixture.CreateContext();
        var events = await verify.SubscriptionEvents
            .Where(e => e.MailingListId == listId || e.PageNodeId == pageId)
            .ToListAsync();

        var removed = events.Where(e => e.Kind == "Removed").ToList();
        Assert.Equal(2, removed.Count);
        Assert.All(removed, e => Assert.Equal(SubscriptionEventSources.Erasure, e.Source));
        Assert.Equal(4, events.Count);
        Assert.All(events, e => Assert.Null(e.SubscriberId));
        Assert.False(await verify.SubscriptionEvents.AnyAsync(e => e.SubscriberId == id));
    }

    [Fact]
    public async Task Erase_ConcurrentWithAnEnqueueOnTheSameAddress_DoesNotDeadlock()
    {
        // Two rows on one address, both following a page. Erasure locks the address's subscriber
        // rows lowest id first. The enqueue's recipient inserts take a share lock on each subscriber
        // row as well, so the enqueue must take its own in that same order: while something holds
        // the lowest-id row, the enqueue has to wait there without already holding the higher one,
        // or an erasure that wants the higher one next would wait on it in a cycle.
        var pageId = await SeedPageAsync();
        var email = $"erase-enqueue-{Guid.NewGuid():N}@example.test";
        var ordered = new[] { Guid.NewGuid(), Guid.NewGuid() }.Order().ToArray();
        var (low, high) = (ordered[0], ordered[1]);

        // Higher id inserted first, so a scan that ignored ORDER BY would meet it first.
        foreach (var subscriberId in new[] { high, low })
        {
            _subscriberIds.Add(subscriberId);
            await using var ctx = fixture.CreateContext();
            ctx.Subscribers.Add(new Subscriber
            {
                Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = email, Origin = "SignedIn",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using var holder = await OpenHolderAsync();
        await using var holderTx = await holder.BeginTransactionAsync();
        await using (var lockLow = holder.CreateCommand())
        {
            lockLow.Transaction = holderTx;
            lockLow.CommandText = "SELECT id FROM subscribers WHERE id = @id FOR UPDATE";
            lockLow.Parameters.AddWithValue("id", low);
            await lockLow.ExecuteNonQueryAsync();
        }

        Task<Guid?> enqueue = Task.Run(async () =>
        {
            await using var ctx = fixture.CreateContext();
            return await new NotificationOutbox(ctx)
                .EnqueuePageChangeAsync(pageId, "Page updated", null, "editor", null);
        });

        try
        {
            await WaitUntilABackendIsBlockedAsync();

            // NOWAIT fails at once if the enqueue already holds a share lock on the higher row.
            await using var tryHigh = holder.CreateCommand();
            tryHigh.Transaction = holderTx;
            tryHigh.CommandText = "SELECT id FROM subscribers WHERE id = @id FOR UPDATE NOWAIT";
            tryHigh.Parameters.AddWithValue("id", high);
            await tryHigh.ExecuteNonQueryAsync();
        }
        finally
        {
            await holderTx.RollbackAsync();
        }

        Assert.NotNull(await enqueue);

        // With the holder gone, an erasure of the address completes against the finished send.
        Assert.Equal(ErasureResult.Erased, await EraseOnAnotherContextAsync(low));
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.EmailNormalised == email));
    }

    [Fact]
    public async Task Erase_ConcurrentWithTheReconcilerOnTheSameRecipient_DoesNotDeadlock()
    {
        // Erasure takes the address's recipient rows before its subscriber rows, the same order
        // the delivery reconciler and the sign-in merge use. A holder standing in for one of those
        // keeps a recipient row locked; erasure must wait for it without yet holding the subscriber row the
        // holder wants next, and then finish cleanly once it lets go.
        var (id, email) = await SeedSubscriberAsync();
        var recipientId = await SeedSendWithRecipientAsync(id);

        await using var holder = await OpenHolderAsync();
        await using var holderTx = await holder.BeginTransactionAsync();
        await using (var lockCmd = holder.CreateCommand())
        {
            lockCmd.Transaction = holderTx;
            lockCmd.CommandText = "SELECT id FROM notification_send_recipients WHERE id = @id FOR UPDATE";
            lockCmd.Parameters.AddWithValue("id", recipientId);
            await lockCmd.ExecuteNonQueryAsync();
        }

        var erase = Task.Run(() => EraseOnAnotherContextAsync(id));
        try
        {
            await WaitUntilABackendIsBlockedAsync();
            Assert.False(erase.IsCompleted);

            // The reconciler's next step is the subscriber row. Erasure, still waiting on the
            // recipient row, must not hold it yet: NOWAIT fails at once if it does, which is the
            // other half of a lock cycle.
            await using var trySubscriber = holder.CreateCommand();
            trySubscriber.Transaction = holderTx;
            trySubscriber.CommandText = "SELECT id FROM subscribers WHERE id = @id FOR UPDATE NOWAIT";
            trySubscriber.Parameters.AddWithValue("id", id);
            await trySubscriber.ExecuteNonQueryAsync();
        }
        finally
        {
            await holderTx.RollbackAsync();
        }

        Assert.Equal(ErasureResult.Erased, await erase);

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.EmailNormalised == email));
        Assert.Null((await verify.NotificationSendRecipients.SingleAsync(r => r.Id == recipientId)).SubscriberId);
    }

    [Fact]
    public async Task Erase_AddressGainsARowBetweenSnapshotAndLock_RetriesAndErasesIt()
    {
        // Erasure reads the address's rows, then locks them. A row that lands in between (an open
        // sign-up, a sign-in) must not be left behind: the set is re-read and erased in full.
        var (id, email) = await SeedSubscriberAsync();
        var recipientId = await SeedSendWithRecipientAsync(id);

        await using var holder = await OpenHolderAsync();
        await using var holderTx = await holder.BeginTransactionAsync();
        await using (var lockCmd = holder.CreateCommand())
        {
            lockCmd.Transaction = holderTx;
            lockCmd.CommandText = "SELECT id FROM notification_send_recipients WHERE id = @id FOR UPDATE";
            lockCmd.Parameters.AddWithValue("id", recipientId);
            await lockCmd.ExecuteNonQueryAsync();
        }

        var erase = Task.Run(() => EraseOnAnotherContextAsync(id));
        Guid lateArrival;
        try
        {
            // Erasure has taken its snapshot and is waiting on the recipient lock: add a row now.
            await WaitUntilABackendIsBlockedAsync();
            (lateArrival, _) = await SeedSubscriberAsync(email, signedIn: false);
        }
        finally
        {
            await holderTx.RollbackAsync();
        }

        Assert.Equal(ErasureResult.Erased, await erase);

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.EmailNormalised == email));
        Assert.False(await verify.Subscribers.AnyAsync(s => s.Id == lateArrival));
        var audit = await verify.AuditEntries.SingleAsync(
            a => a.EntityType == "Subscriber" && a.Action == "Erase"
                && a.EntityId == (id.CompareTo(lateArrival) < 0 ? id : lateArrival).ToString());
        Assert.Contains(id.ToString(), audit.NewValues!);
        Assert.Contains(lateArrival.ToString(), audit.NewValues!);
    }
}
