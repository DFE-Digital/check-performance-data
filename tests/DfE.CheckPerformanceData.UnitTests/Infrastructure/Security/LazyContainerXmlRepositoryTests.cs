using System.Xml.Linq;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using DfE.CheckPerformanceData.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection.Repositories;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Infrastructure.Security;

// LazyContainerXmlRepository defers the container create to first use; these tests pin the two
// failure modes a create-on-first-use design has to get right: a transient failure must not
// permanently disable the container for the rest of the process, and a second caller racing the
// first must never reach the inner repository before the container actually exists.
public sealed class LazyContainerXmlRepositoryTests
{
    private static Response<BlobContainerInfo> FakeSuccess() => Substitute.For<Response<BlobContainerInfo>>();

    [Fact]
    public void StoreElement_WhenTheFirstContainerCreateFails_RetriesOnTheNextCall()
    {
        var container = Substitute.For<BlobContainerClient>();
        var attempts = 0;
        container.CreateIfNotExists().Returns(_ =>
        {
            attempts++;
            if (attempts == 1) throw new RequestFailedException("storage account unreachable");
            return FakeSuccess();
        });
        var inner = Substitute.For<IXmlRepository>();
        var sut = new LazyContainerXmlRepository(container, inner);

        Assert.Throws<RequestFailedException>(() => sut.StoreElement(new XElement("a"), "first"));
        sut.StoreElement(new XElement("a"), "second");

        Assert.Equal(2, attempts);
        inner.Received(1).StoreElement(Arg.Any<XElement>(), "second");
    }

    [Fact]
    public async Task StoreElement_ASecondCallerRacingTheFirst_WaitsForTheContainerRatherThanSkippingAhead()
    {
        var container = Substitute.For<BlobContainerClient>();
        var firstCallStarted = new ManualResetEventSlim(false);
        var releaseFirstCall = new ManualResetEventSlim(false);
        container.CreateIfNotExists().Returns(_ =>
        {
            firstCallStarted.Set();
            Assert.True(releaseFirstCall.Wait(TimeSpan.FromSeconds(5)), "the create call was never released");
            return FakeSuccess();
        });
        var inner = Substitute.For<IXmlRepository>();
        var sut = new LazyContainerXmlRepository(container, inner);

        var firstCall = Task.Run(() => sut.StoreElement(new XElement("a"), "first"));
        Assert.True(firstCallStarted.Wait(TimeSpan.FromSeconds(5)), "the first call never reached CreateIfNotExists");

        var secondCall = Task.Run(() => sut.StoreElement(new XElement("a"), "second"));

        // The second call must still be blocked behind the first's in-flight create — it must
        // not have reached the inner repository yet.
        Thread.Sleep(TimeSpan.FromMilliseconds(300));
        inner.DidNotReceive().StoreElement(Arg.Any<XElement>(), "second");

        releaseFirstCall.Set();
        await Task.WhenAll(firstCall, secondCall);

        inner.Received(1).StoreElement(Arg.Any<XElement>(), "first");
        inner.Received(1).StoreElement(Arg.Any<XElement>(), "second");
        container.Received(1).CreateIfNotExists();
    }

    [Fact]
    public void GetAllElements_CreatesTheContainerFirst_ThenReturnsWhatTheInnerRepositoryHolds()
    {
        var container = Substitute.For<BlobContainerClient>();
        container.CreateIfNotExists().Returns(_ => FakeSuccess());
        var keys = new List<XElement> { new("key1"), new("key2") };
        var inner = Substitute.For<IXmlRepository>();
        inner.GetAllElements().Returns(keys);
        var sut = new LazyContainerXmlRepository(container, inner);

        var result = sut.GetAllElements();

        Assert.Same(keys, result);
        Received.InOrder(() =>
        {
            container.CreateIfNotExists();
            inner.GetAllElements();
        });
    }

    [Fact]
    public void GetAllElements_WhenTheContainerCreateFails_NeverReadsTheInnerRepository_AndRetriesNextTime()
    {
        var container = Substitute.For<BlobContainerClient>();
        var attempts = 0;
        container.CreateIfNotExists().Returns(_ =>
        {
            if (++attempts == 1) throw new RequestFailedException("storage account unreachable");
            return FakeSuccess();
        });
        var inner = Substitute.For<IXmlRepository>();
        inner.GetAllElements().Returns([new XElement("key")]);
        var sut = new LazyContainerXmlRepository(container, inner);

        Assert.Throws<RequestFailedException>(() => sut.GetAllElements());
        inner.DidNotReceive().GetAllElements();

        Assert.Single(sut.GetAllElements());
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void GetAllElements_CreatesTheContainerOnlyOnce()
    {
        var container = Substitute.For<BlobContainerClient>();
        container.CreateIfNotExists().Returns(_ => FakeSuccess());
        var inner = Substitute.For<IXmlRepository>();
        inner.GetAllElements().Returns([]);
        var sut = new LazyContainerXmlRepository(container, inner);

        sut.GetAllElements();
        sut.GetAllElements();

        container.Received(1).CreateIfNotExists();
    }
}
