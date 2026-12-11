namespace DfE.CheckPerformanceData.Infrastructure.Authentication;

public sealed class AuthenticationTicketStoreOptions
{
    public const bool DefaultSingleSessionPerUser = true;

    /// <summary>
    /// When true, a user has one sign-in session. A new sign-in ends the earlier session of the
    /// same user.
    /// </summary>
    public bool SingleSessionPerUser { get; set; } = DefaultSingleSessionPerUser;
}
