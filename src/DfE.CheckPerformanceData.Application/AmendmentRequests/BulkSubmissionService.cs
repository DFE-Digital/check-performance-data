using DfE.CheckPerformanceData.Application.Impersonation;
using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Domain.Enums;
// Aliases, not a namespace import: WindowManagement also declares a CheckingWindowDto, and the
// window read below is the LandingPage one.
using ICheckingExerciseService = DfE.CheckPerformanceData.Application.WindowManagement.ICheckingExerciseService;
using WhatToChangeCheckingExerciseMap = DfE.CheckPerformanceData.Application.WindowManagement.WhatToChangeCheckingExerciseMap;

namespace DfE.CheckPerformanceData.Application.AmendmentRequests;

public sealed class BulkSubmissionService(
    IRequestRepository requestRepository,
    IRequestService requestService,
    IRequestNotificationService requestNotificationService,
    ICheckYourPupilDataService checkYourPupilDataService,
    ICurrentUserService currentUserService,
    IAnalyticsService analytics,
    ICheckingExerciseService checkingExercises, IImpersonationWriteGuard? writeGuard = null, IEstablishmentViewContext? viewContext = null) : IBulkSubmissionService
{
    private const string AlreadySubmittedReason = "A request for this pupil has already been submitted.";
    private const string SelectedMoreThanOnceReason = "You selected more than one request for this pupil.";

    private long OrganisationUrn => long.Parse(currentUserService.OrganisationUrn);

    public async Task<BulkReviewResult> BuildReviewAsync(Guid windowId, IReadOnlyList<string> selectedReferences)
    {
        var selected = new HashSet<string>(selectedReferences, StringComparer.Ordinal);
        var urn = long.TryParse(viewContext?.OrganisationUrn ?? currentUserService.OrganisationUrn, out var value) ? value : -1;

        var rows = await requestRepository.GetAmendmentRequestsAsync(windowId, urn);
        var kept = rows
            .Where(r => r.Status == RequestStatus.ReadyToSubmit && selected.Contains(r.ReferenceNumber))
            .ToList();

        var alreadySubmitted = (await requestRepository.GetSubmittedPupilIdsAsync(windowId, urn)).ToHashSet();

        // Pupils appearing more than once across the kept selection.
        // A ReadyToSubmit draft always has a selected pupil, so PupilId is expected non-null here.
        // A row with a null PupilId (only plausible for legacy rows) can't be duplicate-matched and
        // is therefore treated as submittable — an accepted gap, not a silent data drop.
        var pupilCounts = kept
            .Where(r => r.PupilId is not null)
            .GroupBy(r => r.PupilId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        var submittable = new List<BulkReviewItem>();
        var duplicates = new List<BulkReviewItem>();

        foreach (var row in kept)
        {
            var pupilId = row.PupilId;
            string? reason = null;
            if (pupilId is not null && alreadySubmitted.Contains(pupilId.Value))
                reason = AlreadySubmittedReason;
            else if (pupilId is not null && pupilCounts[pupilId.Value] > 1)
                reason = SelectedMoreThanOnceReason;

            var item = new BulkReviewItem
            {
                ReferenceNumber = row.ReferenceNumber,
                PupilName = PupilNameFormatter.Format(row.PupilFirstname, row.PupilSurname),
                RequestTypeDescription = row.RequestTypeDescription,
                DuplicateReason = reason
            };

            if (reason is null) submittable.Add(item);
            else duplicates.Add(item);
        }

        return new BulkReviewResult { Submittable = submittable, Duplicates = duplicates };
    }

    public async Task<BulkSubmissionResult> SubmitAsync(Guid windowId, IReadOnlyList<string> references)
    {
        // Refuse the whole batch before any work when impersonation is read-only or the
        // establishment context is stale. RequestService guards each submit too, but this fails
        // closed before the review and classification run.
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(windowId);

        // Re-run classification defensively so a tampered/stale POST cannot submit a duplicate.
        var review = await BuildReviewAsync(windowId, references);
        var toSubmit = review.Submittable;

        var submitted = new List<string>();
        var skipped = new List<string>();
        var emailReferences = new List<BulkSubmissionReference>();
        CheckingExerciseType? closedExercise = null;

        // AB#301022: read once, and fresh. A draft carries the exercise dates from when it was
        // saved, and an exercise closed early since then is still open in that snapshot — so the
        // window as it is now is what gets asked, never the draft's own copy.
        var window = toSubmit.Count > 0
            ? await checkYourPupilDataService.GetCheckingWindowAsync(windowId)
            : null;

        foreach (var item in toSubmit)
        {
            var reference = item.ReferenceNumber;
            var journey = await requestService.ResumeDraftAsync(windowId, reference);
            if (journey is null) { skipped.Add(reference); continue; }

            // A draft whose checking exercise has closed is not submitted, whether the exercise
            // ran to its end or was closed early. Before this, bulk submit was the one path with
            // no such check: the review page could be left open across a close and still post.
            // The exercise is derived from the draft's change type, as every other gate does.
            // AB#307773: closed for this school, whose extension may outlast the exercise.
            if (window is not null && journey.SelectedWhatToChange is { } change)
            {
                var exercise = WhatToChangeCheckingExerciseMap.CheckingExerciseFor(change);
                if (!checkingExercises.IsOpen(window.Exercises, exercise, currentUserService.OrganisationLaestab))
                {
                    skipped.Add(reference);
                    closedExercise ??= exercise;
                    continue;
                }
            }

            try
            {
                await requestService.SubmitRequestAsync(windowId, journey);
                submitted.Add(reference);
                emailReferences.Add(BuildEmailReference(item, journey));
                await analytics.TrackSafeAsync(new RequestSubmittedEvent
                {
                    WhatToChange = journey.SelectedWhatToChange?.ToString() ?? "",
                    CheckingWindowType = journey.CheckingWindow?.CheckingWindowType.ToString() ?? "",
                    ReferenceNumber = reference,
                });
            }
            catch (DuplicateRequestException)
            {
                skipped.Add(reference);
            }
        }

        if (submitted.Count > 0 && window is not null)
        {
            // #320: the pupil-data exercise's end (a bulk submission is amendments), not the outer
            // window's. AB#307773: the signed-in school's end, which its extension may make later;
            // the outer end is the exercises' own latest end and never includes an extension's
            // (extension ends never reach the stored window end), so it is only the fallback for
            // a window with no pupil-data row.
            var deadline = checkingExercises.EndDateFor(
                window.Exercises, CheckingExerciseType.PupilData, currentUserService.OrganisationLaestab)
                ?? window.EndDate;
            await requestNotificationService.NotifyBulkSubmissionConfirmedAsync(
                windowId, deadline, emailReferences, EmailSubstitutions.From(window));
        }

        return new BulkSubmissionResult { Submitted = submitted, Skipped = skipped, ClosedExercise = closedExercise };
    }

    // One email record per submitted request: the reference, the review item's pupil name and
    // request type. A merge shows both pupil record names, joined " and " (FR-004): the second
    // name comes from the resumed journey's MatchedPupil, and the row name stands alone when it
    // is null. Names only — no identifier (UPN, CYPMD ID, date of birth) reaches the email.
    private static BulkSubmissionReference BuildEmailReference(BulkReviewItem item, RequestState journey)
    {
        var pupilName = item.PupilName;
        if (journey.SelectedWhatToChange == WhatToChange.Merge && journey.MatchedPupil is { } matched)
        {
            pupilName = $"{pupilName} and {PupilNameFormatter.Format(matched.Firstname, matched.Surname)}";
        }

        return new BulkSubmissionReference
        {
            ReferenceNumber = item.ReferenceNumber,
            PupilName = pupilName,
            RequestType = item.RequestTypeDescription
        };
    }
}
