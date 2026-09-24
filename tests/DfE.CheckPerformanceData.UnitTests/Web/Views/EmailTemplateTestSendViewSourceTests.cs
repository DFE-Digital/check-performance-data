namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertion pattern (mirrors EmailTemplateViewSourceTests): reads the test-send view
// from disk and asserts static Razor-source facts, rather than rendering it.
public sealed class EmailTemplateTestSendViewSourceTests
{
    private static string ReadView(string fileName)
    {
        var viewsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", "EmailTemplateTestSend"));
        return File.ReadAllText(Path.Combine(viewsDir, fileName));
    }

    [Fact]
    public void TheTitleGetsTheErrorPrefixForASelfErrorAsWellAsAnAddressError()
    {
        var view = ReadView("Index.cshtml");

        Assert.Contains("Model.AddressError is not null || Model.SelfError is not null", view);
    }

    [Fact]
    public void BothSendToMeButtonsAreDescribedByTheSelfErrorWhenThereIsOne()
    {
        var view = ReadView("Index.cshtml");

        var occurrences = view.Split("aria-describedby=\"@(Model.SelfError is not null ? \"send-to-me-error\" : null)\"").Length - 1;
        Assert.Equal(2, occurrences);
    }

    [Fact]
    public void TheTypedAddressSectionOffersAnInsetTextInsteadOfTheFormWhenHashingIsUnavailable()
    {
        var view = ReadView("Index.cshtml");

        Assert.Contains("Model.CanSendToAddress && Model.TypedAddressAvailable", view);
        Assert.Contains("Model.CanSendToAddress && !Model.TypedAddressAvailable", view);
        Assert.Contains("govuk-inset-text", view);
    }
}
