import {
    Counter,
    Rate,
    Trend,
} from "k6/metrics";

import {
    pagePauseMsInJourney,
} from "./page-pause.ts";

import {
    JOURNEY_FAILURES_METRIC,
} from "./failure-reasons.ts";

/*
 * One sample per journey iteration. True when the journey
 * completed and, for amendment journeys, the request was
 * cleaned up. False when the iteration failed.
 *
 * Samples carry the journey, journey_type and window tags
 * set in tests/journey.ts.
 */
export const journeyCompletion =
    new Rate("journey_completion");

/*
 * Incremented once per completed journey. Used for the
 * exact-count threshold in fixed profiles.
 */
export const journeysCompleted =
    new Counter("journeys_completed");

/*
 * Business metrics, shown at the top of the HTML report.
 *
 * Journey duration covers the journey steps from the first
 * request to the submit or save. It excludes authentication,
 * pupil selection and cleanup. One sample per successful
 * journey.
 */
export const journeyDuration =
    new Trend("journey_duration");

export const journeyPauseDuration =
    new Trend("journey_pause_duration");

export const journeyActiveDuration =
    new Trend("journey_active_duration");

/*
 * One sample per failed journey, tagged with its reason (see
 * failure-reasons.ts) and journey id. The HTML report counts
 * failures by reason and by journey.
 */
export const journeyFailures =
    new Counter(JOURNEY_FAILURES_METRIC);

/*
 * Incremented once for each request that is submitted.
 */
export const submissions =
    new Counter("submissions");

/*
 * One sample for each pupil search. A merge journey adds two
 * samples, one for each search.
 */
export const pupilSearchDuration =
    new Trend("pupil_search_duration");

export const evidenceUploadDuration =
    new Trend("evidence_upload_duration");

export const submissionDuration =
    new Trend("submission_duration");

/*
 * Download metrics. One sample per download request. The
 * durations are the HTTP timings of the file request only.
 */
export const downloadSuccess =
    new Rate("download_success");

export const downloadsCompleted =
    new Counter("downloads_completed");

export const zipDownloadDuration =
    new Trend("download_zip_duration", true);

export const csvDownloadDuration =
    new Trend("download_csv_duration", true);

export const downloadBytes =
    new Trend("download_bytes");

/*
 * Runs fn and adds its elapsed time, in milliseconds, to the
 * trend. The page pauses inside fn are not counted, so the
 * value does not change with PAGE_PAUSE_SECONDS. A sample is
 * recorded only when fn returns, so a failed step adds no sample.
 */
export function timed<T>(
    trend: Trend,
    fn: () => T
): T {
    const pausedBefore = pagePauseMsInJourney();
    const started = Date.now();

    const result = fn();

    const elapsed = Date.now() - started;
    const paused = pagePauseMsInJourney() - pausedBefore;

    trend.add(Math.max(0, elapsed - paused));

    return result;
}
