using DfE.CheckPerformanceData.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.UnitTests.Infrastructure.Security;

// AddCpdDataProtection is the one place both the Web and the worker host build their Data
// Protection key ring from, so a protector built by one host can always unprotect a payload
// the other host protected. These tests exercise the shared registration in isolation, from
// a plain ServiceCollection, so a future change to it is caught here rather than only by the
// two hosts' own composition tests.
public sealed class DataProtectionRegistrationTests
{
    [Fact]
    public void WithoutStorage_UsesTheSharedApplicationName()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddCpdDataProtection(EmptyConfig());

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<DataProtectionOptions>>().Value;

        Assert.Equal("check-performance-data", options.ApplicationDiscriminator);
    }

    // The storage-backed path (a real container against a real, if fake, storage account) is
    // covered by the integration-test sibling of this class, DataProtectionRegistrationStorageTests,
    // because AddCpdDataProtection creates the blob container synchronously as part of
    // registration and so needs a reachable endpoint to exercise at all.

    [Fact]
    public void PayloadProtectedByOneHost_UnprotectsInTheOther()
    {
        var tempDir = Directory.CreateTempSubdirectory("cpd-dp-test-");
        try
        {
            var oneHost = BuildProviderPersistingTo(tempDir.FullName);
            var otherHost = BuildProviderPersistingTo(tempDir.FullName);

            var protector = oneHost.CreateProtector("DfE.CheckPerformanceData.Tests.RoundTrip");
            var protectedPayload = protector.Protect("shared-key-ring");

            var otherProtector = otherHost.CreateProtector("DfE.CheckPerformanceData.Tests.RoundTrip");
            var result = otherProtector.Unprotect(protectedPayload);

            Assert.Equal("shared-key-ring", result);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    // Each call represents one host's own registration. Every real deployment persists to the
    // shared blob container; here both are pointed at one temporary directory instead, so the
    // round trip proves the registration shares a ring without needing Azurite.
    private static IDataProtectionProvider BuildProviderPersistingTo(string directory)
    {
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddCpdDataProtection(EmptyConfig());
        services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(directory));

        return services.BuildServiceProvider().GetRequiredService<IDataProtectionProvider>();
    }

    private static IConfiguration EmptyConfig() => new ConfigurationBuilder().Build();
}
