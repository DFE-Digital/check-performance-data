namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Which part of the service tried to send the email.</summary>
public enum EmailLogSource
{
    /// <summary>The notifications module: list confirmations, page-change emails, test sends.</summary>
    Module,

    /// <summary>The submission journeys: confirmations to schools and the operational alerts.</summary>
    Journey
}
