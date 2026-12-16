using DfE.CheckPerformanceData.Application.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.UnitTests.Logging;

public sealed class AppLogSinkOptionsTests
{
    private static DatabaseLogger LoggerFor(AppLogSinkOptions options, out AppLogChannel channel)
    {
        channel = new AppLogChannel(options);
        return new DatabaseLogger("Some.Category", channel, options, new NullLogRequestContext());
    }

    private static int Written(AppLogChannel channel)
    {
        var count = 0;
        while (channel.Channel.Reader.TryRead(out _)) count++;
        return count;
    }

    [Fact]
    public void MinLevel_DefaultsToWarning()
    {
        Assert.Equal(LogLevel.Warning, new AppLogSinkOptions().MinLevel);
    }

    [Fact]
    public void DefaultOptions_DropInformationAndKeepWarningAndAbove()
    {
        var logger = LoggerFor(new AppLogSinkOptions(), out var channel);

        logger.Log(LogLevel.Information, new EventId(0), "info", null, (s, _) => s);
        logger.Log(LogLevel.Warning, new EventId(0), "warn", null, (s, _) => s);
        logger.Log(LogLevel.Error, new EventId(0), "error", null, (s, _) => s);

        Assert.Equal(2, Written(channel));
    }

    [Fact]
    public void ConfiguredMinLevel_CanLowerTheDefault()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{AppLogSinkOptions.SectionName}:MinLevel"] = "Information",
            })
            .Build();
        var options = new AppLogSinkOptions();
        configuration.GetSection(AppLogSinkOptions.SectionName).Bind(options);
        var logger = LoggerFor(options, out var channel);

        logger.Log(LogLevel.Information, new EventId(0), "info", null, (s, _) => s);

        Assert.Equal(1, Written(channel));
    }
}
