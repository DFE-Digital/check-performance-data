using System.Text;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record NameValidationResult(SubscriberNames? Names, IReadOnlyList<NameFieldError> Errors)
{
    public bool IsValid => Errors.Count == 0;
}
