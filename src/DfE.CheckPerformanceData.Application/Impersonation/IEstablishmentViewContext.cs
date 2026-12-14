namespace DfE.CheckPerformanceData.Application.Impersonation;

/// <summary>Read authority only. Submissions must use the original ICurrentUserService.</summary>
public interface IEstablishmentViewContext
{
    bool IsImpersonating { get; }
    string OrganisationLaestab { get; }
    string OrganisationUrn { get; }
    int? LowestAge { get; }
    int? HighestAge { get; }

    /// <summary>
    /// The summary CSV key chosen for the impersonated establishment, or null when the session
    /// started before the choice existed. The school pages fail closed when it is missing or
    /// unknown, so they show no summary fields.
    /// </summary>
    string? ReportType { get; }
}

/// <summary>
/// The establishment an admin impersonates. <see cref="ReportType"/> is a summary CSV key from
/// <c>SummaryCsv</c>; null means the admin did not choose one.
/// </summary>
public sealed record EstablishmentSelection(string Laestab, string Urn, int LowestAge, int HighestAge,
    string? ReportType = null);

public sealed record ImpersonationSessionState(string Generation, EstablishmentSelection? Selection,
    EstablishmentSelection? PendingSelection = null);

public interface IImpersonationSessionStore
{
    Task<ImpersonationSessionState?> GetAsync(string binding, CancellationToken ct);
    Task SetAsync(string binding, ImpersonationSessionState state, CancellationToken ct);
}

public interface IImpersonationSessionLock
{
    Task<IAsyncDisposable> AcquireAsync(string binding, CancellationToken ct);
}
