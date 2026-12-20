using System.Net;
using DfE.CheckPerformanceData.Web.Common;

namespace DfE.CheckPerformanceData.Application.UnitTests.Common;

public sealed class ClientNetworkKeyTests
{
    [Fact]
    public void For_WithNoAddress_GivesTheSharedUnknownKey()
    {
        Assert.Equal(ClientNetworkKey.Unknown, ClientNetworkKey.For(null));
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("10.0.0.1", "10.0.0.1")]
    public void For_KeepsAnIpv4AddressAsItIs(string address, string expected)
    {
        Assert.Equal(expected, ClientNetworkKey.For(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("::ffff:203.0.113.7")]
    [InlineData("::FFFF:203.0.113.7")]
    public void For_TreatsAnIpv4MappedAddressAsTheIpv4Address(string mapped)
    {
        Assert.Equal("203.0.113.7", ClientNetworkKey.For(IPAddress.Parse(mapped)));
    }

    [Theory]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd")]
    [InlineData("2001:db8:1:2::1")]
    [InlineData("2001:db8:1:2:ffff:ffff:ffff:ffff")]
    public void For_CutsANativeIpv6AddressToItsSlash64(string address)
    {
        Assert.Equal("2001:db8:1:2::/64", ClientNetworkKey.For(IPAddress.Parse(address)));
    }

    [Fact]
    public void For_GivesTwoIpv6NetworksDifferentKeys()
    {
        Assert.NotEqual(
            ClientNetworkKey.For(IPAddress.Parse("2001:db8:1:2::1")),
            ClientNetworkKey.For(IPAddress.Parse("2001:db8:1:3::1")));
    }

    [Fact]
    public void For_LeavesTheScopeIdOutOfTheKey()
    {
        var scoped = IPAddress.Parse("fe80::1%3");

        Assert.Equal("fe80::/64", ClientNetworkKey.For(scoped));
    }

    [Fact]
    public void For_GivesAnIpv4AddressAndAnIpv6NetworkDifferentKeys()
    {
        Assert.NotEqual(
            ClientNetworkKey.For(IPAddress.Parse("0.0.0.1")),
            ClientNetworkKey.For(IPAddress.Parse("::1")));
    }
}
