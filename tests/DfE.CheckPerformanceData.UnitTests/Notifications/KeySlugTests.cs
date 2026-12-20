using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.UnitTests.Notifications;

public sealed class KeySlugTests
{
    [Theory]
    [InlineData("Page changed", "page-changed")]
    [InlineData("  Spring & Summer!  ", "spring-summer")]
    [InlineData("UPPER_case 123", "upper-case-123")]
    public void From_LowersAndJoinsWordsWithHyphens(string name, string expected) =>
        Assert.Equal(expected, KeySlug.From(name, "fallback"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("!!!")]
    public void From_UsesTheFallback_WhenNothingUsableIsLeft(string? name) =>
        Assert.Equal("template", KeySlug.From(name, "template"));

    [Fact]
    public void From_CutsALongNameAt60Characters_WithoutATrailingHyphen()
    {
        var slug = KeySlug.From(new string('a', 59) + " bbb", "x");

        Assert.Equal(new string('a', 59), slug);
    }

    [Fact]
    public async Task UniqueAsync_ReturnsTheSlugWhenFree()
    {
        Assert.Equal("a", await KeySlug.UniqueAsync("a", _ => Task.FromResult(false)));
    }

    [Fact]
    public async Task UniqueAsync_AddsTheNextNumberWhileTheKeyIsTaken()
    {
        var taken = new HashSet<string> { "a", "a-2" };

        Assert.Equal("a-3", await KeySlug.UniqueAsync("a", k => Task.FromResult(taken.Contains(k))));
    }
}
