/*
 * Why a journey failed. Each reason has a counter sub-metric, so
 * the HTML report can count failures. This module has no k6
 * imports, so the report can use it outside k6.
 */
export const FAILURE_REASONS = [
    "server_error",
    "duplicate_request",
    "unexpected_page",
    "wrong_redirect",
    "wrong_page",
    "no_response",
    "other",
] as const;

export type FailureReason =
    (typeof FAILURE_REASONS)[number];

export const FAILURE_REASON_LABELS: Record<FailureReason, string> = {
    server_error: "Server error (status 500 or more)",
    duplicate_request: "Duplicate request: the page showed an existing request",
    unexpected_page: "A page in place of the expected redirect",
    wrong_redirect: "A redirect to the wrong place, or another status",
    wrong_page: "Wrong page, status or heading",
    no_response: "No response or a timeout",
    other: "Other error, for example sign-in or test data",
};

export const JOURNEY_FAILURES_METRIC = "journey_failures";

/*
 * k6 puts a sub-metric in the summary only when it has a threshold.
 * "count>=0" always passes, so these thresholds only make the counts
 * visible. The report leaves them out of its threshold table.
 */
export function failureThresholds(
    journeyIds: readonly string[]
): Record<string, string[]> {
    const thresholds: Record<string, string[]> = {};

    for (const reason of FAILURE_REASONS) {
        thresholds[`${JOURNEY_FAILURES_METRIC}{reason:${reason}}`] = ["count>=0"];
    }

    for (const id of new Set(journeyIds)) {
        thresholds[`${JOURNEY_FAILURES_METRIC}{journey:${id}}`] = ["count>=0"];
    }

    return thresholds;
}
