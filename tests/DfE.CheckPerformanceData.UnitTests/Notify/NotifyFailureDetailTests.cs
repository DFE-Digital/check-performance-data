using DfE.CheckPerformanceData.Infrastructure.Notify;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Notify's client reports a refused send as one long string: the raw JSON response, then the same
// errors again as the exception text. The email log and the resend banner show administrators a
// sentence instead.
public sealed class NotifyFailureDetailTests
{
    private const string TeamOnlyKey =
        "Status code 400. Error: {\"errors\":[{\"error\":\"BadRequestError\",\"message\":\"Can\\u2019t send to this recipient using a team-only API key\"}],\"status_code\":400} , Exception: Status code 400. The following errors occured [ { \"error\": \"BadRequestError\", \"message\": \"Can’t send to this recipient using a team-only API key\" } ]";

    private const string TrialMode =
        "Status code 400. Error: {\"errors\":[{\"error\":\"BadRequestError\",\"message\":\"Can\\u2019t send to this recipient when service is in trial mode \\u2013 see https://www.notifications.service.gov.uk/trial-mode\"}],\"status_code\":400} , Exception: Status code 400. The following errors occured [ ]";

    private const string Validation =
        "Status code 400. Error: {\"errors\":[{\"error\":\"ValidationError\",\"message\":\"email_address Not a valid email address\"},{\"error\":\"ValidationError\",\"message\":\"personalisation body is required\"}],\"status_code\":400} , Exception: Status code 400. The following errors occured [ ]";

    [Fact]
    public void TeamOnlyKey_SaysTheKeyCannotSendToThisAddress()
    {
        Assert.Equal(
            "GOV.UK Notify will not send to this address with a team-only API key. Use a live API key, or add the address to the guest list in GOV.UK Notify.",
            EmailLogRecording.DescribeNotifyError(TeamOnlyKey));
    }

    [Fact]
    public void TrialMode_SaysTheServiceIsInTrialMode()
    {
        Assert.Equal(
            "GOV.UK Notify will not send to this address while the service is in trial mode. Add the address to the guest list in GOV.UK Notify.",
            EmailLogRecording.DescribeNotifyError(TrialMode));
    }

    [Fact]
    public void OtherRefusal_ListsNotifysMessagesOnceWithTheStatusCode()
    {
        Assert.Equal(
            "GOV.UK Notify refused the email (status 400): email_address Not a valid email address. personalisation body is required.",
            EmailLogRecording.DescribeNotifyError(Validation));
    }

    [Theory]
    [InlineData("Status code 400. ValidationError: bad")]
    [InlineData("Status code 500: boom")]
    [InlineData("GOV.UK Notify rejected the API key.")]
    [InlineData("Status code 400. Error: {not json} , Exception: x")]
    public void UnrecognisedText_IsKeptAsItIs(string message)
    {
        Assert.Equal(message, EmailLogRecording.DescribeNotifyError(message));
    }

    [Fact]
    public void FailureDetail_DescribesANotifyClientException()
    {
        Assert.Equal(
            EmailLogRecording.DescribeNotifyError(TeamOnlyKey),
            EmailLogRecording.FailureDetail(new global::Notify.Exceptions.NotifyClientException(TeamOnlyKey)));
    }
}
