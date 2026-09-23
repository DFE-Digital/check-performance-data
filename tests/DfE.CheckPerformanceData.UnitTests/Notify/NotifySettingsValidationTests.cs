using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Exercises NotifySettings validation exactly as AddNotifyService wires it up, rather than testing
// data annotations in isolation — the real/fake branch and the Guid checks only take effect through
// that registration.
public sealed class NotifySettingsValidationTests
{
    private static readonly string ValidTemplateId = Guid.NewGuid().ToString();

    private static IConfiguration RealPathConfig(IDictionary<string, string?> overrides)
    {
        var values = new Dictionary<string, string?>
        {
            ["Notify:UseFake"] = "false",
            ["Notify:ApiKey"] = "test-key",
            ["Notify:GenericEmailTemplateId"] = ValidTemplateId,
            ["NotifyPollySettings:MaxRetryAttempts"] = "3",
            ["NotifyPollySettings:BaseDelayMilliseconds"] = "1000",
            ["NotifyPollySettings:JitterMilliseconds"] = "500"
        };
        foreach (var kv in overrides) values[kv.Key] = kv.Value;

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static IServiceProvider Build(IConfiguration config)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNotifyService(config);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void RealPath_MissingGenericEmailTemplateId_FailsValidation()
    {
        var provider = Build(RealPathConfig(new Dictionary<string, string?>
        {
            ["Notify:GenericEmailTemplateId"] = null
        }));

        var ex = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<NotifySettings>>().Value);

        Assert.Contains("GenericEmailTemplateId", ex.Message);
    }

    [Fact]
    public void RealPath_NonGuidGenericEmailTemplateId_FailsValidation()
    {
        var provider = Build(RealPathConfig(new Dictionary<string, string?>
        {
            ["Notify:GenericEmailTemplateId"] = "generic template"
        }));

        var ex = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<NotifySettings>>().Value);

        Assert.Contains("GenericEmailTemplateId", ex.Message);
    }

    [Fact]
    public void RealPath_NonGuidReplyToId_FailsValidation()
    {
        var provider = Build(RealPathConfig(new Dictionary<string, string?>
        {
            ["Notify:ReplyToId"] = "not-a-guid"
        }));

        var ex = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<NotifySettings>>().Value);

        Assert.Contains("ReplyToId", ex.Message);
    }

    [Fact]
    public void RealPath_BlankReplyToIdAndServiceLabel_PassValidation()
    {
        var provider = Build(RealPathConfig(new Dictionary<string, string?>
        {
            ["Notify:ReplyToId"] = "",
            ["Notify:ServiceLabel"] = ""
        }));

        var settings = provider.GetRequiredService<IOptions<NotifySettings>>().Value;

        Assert.NotNull(settings);
    }

    [Fact]
    public void RealPath_CompleteSettings_BindTheThreeNewValues()
    {
        var replyToId = Guid.NewGuid().ToString();
        var provider = Build(RealPathConfig(new Dictionary<string, string?>
        {
            ["Notify:ReplyToId"] = replyToId,
            ["Notify:ServiceLabel"] = "Development"
        }));

        var settings = provider.GetRequiredService<IOptions<NotifySettings>>().Value;

        Assert.Equal(ValidTemplateId, settings.GenericEmailTemplateId);
        Assert.Equal(replyToId, settings.ReplyToId);
        Assert.Equal("Development", settings.ServiceLabel);
    }

    [Fact]
    public void RealPath_ValidationRunsAtStartup()
    {
        var provider = Build(RealPathConfig(new Dictionary<string, string?>
        {
            ["Notify:GenericEmailTemplateId"] = null
        }));

        using var scope = provider.CreateScope();
        var validator = scope.ServiceProvider.GetService<IStartupValidator>();

        if (validator is not null)
        {
            Assert.Throws<OptionsValidationException>(() => validator.Validate());
        }
        else
        {
            // .NET version without a resolvable IStartupValidator: fall back to proving the
            // validation is wired to run at host start via a minimal host build.
            var builder = Host.CreateApplicationBuilder();
            builder.Configuration.AddConfiguration(RealPathConfig(new Dictionary<string, string?>
            {
                ["Notify:GenericEmailTemplateId"] = null
            }));
            builder.Services.AddNotifyService(builder.Configuration);

            using var host = builder.Build();
            Assert.Throws<OptionsValidationException>(host.Start);
        }
    }

    [Fact]
    public void FakePath_NoNotifySectionAtAll_BindsWithoutThrowing()
    {
        var values = new Dictionary<string, string?> { ["Notify:UseFake"] = "true" };
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var provider = Build(config);

        var settings = provider.GetRequiredService<IOptions<NotifySettings>>().Value;

        Assert.NotNull(settings);
    }
}
