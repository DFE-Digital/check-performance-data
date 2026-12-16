using System.ComponentModel.DataAnnotations;

namespace DfE.CheckPerformanceData.Infrastructure.Ingress;

public sealed class IngressValidationOptions
{
    public const string SectionName = "IngressValidation";

    /// <summary>Keeps the result page usable in a browser, whatever an environment sets.</summary>
    public const int HighestMaxErrorsShown = 1000;

    /// <summary>The most errors that the result page lists. The error log in storage keeps all of them.</summary>
    [Range(1, HighestMaxErrorsShown)]
    public int MaxErrorsShown { get; set; } = 100;
}
