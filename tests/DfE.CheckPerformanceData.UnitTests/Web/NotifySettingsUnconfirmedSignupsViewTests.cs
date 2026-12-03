namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

// The Email settings page lists the automatic deletion of unconfirmed sign-ups in its own
// section, and a form edits it. Same hostless view-source pattern as PrivacyNoticeViewTests.
public sealed class NotifySettingsUnconfirmedSignupsViewTests
{
	private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "")
		=> path;

	private static string ReadView(string name)
	{
		var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));
		return File.ReadAllText(Path.Combine(
			repoRoot, "src", "DfE.CheckPerformanceData.Web", "Views", "NotifySettings", name));
	}

	[Fact]
	public void IndexHasASectionForUnconfirmedSignups_WithALinkToChangeIt()
	{
		var view = ReadView("Index.cshtml");

		Assert.Contains("Unconfirmed sign-ups", view);
		Assert.Contains("Delete unconfirmed sign-ups automatically", view);
		Assert.Contains("Days to wait before deleting", view);
		Assert.Contains("/admin/notifications/settings/unconfirmed-signups", view);
	}

	[Fact]
	public void FormExplainsThePrivacyNoticeAndTellsTheAdminToTellTheDpo()
	{
		var view = ReadView("UnconfirmedSignups.cshtml");

		Assert.Contains(
			"The privacy notice says unconfirmed sign-ups are deleted. If you turn this off, tell the data protection officer.",
			view);
		Assert.Contains("name=\"deleteEnabled\"", view);
		Assert.Contains("name=\"days\"", view);
		Assert.Contains("govuk-error-summary", view);
		Assert.Contains("@Html.AntiForgeryToken()", view);
	}
}
