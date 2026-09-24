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
            ["Notify:LinkBaseUrl"] = "https://cpd.example.gov.uk/",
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

    // A blank value is one problem ("it's required"), not two: the [Required] annotation and
    // the Guid-format check used to both fire for the same blank string, reporting the same
    // setting wrong twice in one exception.
    [Fact]
    public void RealPath_MissingGenericEmailTemplateId_ReportsExactlyOneFailure()
    {
        var provider = Build(RealPathConfig(new Dictionary<string, string?>
        {
            ["Notify:GenericEmailTemplateId"] = null
        }));

        var ex = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<NotifySettings>>().Value);

        Assert.Single(ex.Failures, f => f.Contains("GenericEmailTemplateId"));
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
    public void RealPath_MissingLinkBaseUrl_FailsValidation()
    {
        // Every deployed environment sets this. With no base a link degrades to a root-relative
        // path — dead in an email — so a real environment missing it is a misconfiguration worth
        // stopping the app for, the same way a missing template id is.
        var provider = Build(RealPathConfig(new Dictionary<string, string?>
        {
            ["Notify:LinkBaseUrl"] = null
        }));

        var ex = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<NotifySettings>>().Value);

        Assert.Contains("LinkBaseUrl", ex.Message);
    }

    [Fact]
    public void RealPath_NonAbsoluteLinkBaseUrl_FailsValidation()
    {
        var provider = Build(RealPathConfig(new Dictionary<string, string?>
        {
            ["Notify:LinkBaseUrl"] = "/not-absolute"
        }));

        var ex = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<NotifySettings>>().Value);

        Assert.Contains("LinkBaseUrl", ex.Message);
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

        // Resolvable on every .NET version this project targets. Asserted rather than
        // silently falling back to a different proof, so a future runtime change that removes
        // it is a visible test failure instead of this test quietly exercising a different
        // code path than the one its name describes.
        Assert.NotNull(validator);
        Assert.Throws<OptionsValidationException>(() => validator.Validate());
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
