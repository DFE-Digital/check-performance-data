using System.Globalization;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>One validation problem on a bound query-string field, named for the input it belongs
/// to so an error summary can link straight to it.</summary>
public sealed record FilterError(string Field, string Message);
