namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// The parts of a GOV.UK Notify API key worth keeping once it has passed
/// <see cref="NotifyApiKeyFormat.TryParse"/>. Deliberately holds nothing that lets the secret half
/// be reconstructed — only the label the admin gave the key in Notify, the service id (not
/// secret), and the last 4 characters of the secret, which is all the settings page ever needs to
/// show.
/// </summary>
public sealed record NotifyApiKeyParts(string Name, string ServiceId, string Last4);
