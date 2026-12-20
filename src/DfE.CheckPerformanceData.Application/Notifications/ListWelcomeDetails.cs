using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What a list welcome email says about the list and the person who joined it.</summary>
public sealed record ListWelcomeDetails(string ListName, string? FirstName, string? LastName);
