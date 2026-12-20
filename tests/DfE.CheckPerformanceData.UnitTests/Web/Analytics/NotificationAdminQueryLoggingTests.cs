using DfE.CheckPerformanceData.Web.Analytics;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Analytics;

// The notification admin searches (subscribers, email log, page followers, mailing lists and the
// list export) send a typed email address in the query string of a GET. These tests pin the two
// places that keep it out of the logs and analytics.
public sealed class NotificationAdminQueryLoggingTests
{
    private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static string SrcRoot =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", "..", "src"));

    [Theory]
    [InlineData("/admin/notifications/subscribers")]
    [InlineData("/admin/notifications/email-log")]
    [InlineData("/admin/notifications/pages/3f2b6a1e-0000-4000-8000-000000000001")]
    [InlineData("/admin/notifications/lists/news")]
    [InlineData("/admin/notifications/lists/news/export.csv")]
    public void EverySearchPage_HasItsWholeQueryMasked_WhateverTheParameterIsCalled(string path)
    {
        Assert.True(QueryRedaction.IsFullyRedactedPath(path));
        Assert.Equal(
            "q=%5Bredacted%5D&filter=%5Bredacted%5D&page=%5Bredacted%5D",
            QueryRedaction.Redact("q=a%40b.test&filter=x%40y.test&page=2", maskAll: true));
    }

    [Theory]
    [InlineData("DfE.CheckPerformanceData.Web", "appsettings.json")]
    [InlineData("DfE.CheckPerformanceData.RulesEngineWorker", "appsettings.json")]
    public void ConfiguredLogLevels_KeepTheFrameworkRequestLinesOutOfTheLog(string project, string file)
    {
        // Microsoft.AspNetCore.Hosting.Diagnostics writes "Request starting ... ?q=<address>" at
        // Information. The Microsoft override must stop it.
        var config = new ConfigurationBuilder().AddJsonFile(Path.Combine(SrcRoot, project, file)).Build();

        Assert.Equal("Warning", config["Serilog:MinimumLevel:Override:Microsoft"]);
        Assert.Null(config["Serilog:MinimumLevel:Override:Microsoft.AspNetCore.Hosting.Diagnostics"]);
    }
}
