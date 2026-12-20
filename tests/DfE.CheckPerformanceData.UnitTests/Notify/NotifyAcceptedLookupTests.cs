using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

public sealed class NotifyAcceptedLookupTests
{
    private const string Reference = "3f2b8c1e-0000-4000-8000-000000000001";
    private const string Address = "head@school.test";

    private readonly INotifyRuntime _runtime = Substitute.For<INotifyRuntime>();
    private readonly INotifyDeliveryStatusClient _status = Substitute.For<INotifyDeliveryStatusClient>();

    public NotifyAcceptedLookupTests()
    {
        _runtime.GetChannelAsync(NotifyChannelPurpose.Status, Arg.Any<CancellationToken>())
            .Returns(new NotifyChannel(
                Substitute.For<INotifyEmailClient>(), _status, IsMocked: false, MockReason: null,
                TemplateId: null, ReplyToId: null));
    }

    private NotifyAcceptedLookup Sut() => new(_runtime);

    private static NotifyMessageStatus Message(string id, string status, string? address) =>
        new(id, status, null, address);

    private void Pages(params NotifyStatusPage[] pages)
    {
        string? cursor = null;
        foreach (var page in pages)
        {
            var from = cursor;
            _status.GetEmailStatusesByReferenceAsync(Reference, from, Arg.Any<CancellationToken>()).Returns(page);
            cursor = page.Messages.Count > 0 ? page.Messages[^1].Id : cursor;
        }
    }

    [Fact]
    public async Task FindsTheAddressOnALaterPage_IgnoringCase()
    {
        Pages(
            new NotifyStatusPage([Message("m-1", "delivered", "other@school.test")], HasMore: true),
            new NotifyStatusPage([Message("m-2", "sending", "Head@School.test")], HasMore: false));

        var found = await Sut().FindAcceptedAsync(Reference, Address);

        Assert.Equal(new NotifyAcceptedMessage("m-2", "sending"), found);
    }

