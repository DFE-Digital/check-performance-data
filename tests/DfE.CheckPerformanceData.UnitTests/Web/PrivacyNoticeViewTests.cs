namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

// The privacy notice is an editable content block seeded once per key, so changed default text
// only reaches a database that already has the block when the key changes. These tests read the
// view source, the same hostless pattern as AccessibilityAuditViewTests.
public sealed class PrivacyNoticeViewTests
{
	private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "")
		=> path;

	private static string ReadPrivacyView()
	{
		var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));
		return File.ReadAllText(Path.Combine(
			repoRoot, "src", "DfE.CheckPerformanceData.Web", "Views", "Privacy", "Index.cshtml"));
	}

	[Fact]
	public void UsesTheCurrentContentBlockKey()
	{
		var view = ReadPrivacyView();

		Assert.Contains("key = \"privacy-v2\"", view);
		Assert.DoesNotContain("key = \"privacy\"", view);
	}

	[Fact]
	public void HasEmailUpdatesSectionNamingGovUkNotify()
	{
		var view = ReadPrivacyView();

		Assert.Contains("<h2 class=\"\"govuk-heading-m\"\">Email updates</h2>", view);
		Assert.Contains("GOV.UK Notify", view);
		Assert.Contains("Government Digital Service", view);
		Assert.Contains("7 days", view);
	}

	[Fact]
	public void SaysUnconfirmedSignUpsAreDeleted_WithoutNamingANumberOfDaysForTheDeletion()
	{
		var view = ReadPrivacyView();

		Assert.Contains("If you do not confirm, the link stops working after 7 days and we then delete your details.", view);
		// Admins can change how long the deletion waits, so the notice must not promise a number.
		Assert.DoesNotContain("delete your details after", view);
	}

	[Fact]
	public void EmailUpdatesSectionFollowsHowAndWhyWeUseYourPersonalData()
	{
		var view = ReadPrivacyView();

		var how = view.IndexOf("How and why we use your personal data</h2>", StringComparison.Ordinal);
		var email = view.IndexOf("Email updates</h2>", StringComparison.Ordinal);
		var sharing = view.IndexOf("Sharing your personal data</h2>", StringComparison.Ordinal);

		Assert.True(how >= 0 && email > how && email < sharing);
	}

	[Fact]
	public void ListsEmailAddressAndNameForEmailUpdatesAsADataType()
	{
		Assert.Contains("email address and name, if you sign up for email updates", ReadPrivacyView());
	}
}
