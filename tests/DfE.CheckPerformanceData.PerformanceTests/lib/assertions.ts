import {
    check,
    fail,
} from "k6";

import type {
    Response,
} from "k6/http";

import {
    safeRedirectLocation,
} from "./auth.ts";

import {
    contextText,
    recordFailure,
} from "./failure-context.ts";

import type {
    FailureReason,
} from "./failure-reasons.ts";

const SLOW_RESPONSE_MS = 1000;

/* Logs a slow response with its step, so the slow page is known. */
function logIfSlow(response: Response): void {
    if (response.timings.duration >= SLOW_RESPONSE_MS) {
        console.log(
            `Slow response: status=${response.status}, ` +
            `duration=${response.timings.duration.toFixed(0)} ms, ` +
            contextText()
        );
    }
}

/*
 * The Request ID on the error page. The app writes the same id
 * (TraceIdentifier) to its logs, so it finds the server error.
 * Anything that does not look like an id is dropped.
 */
function requestIdOf(response: Response): string {
    try {
        const text = response.html().find("code").first().text().trim();

        return /^[A-Za-z0-9:._|-]{1,100}$/.test(text) ? text : "none";
    } catch {
        return "none";
    }
}

/*
 * Counts parts of a page that was not the one expected. Never
 * reads text: error messages can hold pupil names.
 */
function pageShape(response: Response): {
    detail: string;
    existingRequest: boolean;
} {
    try {
        const html = response.html();
        const summary = html.find(".govuk-error-summary").size() > 0;
        const items = html.find(".govuk-error-summary__list li").size();
        const existingRequest = summary &&
            html.find("a[href*='/AmendmentRequests/'][href$='/view']").size() > 0;

        return {
            detail: `errorSummary=${summary ? "yes" : "no"}, ` +
                `errorSummaryItems=${items}, ` +
                `existingRequestLink=${existingRequest ? "yes" : "no"}`,
            existingRequest,
        };
    } catch {
        return { detail: "page=unreadable", existingRequest: false };
    }
}

/* Decides why a check failed, and the details to log. */
function classify(
    response: Response,
    redirectExpected: boolean
): { reason: FailureReason; detail: string } {
    if (response.status === 0) {
        return { reason: "no_response", detail: `errorCode=${response.error_code}` };
    }

    if (response.status >= 500) {
        return { reason: "server_error", detail: `requestId=${requestIdOf(response)}` };
    }

    if (response.status === 200) {
        const shape = pageShape(response);

        if (!redirectExpected) {
            return { reason: "wrong_page", detail: shape.detail };
        }

        return {
            reason: shape.existingRequest ? "duplicate_request" : "unexpected_page",
            detail: shape.detail,
        };
    }

    return {
        reason: redirectExpected ? "wrong_redirect" : "wrong_page",
        detail: "",
    };
}

/* Records the failure for the journey's summary line and returns the log text. */
function failureText(
    response: Response,
    redirectExpected: boolean
): string {
    const { reason, detail } = classify(response, redirectExpected);

    recordFailure(reason, detail);

    return `, reason=${reason}` +
        (detail === "" ? "" : `, ${detail}`) +
        `, ${contextText()}`;
}

/**
 * Validates an HTML page response.
 *
 * Functional failures stop the current k6 iteration.
 * The response-time assertion is currently also treated
 * as fatal because it is included in the same check group.
 *
 * Failure messages never include rendered text. Headings and
 * error summaries can contain pupil names, and k6 copies
 * failure messages into the captured logs.
 */
export function checkPage(
    response: Response,
    expectedHeading: string
): void {
    const heading =
        response
            .html()
            .find("h1")
            .text()
            .trim();

    const functionalChecksPassed =
        check(response, {
            "Page returned 200":
                (r: Response) =>
                    r.status === 200,

            [`Heading contains "${expectedHeading}"`]:
                () =>
                    heading.includes(
                        expectedHeading
                    ),
        });

    /*
     * Keep the performance assertion separate from
     * functional validation. A slow but functionally
     * correct page should fail the check metric without
     * causing a misleading page-validation exception.
     */
    check(response, {
        "Response under 1 second":
            (r: Response) =>
                r.timings.duration < 1000,
    });

    logIfSlow(response);

    if (!functionalChecksPassed) {
        fail(
            "Page check failed: " +
            `url=${response.url}, ` +
            `status=${response.status}, ` +
            `expectedHeading=${JSON.stringify(expectedHeading)}` +
            failureText(response, false)
        );
    }
}

/**
 * Validates a redirect response and returns its Location
 * header for the next journey request.
 *
 * Functional redirect failures stop the current iteration.
 * The response-time check contributes to k6 metrics but
 * does not prevent the journey from following a valid
 * redirect.
 */
export function checkRedirect(
    response: Response,
    expectedLocation: string
): string {
    /*
     * k6 normalises response header values to strings in
     * this use case, but the fallback guarantees that
     * location remains a string for subsequent operations.
     */
    const location =
        response.headers.Location ??
        response.headers.location ??
        "";

    const correctStatus =
        response.status === 302;

    const locationPresent =
        location.length > 0;

    const correctLocation =
        location.includes(
            expectedLocation
        );

    check(response, {
        "Redirect returned 302":
            () => correctStatus,

        "Redirect location present":
            () => locationPresent,

        [`Redirect contains ${expectedLocation}`]:
            () => correctLocation,
    });

    check(response, {
        "Redirect response under 1 second":
            (r: Response) =>
                r.timings.duration < 1000,
    });

    logIfSlow(response);

    if (
        !correctStatus ||
        !locationPresent ||
        !correctLocation
    ) {
        fail(
            "Redirect check failed: " +
            `url=${response.url}, ` +
            `status=${response.status}, ` +
            `location=${JSON.stringify(safeRedirectLocation(location))}, ` +
            `expected=${JSON.stringify(expectedLocation)}` +
            failureText(response, true)
        );
    }

    return location;
}