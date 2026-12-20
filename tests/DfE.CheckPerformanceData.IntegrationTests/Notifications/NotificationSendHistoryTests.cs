using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The read side of the send history: one query path the index and the drill-in share, so the two
/// screens cannot disagree about what happened to a send.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed partial class NotificationSendHistoryTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<Guid> _sendIds = [];
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _otherPageIds = [];

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"history-{slug}", Title = "History page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId || _otherPageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private NotificationSendHistory Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private sealed record SeededRow(
        string Status, string? DeliveryStatus = null, string? SkipReason = null,
        int Attempts = 1, string? LastError = null);

    private async Task<Guid> SeedSendAsync(
        DateTime createdAtUtc, string subject, IReadOnlyList<SeededRow> rows,
        DateTime? completedAtUtc = null, DateTime? cancelledAtUtc = null, string? cancelledBy = null,
        string? createdBy = "editor@school.test", string? ruleKey = null, Guid? templateVersionId = null,
        Guid? pageNodeId = null, string kind = "PageChanged", bool noPage = false, Guid? mailingListId = null)
    {
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = kind, PageNodeId = noPage ? null : pageNodeId ?? _pageId,
            MailingListId = mailingListId, Subject = subject,
            CreatedAtUtc = createdAtUtc, CreatedBy = createdBy, RecipientCount = rows.Count,
            CompletedAtUtc = completedAtUtc, CancelledAtUtc = cancelledAtUtc, CancelledBy = cancelledBy,
            RuleKey = ruleKey, EmailTemplateVersionId = templateVersionId
        });

        foreach (var row in rows)
        {
            var subscriberId = Guid.NewGuid();
            _subscriberIds.Add(subscriberId);
            ctx.Subscribers.Add(new Subscriber
            {
                Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = $"{subscriberId:N}@school.test",
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
                Status = row.Status, DeliveryStatus = row.DeliveryStatus, SkipReason = row.SkipReason,
                Attempts = row.Attempts, LastError = row.LastError, CreatedAtUtc = createdAtUtc,
                SentAtUtc = row.Status is "Sent" ? createdAtUtc : null,
                NotifyMessageId = row.Status is "Sent" ? Guid.NewGuid().ToString() : null
            });
        }

        await ctx.SaveChangesAsync();
        return sendId;
    }

    private async Task<Guid> SeedOtherPageAsync(string title, bool deleted = false)
    {
        var id = Guid.NewGuid();
        _otherPageIds.Add(id);
        await using var ctx = fixture.CreateContext();
        var slug = id.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"history-{slug}", Title = title,
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow,
            DeletedDate = deleted ? DateTime.UtcNow : null
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    [Fact]
    public async Task List_FilteredByPage_ReturnsOnlyThatPagesSends_AndItsOwnTotal()
    {
        var baseline = DateTime.UtcNow.AddYears(6);
        var other = await SeedOtherPageAsync("Other page");
        var mine1 = await SeedSendAsync(baseline, "Mine 1", [new SeededRow("Sent")]);
        var mine2 = await SeedSendAsync(baseline.AddHours(1), "Mine 2", [new SeededRow("Sent")]);
        await SeedSendAsync(baseline.AddHours(2), "Theirs", [new SeededRow("Sent")], pageNodeId: other);
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).ListAsync(1, 20, _pageId);

        Assert.Equal(2, result.Total);
        Assert.Equal([mine2, mine1], result.Sends.Select(s => s.Id));
    }

    [Fact]
    public async Task List_FilteredByPage_PagesWithinTheFilteredSet()
    {
        var baseline = DateTime.UtcNow.AddYears(6);
        for (var i = 0; i < 3; i++)
        {
            await SeedSendAsync(baseline.AddHours(i), $"Mine {i}", [new SeededRow("Sent")]);
        }
        await using var ctx = fixture.CreateContext();

        var page2 = await Sut(ctx).ListAsync(2, 2, _pageId);

        Assert.Equal(3, page2.Total);
        Assert.Single(page2.Sends);
    }

    // A hand-edited ?page= far past the end shows an empty page, not a 500 from a wrapped OFFSET.
    [Fact]
    public async Task List_AndRecipients_WithAHugePageNumber_AreEmpty()
    {
        await using var ctx = fixture.CreateContext();

        var sends = await Sut(ctx).ListAsync(int.MaxValue, 50, _pageId);
        var recipients = await Sut(ctx).GetRecipientsAsync(Guid.NewGuid(), default, int.MaxValue, 50);

        Assert.Empty(sends.Sends);
        Assert.NotNull(recipients);
    }

    [Fact]
    public async Task List_FilteredByAPageWithNoSends_IsEmpty()
    {
        await using var ctx = fixture.CreateContext();

        var result = await Sut(ctx).ListAsync(1, 20, Guid.NewGuid());

        Assert.Equal(0, result.Total);
        Assert.Empty(result.Sends);
    }

    [Fact]
    public async Task PagesWithSends_ListsEachPageOnce_IncludingDeletedPages_AndSkipsPagesWithNoSends()
    {
        var deleted = await SeedOtherPageAsync("Gone page", deleted: true);
        var neverSent = await SeedOtherPageAsync("Quiet page");
        var baseline = DateTime.UtcNow.AddYears(6);
        await SeedSendAsync(baseline, "A", [new SeededRow("Sent")]);
        await SeedSendAsync(baseline.AddHours(1), "B", [new SeededRow("Sent")]);
        await SeedSendAsync(baseline.AddHours(2), "C", [new SeededRow("Sent")], pageNodeId: deleted);
        await using var ctx = fixture.CreateContext();

        var options = await Sut(ctx).ListPagesWithSendsAsync();

        Assert.Single(options, o => o.Id == _pageId);
        Assert.Equal("History page", options.Single(o => o.Id == _pageId).Title);
        Assert.False(options.Single(o => o.Id == _pageId).Deleted);
        var gone = options.Single(o => o.Id == deleted);
        Assert.Equal("Gone page", gone.Title);
        Assert.True(gone.Deleted);
        Assert.DoesNotContain(options, o => o.Id == neverSent);
    }

    [Fact]
    public async Task List_IsNewestFirst_AndPaged()
    {
        // Far-future timestamps so this test's sends sort above whatever else is in the shared DB.
        var baseline = DateTime.UtcNow.AddYears(5);
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await SeedSendAsync(
                baseline.AddHours(i), $"Send {i}", [new SeededRow("Sent")], completedAtUtc: baseline.AddHours(i)));
        }
        await using var ctx = fixture.CreateContext();

        var page2 = await Sut(ctx).ListAsync(page: 2, pageSize: 2);

        var thisTestsSends = page2.Sends.Where(s => ids.Contains(s.Id)).ToList();
        // Page 2 of everything (this test's 5 newest plus whatever else exists) still orders newest
        // first within what it returns.
        Assert.True(page2.Total >= 5);
        if (thisTestsSends.Count >= 2)
        {
            Assert.True(thisTestsSends[0].QueuedAtUtc >= thisTestsSends[1].QueuedAtUtc);
        }
    }

    [Fact]
    public async Task List_CountsEachSendsRecipientsByState()
    {
        var sendId = await SeedSendAsync(DateTime.UtcNow.AddYears(5), "Mixed", [
            new SeededRow("Pending"), new SeededRow("Pending"),
            new SeededRow("Sending"),
            new SeededRow("Sent"), new SeededRow("Sent"), new SeededRow("Sent"),
            new SeededRow("Failed"),
            new SeededRow("Skipped"), new SeededRow("Skipped")
        ]);
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(sendId);

        Assert.NotNull(summary);
        Assert.Equal(2, summary!.Counts.Waiting);
        Assert.Equal(1, summary.Counts.InFlight);
        Assert.Equal(3, summary.Counts.Sent);
        Assert.Equal(1, summary.Counts.Failed);
        Assert.Equal(2, summary.Counts.Skipped);
    }

    [Fact]
    public async Task Progress_AgreesWithTheStatsPagesOwnDerivation_ForTheSameSend()
    {
        // The send history and the stats page's recent-sends row each compute their own Waiting,
        // InFlight and Processed counts from independent queries before handing them to the same
        // NotificationSendProgresses.Derive — nothing stops the two counting paths drifting apart
        // for a status or SkipReason one of them starts (or stops) treating specially. This proves
        // they still agree for one send carrying every state Derive's inputs distinguish.
        var baseline = DateTime.UtcNow.AddYears(5);
        var sendId = await SeedSendAsync(baseline, "Cross-screen agreement", [
            new SeededRow("Pending"), new SeededRow("Pending"),
            new SeededRow("Sending"),
            new SeededRow("Sent"), new SeededRow("Sent"), new SeededRow("Sent"),
            new SeededRow("Failed"),
            new SeededRow("Skipped"), new SeededRow("Skipped"),
            new SeededRow("Skipped", SkipReason: "DuplicateAddress")
        ]);

        await using var ctx = fixture.CreateContext();
        var summary = await Sut(ctx).GetAsync(sendId);
        Assert.NotNull(summary);

        var statsRows = await new NotificationStatsService(ctx).GetRecentSendsAsync(
            NotificationStatsWindow.Resolve("90d", null, null, baseline.AddDays(1)), limit: 50);
        var statsRow = Assert.Single(statsRows, r => r.SendId == sendId);

        var statsProgress = NotificationSendProgresses.Derive(
            statsRow.Cancelled ? DateTime.UtcNow : null, statsRow.Pending, statsRow.InFlight,
            statsRow.Delivery.Attempted + statsRow.Skipped);

        Assert.Equal(NotificationSendProgress.Sending, summary!.Progress);
        Assert.Equal(summary.Progress, statsProgress);
        Assert.Equal(summary.Counts.Waiting, statsRow.Pending);
        Assert.Equal(summary.Counts.InFlight, statsRow.InFlight);
        Assert.Equal(summary.Counts.Processed, statsRow.Delivery.Attempted + statsRow.Skipped);
    }

    [Fact]
    public async Task List_ProcessedExcludesDuplicateAddressRows()
    {
        // A duplicate-address row is recorded so the audit shows the address was seen, but it was
        // never a candidate to send — it must not count as "processed" or as one of the recipients
        // still waiting on the progress line.
        var sendId = await SeedSendAsync(DateTime.UtcNow.AddYears(5), "Duplicates", [
            new SeededRow("Sent"),
            new SeededRow("Skipped", SkipReason: "DuplicateAddress"),
            new SeededRow("Skipped", SkipReason: "DuplicateAddress"),
            new SeededRow("Pending"), new SeededRow("Pending")
        ]);
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(sendId);

        Assert.Equal(2, summary!.Counts.Duplicates);
        Assert.Equal(0, summary.Counts.Skipped);
        Assert.Equal(1, summary.Counts.Processed);
    }

    [Fact]
    public async Task Counts_HeldForDigest_IsNotCountedAsNotSent_AndHasItsOwnCount()
    {
        var sendId = await SeedSendAsync(DateTime.UtcNow.AddYears(5), "Held", [
            new SeededRow("Sent"),
            new SeededRow("Skipped", SkipReason: "Suppressed"),
            new SeededRow("Skipped", SkipReason: NotificationRecipientStates.HeldForDigest),
            new SeededRow("Skipped", SkipReason: NotificationRecipientStates.HeldForDigest),
            new SeededRow("Skipped", SkipReason: NotificationRecipientStates.HeldForDigest)
        ]);
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(sendId);

        Assert.Equal(3, summary!.Counts.Held);
        Assert.Equal(1, summary.Counts.Skipped);
        Assert.Equal(0, summary.Counts.Duplicates);
        Assert.Equal(2, summary.Counts.Processed);
        Assert.Equal(NotificationSendProgress.Finished, summary.Progress);
    }

    [Fact]
    public async Task Header_DigestSend_HasNoPage_AndShowsTheKind()
    {
        var sendId = await SeedSendAsync(DateTime.UtcNow.AddYears(5), "Your daily summary", [new SeededRow("Sent")],
            kind: "DailyDigest", noPage: true);
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(sendId);

        Assert.Equal("DailyDigest", summary!.Kind);
        Assert.Null(summary.PageNodeId);
        Assert.False(summary.PageDeleted);
        Assert.Null(summary.MailingListName);
    }

    [Fact]
    public async Task List_PageFilter_ExcludesDigestSends_AndStillListsThemUnfiltered()
    {
        var baseline = DateTime.UtcNow.AddYears(5);
        var digestId = await SeedSendAsync(baseline, "Digest", [new SeededRow("Sent")], kind: "WeeklyDigest", noPage: true);
        var pageSendId = await SeedSendAsync(baseline.AddMinutes(-1), "Page", [new SeededRow("Sent")]);
        await using var ctx = fixture.CreateContext();

        var filtered = await Sut(ctx).ListAsync(1, 50, _pageId);
        var all = await Sut(ctx).ListAsync(1, 50);

        Assert.DoesNotContain(filtered.Sends, s => s.Id == digestId);
        Assert.Contains(filtered.Sends, s => s.Id == pageSendId);
        Assert.Contains(all.Sends, s => s.Id == digestId);
    }

    [Fact]
    public async Task Header_ListWelcome_ShowsTheListName_EvenWhenTheListWasDeleted()
    {
        var listId = Guid.NewGuid();
        await using (var setup = fixture.CreateContext())
        {
            setup.MailingLists.Add(new MailingList
            {
                Id = listId, Key = $"hist-{listId:N}"[..24], Name = "Autumn briefing", IsActive = true,
                CreatedAtUtc = DateTime.UtcNow, DeletedAtUtc = DateTime.UtcNow
            });
            await setup.SaveChangesAsync();
        }
        try
        {
            var sendId = await SeedSendAsync(DateTime.UtcNow.AddYears(5), "Welcome", [new SeededRow("Sent")],
                kind: "ListWelcome", noPage: true, mailingListId: listId);
            await using var ctx = fixture.CreateContext();

            var summary = await Sut(ctx).GetAsync(sendId);

            Assert.Equal("Autumn briefing", summary!.MailingListName);
            Assert.Equal(listId, summary.MailingListId);
        }
        finally
        {
            await using var cleanup = fixture.CreateContext();
            await cleanup.NotificationSendRecipients.Where(r => _sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
            await cleanup.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
            await cleanup.MailingLists.IgnoreQueryFilters().Where(l => l.Id == listId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task List_DeliveryUsesTheSharedClassifier()
    {
        var sendId = await SeedSendAsync(DateTime.UtcNow.AddYears(5), "Delivery", [
            new SeededRow("Sent", DeliveryStatus: NotifyDeliveryStatus.Delivered),
            new SeededRow("Sent", DeliveryStatus: NotifyDeliveryStatus.Delivered),
            new SeededRow("Sent", DeliveryStatus: NotifyDeliveryStatus.PermanentFailure),
            new SeededRow("Sent", DeliveryStatus: null),
            new SeededRow("Failed", DeliveryStatus: null)
        ]);
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(sendId);

        var expected = DeliveryBreakdown.From([
            (DeliveryOutcomes.Classify("Sent", NotifyDeliveryStatus.Delivered), 2),
            (DeliveryOutcomes.Classify("Sent", NotifyDeliveryStatus.PermanentFailure), 1),
            (DeliveryOutcomes.Classify("Sent", null), 1),
            (DeliveryOutcomes.Classify("Failed", null), 1)
        ]);
        Assert.Equal(expected, summary!.Counts.Delivery);
    }

    [Fact]
    public async Task List_ResolvesTheTemplateNameAndVersion()
    {
        var templateId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await using (var ctx = fixture.CreateContext())
        {
            ctx.EmailTemplates.Add(new EmailTemplate
            {
                Id = templateId, Key = $"history-test-{templateId:N}"[..30], Name = "Page changed",
                CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
            });
            ctx.EmailTemplateVersions.Add(new EmailTemplateVersion
            {
                Id = versionId, EmailTemplateId = templateId, VersionId = 3, PublishFromUtc = DateTime.UtcNow.AddMinutes(-1),
                Subject = "s", Body = "b", CreatedAtUtc = DateTime.UtcNow, CreatedBy = "admin"
            });
            await ctx.SaveChangesAsync();
        }
        var sendId = await SeedSendAsync(
            DateTime.UtcNow.AddYears(5), "Templated", [new SeededRow("Sent")], templateVersionId: versionId);

        try
        {
            await using var ctx = fixture.CreateContext();
            var summary = await Sut(ctx).GetAsync(sendId);

            Assert.Equal("Page changed", summary!.TemplateName);
            Assert.Equal(3, summary.TemplateVersion);
            // The drill-in links /admin/notifications/templates/{TemplateId} — that route is keyed
            // on the template, not on the version the send actually rendered from.
            Assert.Equal(templateId, summary.TemplateId);
        }
        finally
        {
            await using var cleanup = fixture.CreateContext();
            await cleanup.EmailTemplateVersions.Where(v => v.Id == versionId).ExecuteDeleteAsync();
            await cleanup.EmailTemplates.Where(t => t.Id == templateId).ExecuteDeleteAsync();
        }
    }

    // A Pending row that holds a Notify reference may already be at Notify, so it counts as in
    // flight, not as waiting. The stop does not promise to prevent it.
    [Fact]
    public async Task List_APendingRowWithAReference_CountsAsInFlight_NotWaiting()
    {
        var sendId = await SeedSendAsync(DateTime.UtcNow.AddYears(5), "Uncertain",
            [new SeededRow("Pending"), new SeededRow("Pending")]);
        await using var ctx = fixture.CreateContext();
        var first = await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .OrderBy(r => r.Id).Select(r => r.Id).FirstAsync();
        await ctx.NotificationSendRecipients.Where(r => r.Id == first)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.UnconfirmedClientReference, sendId.ToString()));

        var summary = await Sut(ctx).GetAsync(sendId);

        Assert.NotNull(summary);
        Assert.Equal(1, summary!.Counts.Waiting);
        Assert.Equal(1, summary.Counts.InFlight);
    }

    [Fact]
    public async Task Get_UnknownSend_IsNull()
    {
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).GetAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Recipients_NeverCarryAFullAddress()
    {
        var sendId = await SeedSendAsync(DateTime.UtcNow.AddYears(5), "Masked", [new SeededRow("Sent")]);
        await using var ctx = fixture.CreateContext();
        var addresses = await ctx.NotificationSendRecipients
            .Where(r => r.NotificationSendId == sendId && r.Subscriber != null)
            .Select(r => r.Subscriber!.EmailNormalised).ToListAsync();

        var page = await Sut(ctx).GetRecipientsAsync(sendId, RecipientStateFilter.All, 1, 50);

        var json = System.Text.Json.JsonSerializer.Serialize(page);
        foreach (var address in addresses)
        {
            Assert.DoesNotContain(address, json);
        }
        Assert.All(page.Rows, r => Assert.Equal(RecipientMask.Mask(addresses.Single()), r.MaskedEmail));
    }

    // A subscriber who moved address after a send still shows the address that send went to.
    [Fact]
    public async Task Recipients_ShowTheAddressTheEmailWentTo_NotTheCurrentOne()
    {
        var sendId = await SeedSendAsync(DateTime.UtcNow.AddYears(5), "Moved", [new SeededRow("Sent")]);
        var oldAddress = $"old-{Guid.NewGuid():N}@school.test";
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.SentToEmail, oldAddress));

        var page = await Sut(ctx).GetRecipientsAsync(sendId, RecipientStateFilter.All, 1, 50);

        Assert.Equal(RecipientMask.Mask(oldAddress), Assert.Single(page.Rows).MaskedEmail);
    }

    [Fact]
    public async Task Recipients_WithNoSubscriber_ReadAsAddressErased()
    {
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        await using (var ctx = fixture.CreateContext())
        {
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Erased recipient",
                CreatedAtUtc = DateTime.UtcNow.AddYears(5), RecipientCount = 1
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = null,
                Status = "Skipped", SkipReason = "Erased", CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using var readCtx = fixture.CreateContext();
        var page = await Sut(readCtx).GetRecipientsAsync(sendId, RecipientStateFilter.All, 1, 50);

        var row = Assert.Single(page.Rows);
        Assert.Equal("Address erased", row.MaskedEmail);
    }

    [Fact]
    public async Task Recipients_ErrorTextHasAddressesMasked()
    {
        var email = $"{Guid.NewGuid():N}@school.test";
        var subscriberId = Guid.NewGuid();
        _subscriberIds.Add(subscriberId);
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        await using (var ctx = fixture.CreateContext())
        {
            ctx.Subscribers.Add(new Subscriber
            {
                Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = email,
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.NotificationSends.Add(new NotificationSend
            {
                Id = sendId, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Error text",
                CreatedAtUtc = DateTime.UtcNow.AddYears(5), RecipientCount = 1
            });
            ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
            {
                Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId,
                Status = "Failed", Attempts = 1, CreatedAtUtc = DateTime.UtcNow,
                LastError = $"Notify rejected {email}: invalid"
            });
            await ctx.SaveChangesAsync();
        }
        await using var ctx2 = fixture.CreateContext();

        var page = await Sut(ctx2).GetRecipientsAsync(sendId, RecipientStateFilter.All, 1, 50);

        var row = Assert.Single(page.Rows);
        Assert.DoesNotContain(email, row.LastError);
        Assert.Contains(RecipientMask.Mask(email), row.LastError!);
    }

    [Theory]
    [InlineData(RecipientStateFilter.Failed, 1)]
    [InlineData(RecipientStateFilter.NotSent, 1)]
    [InlineData(RecipientStateFilter.Waiting, 2)]
    [InlineData(RecipientStateFilter.Sent, 1)]
    [InlineData(RecipientStateFilter.All, 5)]
    public async Task Recipients_FilterByState(RecipientStateFilter filter, int expectedCount)
    {
        var sendId = await SeedSendAsync(DateTime.UtcNow.AddYears(5), "Filtered", [
            new SeededRow("Failed"), new SeededRow("Skipped", SkipReason: "Suppressed"),
            new SeededRow("Pending"), new SeededRow("Sending"), new SeededRow("Sent")
        ]);
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).GetRecipientsAsync(sendId, filter, 1, 50);

        Assert.Equal(expectedCount, page.Total);
        Assert.Equal(expectedCount, page.Rows.Count);
    }

    [Fact]
    public async Task Recipients_OnlyAttemptedRowsCarryADeliveryOutcome()
    {
        var sendId = await SeedSendAsync(DateTime.UtcNow.AddYears(5), "Attempted", [
            new SeededRow("Pending"), new SeededRow("Sending"), new SeededRow("Skipped"),
            new SeededRow("Sent", DeliveryStatus: NotifyDeliveryStatus.Delivered), new SeededRow("Failed")
        ]);
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).GetRecipientsAsync(sendId, RecipientStateFilter.All, 1, 50);

        Assert.Equal(3, page.Rows.Count(r => r.Delivery is null));
        Assert.Equal(2, page.Rows.Count(r => r.Delivery is not null));
    }
}
