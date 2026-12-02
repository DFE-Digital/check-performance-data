using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Domain.Enums;

namespace DfE.CheckPerformanceData.Application.AdminRequests;

// Everything the admin request details page shows for one request (#882). The repository fills
// the database fields. The service adds the Zendesk link and the request document from blob
// storage.
public sealed record AdminRequestDetails
{
    public required Guid WindowId { get; init; }
    public required string ReferenceNumber { get; init; }
    public required string RequestTypeDescription { get; init; }

    // Null on rows written before the column existed: the page shows "Not recorded".
    public CheckingExerciseType? Exercise { get; init; }
    public required RequestStatus Status { get; init; }
    public string? WithdrawnByEmail { get; init; }
    public DateTime? WithdrawnAt { get; init; }
    public required string SubmittedByName { get; init; }
    public string? SubmittedByEmail { get; init; }
    public required DateTime Submitted { get; init; }
    public required long OrganisationUrn { get; init; }
    public string? OrganisationLaestab { get; init; }
    public string? EnquiryQan { get; init; }
    public string? EnquirySession { get; init; }

    // The rules-engine decision. All null until the rules engine has run.
    public DecisionStatus? Outcome { get; init; }
    public string? OutcomeKey { get; init; }
    public string? MatchedRule { get; init; }
    public string? RulesVersion { get; init; }
    public DateTime? DecidedAtUtc { get; init; }
    public ProcessingStatus? ProcessingStatus { get; init; }
    public string? CrmId { get; init; }

    // The stored trace JSON (DecisionTraceJson). Admin-only: it never goes to a Zendesk ticket.
    public string? DecisionTrace { get; init; }

    // The trace in plain words. Null when there is no trace, or when the stored trace cannot be
    // read. The service sets it.
    public DecisionExplanation? Explanation { get; init; }

    // "This went to {outcome} because ..." in plain English (#995). Null when there is no
    // outcome yet, or when the stored trace cannot be read. The service sets it.
    public DecisionNarrative? Narrative { get; init; }

    // Null when there is no real ticket to open: see IZendeskTicketLinks. The service sets it.
    public string? ZendeskTicketUrl { get; init; }

    // The document saved at submit. Null when the blob does not exist. The service sets it.
    public RequestDocument? Document { get; init; }
}
