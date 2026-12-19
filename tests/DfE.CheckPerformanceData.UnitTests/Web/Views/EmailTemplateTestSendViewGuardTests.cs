namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// The test-send page: each error message sits inside the guard for its error, each control sits
// inside the guard for its section, and the ids that the error summary and aria-describedby name
// are the ids that the page renders.
public sealed class EmailTemplateTestSendViewGuardTests
{
    private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static string View() => RazorSourceGuards.WebFile(ThisFilePath(), 4, "Views", "EmailTemplateTestSend", "Index.cshtml");

    [Fact]
    public void TheSelfError_IsInsideItsGuard_AndTheSummaryAndButtonsNameIdsThePageRenders()
    {
        var view = View();

        RazorSourceGuards.AssertInsideGuard(view, "@if (Model.SelfError is not null)", "id=\"send-to-me-error\"");
        RazorSourceGuards.AssertInsideGuard(view, "@if (Model.SelfError is not null)", "href=\"#send-to-me\"");
        Assert.Contains("id=\"send-to-me\"", view);
        Assert.Equal(2, view.Split("aria-describedby=\"@(Model.SelfError is not null ? \"send-to-me-error\" : null)\"").Length - 1);
    }

    [Fact]
    public void TheTypedAddressField_IsInsideItsSectionGuard_AndItsErrorIsInsideTheErrorGuard()
    {
        var view = View();

        RazorSourceGuards.AssertInsideGuard(view, "@if (Model.CanSendToAddress)", "id=\"test-addresses\"");
        RazorSourceGuards.AssertInsideGuard(view, "@if (Model.CanSendToAddress)", "id=\"test-addresses-hint\"");
        RazorSourceGuards.AssertInsideGuard(view, "@if (Model.AddressesError is not null)", "id=\"test-addresses-error\"");
        RazorSourceGuards.AssertInsideGuard(view, "@if (Model.AddressesError is not null)", "href=\"#test-addresses\"");
        Assert.Contains("aria-describedby=\"test-addresses-hint@(Model.AddressesError is not null ? \" test-addresses-error\" : \"\")\"", view);
    }
}
