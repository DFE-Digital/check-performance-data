namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

// The privacy notice is an editable content block seeded once per key, so changed default text
// only reaches a database that has no block yet. A migration clears the blocks no admin edited (see
// UsesThePrivacyContentBlockKey). These tests read the view source, the same hostless pattern as
// AccessibilityAuditViewTests.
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

	// The seeded text from the defaultHtml verbatim string: everything in it is page text.
	private static string SeededHtml()
	{
		var view = ReadPrivacyView();
		const string start = "defaultHtml = @\"";
		var from = view.IndexOf(start, StringComparison.Ordinal);
		Assert.True(from >= 0, "The view has no defaultHtml verbatim string.");
		from += start.Length;
		// The string ends with the closing div and its quote, before the component call closes.
		var to = view.LastIndexOf("</div>\"", StringComparison.Ordinal) + "</div>".Length;
		Assert.True(to > from, "The defaultHtml string has no end.");
		return view[from..to];
	}

	// The key stays "privacy". Re-keying would leave an admin's edited block behind unseen; the
	// ReseedUneditedPrivacyNotice migration refreshes the blocks nobody edited instead.
	[Fact]
	public void UsesThePrivacyContentBlockKey()
	{
		var view = ReadPrivacyView();

		Assert.Contains("key = \"privacy\"", view);
		Assert.DoesNotContain("key = \"privacy-v", view);
	}

	// A Razor comment inside the verbatim string is not a comment: it is seeded into the block and
	// shown to every visitor. Internal review notes belong outside the string.
	[Fact]
	public void SeededHtml_HasNoInternalReviewNotesOrRazorComments()
	{
		var html = SeededHtml();

		Assert.DoesNotContain("REVIEW BEFORE", html);
		Assert.DoesNotContain("@*", html);
		Assert.DoesNotContain("*@", html);
		Assert.DoesNotContain("DPO sign-off", html);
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

	// The notice states two retention periods that admins can change. Their help text says to
	// update the notice when they do. This keeps the notice and the defaults from drifting apart.
	[Fact]
	public void StatesTheRetentionPeriodsTheSettingsDefaultTo()
	{
		var html = SeededHtml();
		string Default(string key) =>
			DfE.CheckPerformanceData.Application.Settings.SettingDefinitions.All.Single(d => d.Key == key).DefaultValue;

		var sends = Default(DfE.CheckPerformanceData.Application.Settings.SettingKeys.NotificationsSendRecipientRetentionDays);
		var log = Default(DfE.CheckPerformanceData.Application.Settings.SettingKeys.NotificationsEmailLogRetentionDays);

		Assert.Contains($"for {sends} days after the send finishes", html);
		Assert.Contains($"its content, for {log} days.", html);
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

	[Fact]
	public void TheNoticeCoversTheEmailLogTheDoNotSendListAndTheInFlightWait()
	{
		var html = SeededHtml();

		Assert.Contains("for 90 days", html);
		Assert.Contains("do-not-send list", html);
		Assert.Contains("we wait until it has finished", html);
	}
}
