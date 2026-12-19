using System.Text;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed record NameFieldError(string Field, string Message);
