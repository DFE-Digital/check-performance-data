using DfE.CheckPerformanceData.Application.Notifications.Statistics;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

// The single source of truth for the colour and marker shape of each delivery outcome across the
// delivery-outcomes chart and its legend. GDS orange (#f47738) is not used: it falls under 3:1
// contrast against white for a 2px line (WCAG 1.4.11), which every other colour here clears.
public static class DeliveryColours
{
    public const string Delivered = "#00703c";
    public const string TemporaryFailure = "#d53880";
    public const string PermanentFailure = "#d4351c";
    public const string TechnicalFailure = "#505a5f";
    public const string NotAccepted = "#4c2c92";
    public const string Unknown = "#1d70b8";

    public static string For(DeliveryOutcome outcome) => outcome switch
    {
        DeliveryOutcome.Delivered => Delivered,
        DeliveryOutcome.TemporaryFailure => TemporaryFailure,
        DeliveryOutcome.PermanentFailure => PermanentFailure,
        DeliveryOutcome.TechnicalFailure => TechnicalFailure,
        DeliveryOutcome.NotAccepted => NotAccepted,
        _ => Unknown
    };

    public static ChartMarker MarkerFor(DeliveryOutcome outcome) => outcome switch
    {
        DeliveryOutcome.Delivered => ChartMarker.Circle,
        DeliveryOutcome.TemporaryFailure => ChartMarker.Square,
        DeliveryOutcome.PermanentFailure => ChartMarker.Diamond,
        DeliveryOutcome.TechnicalFailure => ChartMarker.Triangle,
        DeliveryOutcome.NotAccepted => ChartMarker.Cross,
        _ => ChartMarker.Ring
    };

    // Reading order matches the tile's own collapse: delivered, the three failure kinds, not
    // accepted, then unknown.
    public static readonly IReadOnlyList<DeliveryOutcome> ReadingOrder =
    [
        DeliveryOutcome.Delivered,
        DeliveryOutcome.TemporaryFailure,
        DeliveryOutcome.PermanentFailure,
        DeliveryOutcome.TechnicalFailure,
        DeliveryOutcome.NotAccepted,
        DeliveryOutcome.Unknown
    ];
}
