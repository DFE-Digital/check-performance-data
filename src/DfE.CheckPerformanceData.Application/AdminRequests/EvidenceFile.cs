namespace DfE.CheckPerformanceData.Application.AdminRequests;

/// <summary>An evidence file from a request, with the name that the school uploaded it under.</summary>
public sealed record EvidenceFile(string FileName, byte[] Content);
