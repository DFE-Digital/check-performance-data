namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Counts shown on the erase confirmation page, before anything is deleted.</summary>
public sealed record ErasurePreview(
    string Email, int AccountCount, int ListCount, int PageCount, int SentEmailCount);