    [Fact]
    public async Task ReturnsNull_WhenTheWholeReferenceHasNoEmailForTheAddress()
    {
        Pages(
            new NotifyStatusPage([Message("m-1", "delivered", "other@school.test")], HasMore: true),
            new NotifyStatusPage([Message("m-2", "delivered", "third@school.test")], HasMore: false));

        Assert.Null(await Sut().FindAcceptedAsync(Reference, Address));
        await _status.Received(2).GetEmailStatusesByReferenceAsync(
            Reference, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReturnsNull_WhenNotifyHasNothingForTheReference()
    {
        Pages(new NotifyStatusPage([], HasMore: false));

        Assert.Null(await Sut().FindAcceptedAsync(Reference, Address));
    }

    // Notify did not send a message with a technical failure. An earlier attempt can leave one.
    [Fact]
    public async Task ATechnicalFailureForTheAddress_DoesNotCount()
    {
        Pages(new NotifyStatusPage(
            [Message("m-1", NotifyDeliveryStatus.TechnicalFailure, Address)], HasMore: false));

        Assert.Null(await Sut().FindAcceptedAsync(Reference, Address));
    }

    [Fact]
    public async Task APermanentFailureForTheAddress_Counts()
    {
        Pages(new NotifyStatusPage([Message("m-1", "permanent-failure", Address)], HasMore: false));

        Assert.Equal("m-1", (await Sut().FindAcceptedAsync(Reference, Address))?.Id);
    }

    [Fact]
    public async Task AMessageWithNoAddress_DoesNotCount()
    {
        Pages(new NotifyStatusPage([Message("m-1", "delivered", null)], HasMore: false));

        Assert.Null(await Sut().FindAcceptedAsync(Reference, Address));
    }

    [Fact]
    public async Task NoStatusClient_Throws()
    {
        _runtime.GetChannelAsync(NotifyChannelPurpose.Status, Arg.Any<CancellationToken>())
            .Returns(new NotifyChannel(
                Substitute.For<INotifyEmailClient>(), null, IsMocked: false, MockReason: null,
                TemplateId: null, ReplyToId: null));

        await Assert.ThrowsAsync<NotifyStatusUnavailableException>(
            () => Sut().FindAcceptedAsync(Reference, Address));
    }

    [Fact]
    public async Task ANotifyFailure_Throws()
    {
        _status.GetEmailStatusesByReferenceAsync(Reference, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("503"));

        await Assert.ThrowsAsync<HttpRequestException>(() => Sut().FindAcceptedAsync(Reference, Address));
    }

    // A failure part-way through means the rest of the reference was not read, so "not found" is
    // not known.
    // A refused key is not an outage: the caller holds the outbox rather than waiting on it.
    [Theory]
    [InlineData("Status code 403. AuthError: Invalid token")]
    [InlineData("Status code 403. AuthError: Error: Your system clock must be accurate to within 30 seconds")]
    public async Task ARefusedKey_ThrowsKeyRejected(string message)
    {
        _status.GetEmailStatusesByReferenceAsync(Reference, null, Arg.Any<CancellationToken>())
            .ThrowsAsync(new global::Notify.Exceptions.NotifyClientException(message));

        await Assert.ThrowsAsync<NotifyKeyRejectedException>(() => Sut().FindAcceptedAsync(Reference, Address));
    }

    [Fact]
    public async Task AnAuthFailure_ThrowsKeyRejected()
    {
        _status.GetEmailStatusesByReferenceAsync(Reference, null, Arg.Any<CancellationToken>())
            .ThrowsAsync(new AggregateException(new global::Notify.Exceptions.NotifyAuthException("Invalid secret")));

        await Assert.ThrowsAsync<NotifyKeyRejectedException>(() => Sut().FindAcceptedAsync(Reference, Address));
    }

    [Theory]
    [InlineData("Status code 500. Exception: internal error")]
    [InlineData("Status code 429. RateLimitError: Exceeded rate limit")]
    [InlineData("Status code 400. ValidationError: bad")]
    public async Task AnotherNotifyError_IsNotKeyRejected(string message)
    {
        _status.GetEmailStatusesByReferenceAsync(Reference, null, Arg.Any<CancellationToken>())
            .ThrowsAsync(new global::Notify.Exceptions.NotifyClientException(message));

        await Assert.ThrowsAsync<global::Notify.Exceptions.NotifyClientException>(
            () => Sut().FindAcceptedAsync(Reference, Address));
    }

    [Fact]
    public async Task ANotifyFailureOnALaterPage_Throws()
    {
        _status.GetEmailStatusesByReferenceAsync(Reference, null, Arg.Any<CancellationToken>())
            .Returns(new NotifyStatusPage([Message("m-1", "delivered", "other@school.test")], HasMore: true));
        _status.GetEmailStatusesByReferenceAsync(Reference, "m-1", Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException());

        await Assert.ThrowsAsync<TimeoutException>(() => Sut().FindAcceptedAsync(Reference, Address));
    }

    [Fact]
    public async Task ACursorThatDoesNotMove_Throws()
    {
        _status.GetEmailStatusesByReferenceAsync(Reference, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifyStatusPage([Message("m-1", "delivered", "other@school.test")], HasMore: true));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Sut().FindAcceptedAsync(Reference, Address));
        // It stops at the repeated page, not after reading up to the page ceiling.
        await _status.Received(2).GetEmailStatusesByReferenceAsync(
            Reference, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MorePagesThanTheCeiling_Throws()
    {
        var page = 0;
        _status.GetEmailStatusesByReferenceAsync(Reference, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => new NotifyStatusPage(
                [Message($"m-{++page}", "delivered", "other@school.test")], HasMore: true));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Sut().FindAcceptedAsync(Reference, Address));
        await _status.Received(NotifyAcceptedLookup.MaxPages).GetEmailStatusesByReferenceAsync(
            Reference, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ACancellationBetweenPages_StopsTheScan()
    {
        using var cts = new CancellationTokenSource();
        _status.GetEmailStatusesByReferenceAsync(Reference, null, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cts.Cancel();
                return new NotifyStatusPage([Message("m-1", "delivered", "other@school.test")], HasMore: true);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Sut().FindAcceptedAsync(Reference, Address, cts.Token));
        await _status.Received(1).GetEmailStatusesByReferenceAsync(
            Reference, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // One drain pass can hold several unclear rows from one send. The reference is read once.
    [Fact]
    public async Task TwoAddressesOnTheSameReference_ReadNotifyOnce()
    {
        Pages(new NotifyStatusPage(
            [Message("m-1", "delivered", Address), Message("m-2", "delivered", "other@school.test")],
            HasMore: false));

        var sut = Sut();
        var first = await sut.FindAcceptedAsync(Reference, Address);
        var second = await sut.FindAcceptedAsync(Reference, "other@school.test");

        Assert.Equal("m-1", first?.Id);
        Assert.Equal("m-2", second?.Id);
        await _status.Received(1).GetEmailStatusesByReferenceAsync(
            Reference, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AFailedRead_IsNotRemembered()
    {
        _status.GetEmailStatusesByReferenceAsync(Reference, null, Arg.Any<CancellationToken>())
            .Returns(
                _ => throw new TimeoutException(),
                _ => new NotifyStatusPage([Message("m-1", "delivered", Address)], HasMore: false));

        var sut = Sut();
        await Assert.ThrowsAsync<TimeoutException>(() => sut.FindAcceptedAsync(Reference, Address));

        Assert.Equal("m-1", (await sut.FindAcceptedAsync(Reference, Address))?.Id);
    }

    [Fact]
    public async Task FindsTheAddress_IgnoringSpacesAroundIt()
    {
        Pages(new NotifyStatusPage([Message("m-1", "delivered", "head@school.test ")], HasMore: false));

        var found = await Sut().FindAcceptedAsync(Reference, " Head@School.test");

        Assert.Equal(new NotifyAcceptedMessage("m-1", "delivered"), found);
    }

    // An empty page ends the scan even when Notify says there is more: there is no last id to
    // ask from, so the next request would repeat the first one.
    [Fact]
    public async Task AnEmptyPage_EndsTheScan_EvenWhenNotifySaysThereIsMore()
    {
        Pages(new NotifyStatusPage([], HasMore: true));

        Assert.Null(await Sut().FindAcceptedAsync(Reference, Address));
        await _status.Received(1).GetEmailStatusesByReferenceAsync(
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    private void ChannelIs(bool mocked)
    {
        _runtime.GetChannelAsync(NotifyChannelPurpose.Status, Arg.Any<CancellationToken>())
            .Returns(new NotifyChannel(
                Substitute.For<INotifyEmailClient>(), StatusClient: null, IsMocked: mocked, MockReason: null,
                TemplateId: null, ReplyToId: null));
    }

    // In simulate mode nothing was sent to Notify, so Notify cannot hold an email. "Not found" lets
    // a reclaimed row send as a mocked attempt instead of failing after 72 hours.
    [Fact]
    public async Task AMockedChannel_AnswersNotFound_WithoutAskingNotify()
    {
        ChannelIs(mocked: true);

        Assert.Null(await Sut().FindAcceptedAsync(Reference, Address));
    }
}
