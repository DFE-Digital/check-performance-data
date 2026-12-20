using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

/// <summary>
/// A typed name goes into the greeting of a welcome email. A mail client can turn a name that
/// looks like a domain into a link, so a full stop followed directly by two or more letters is
/// refused. Initials and abbreviations stay valid.
/// </summary>
public sealed class SubscriberNameDomainLikeTests
{
    [Theory]
    [InlineData("www.evil.example")]
    [InlineData("evil.example")]
    [InlineData("Sam.Taylor")]
    [InlineData("go.ÉCOLE")]
    public void ANameThatLooksLikeADomain_IsRefused(string name)
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, name, null);

        Assert.False(result.IsValid);
        var error = Assert.Single(result.Errors);
        Assert.Equal("FirstName", error.Field);
        Assert.Equal("First name must not look like a web address", error.Message);
    }

    [Fact]
    public void ALastNameThatLooksLikeADomain_IsRefusedOnTheLastName()
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, "Sam", "evil.example");

        var error = Assert.Single(result.Errors);
        Assert.Equal("LastName", error.Field);
        Assert.Equal("Last name must not look like a web address", error.Message);
    }

    [Theory]
    [InlineData("St. John")]
    [InlineData("J.R.")]
    [InlineData("J. R. R.")]
    [InlineData("Mary-Jane.")]
    public void InitialsAndAbbreviations_AreAccepted(string name)
    {
        Assert.True(SubscriberNameRules.Validate(NameCollection.Optional, name, null).IsValid);
    }

    [Fact]
    public void ASignedInJoin_DropsANameThatLooksLikeADomain()
    {
        var names = SubscriberNameRules.ForSignedInJoin(NameCollection.Optional, "evil.example", "Taylor");

        Assert.Equal(new SubscriberNames(null, "Taylor"), names);
    }
}
