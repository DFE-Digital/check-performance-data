using System.ComponentModel.DataAnnotations;
using DfE.CheckPerformanceData.Web.Diagnostics;
using Microsoft.Extensions.Configuration;
using Serilog.Events;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Diagnostics;

public sealed class RequestLogOptionsTests
{
    private static RequestLogOptions Bind(Dictionary<string, string?> values)
    {
        var options = new RequestLogOptions();
        new ConfigurationBuilder().AddInMemoryCollection(values).Build()
            .GetSection(RequestLogOptions.SectionName).Bind(options);
        return options;
    }

    [Fact]
    public void Defaults_NameTheHealthCheckAndTheStaticFileFolders()
    {
        var options = new RequestLogOptions();

        Assert.Equal(LogEventLevel.Verbose, options.QuietLevel);
        Assert.Contains(HealthCheckEndpoint.Path, options.QuietPathPrefixes);
        Assert.Contains("/css", options.QuietPathPrefixes);
        Assert.Contains("/js", options.QuietPathPrefixes);
        Assert.Contains("/lib", options.QuietPathPrefixes);
        Assert.Contains("/images", options.QuietPathPrefixes);
        Assert.Contains("/assets", options.QuietPathPrefixes);
        Assert.Contains("/favicon.ico", options.QuietPathPrefixes);
    }

    [Fact]
    public void AConfiguredPrefix_IsAddedToTheDefaultList()
    {
        var options = Bind(new() { ["RequestLog:QuietPathPrefixes:0"] = "/ping" });

        Assert.Contains("/ping", options.QuietPathPrefixes);
        Assert.Contains(HealthCheckEndpoint.Path, options.QuietPathPrefixes);
    }

    [Fact]
    public void AConfiguredQuietLevel_ReplacesTheDefault()
    {
        var options = Bind(new() { ["RequestLog:QuietLevel"] = "Information" });

        Assert.Equal(LogEventLevel.Information, options.QuietLevel);
    }

    [Fact]
    public void DefaultOptions_AreValid()
    {
        var options = new RequestLogOptions();

        Assert.True(Validator.TryValidateObject(options, new ValidationContext(options), null, validateAllProperties: true));
    }

    [Theory]
    [InlineData("css")]
    [InlineData("")]
    [InlineData("  ")]
    public void APrefixWithoutALeadingSlash_IsRefused(string prefix)
    {
        var options = new RequestLogOptions();
        options.QuietPathPrefixes.Add(prefix);

        var results = new List<ValidationResult>();
        var valid = Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);

        Assert.False(valid);
    }
}
