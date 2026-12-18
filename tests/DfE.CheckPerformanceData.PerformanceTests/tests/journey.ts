import { sleep } from "k6";
import exec from "k6/execution";

import {
    runJourney,
} from "../journeys/run-journey.ts";

import {
    cleanupRequest,
} from "../journeys/cleanup-request.ts";

import {
    BASE_URL,
    env,
} from "../lib/config.ts";

import {
    loadPupils,
} from "../lib/test-data.ts";

import {
    WINDOW_PROFILES,
    windowProfileFor,
} from "../lib/windows.ts";

import {
    resolveWindowBlobs,
} from "../lib/release-lookup.ts";

import type {
    WindowKey,
} from "../types/window.ts";

import {
    authentication,
    authenticate,
    validateAuthentication,
    validateStorageBrowserGrant,
} from "../lib/auth.ts";

import {
    getPage,
} from "../lib/navigation.ts";

import {
    getPupilForCurrentIteration,
    getSecondPupilForCurrentIteration,
} from "../lib/pupil-selection.ts";

import {
    windowOf,
} from "../lib/journey-selection.ts";

import {
    journeyCompletion,
    journeyDuration,
    journeyFailures,
    journeyPauseDuration,
    journeyActiveDuration,
    journeysCompleted,
} from "../lib/metrics.ts";

import {
    contextText,
    currentStep,
    setJourneyReference,
    startJourneyContext,
    takeFailure,
} from "../lib/failure-context.ts";

import {
    pagePauseMsInJourney,
    resetPagePauseTracking,
} from "../lib/page-pause.ts";

import {
    chooseRunId,
    reportRunId,
    setRunId,
} from "../lib/run-id.ts";

import {
    resolveWorkload,
} from "../lib/workload.ts";

import {
    setupTimeout,
} from "../lib/workload-config.ts";

import {
    summaryOutputs,
} from "../lib/report.ts";

import type {
    SummaryData,
} from "../lib/report.ts";

import {
    downloadFor,
    runDownload,
    selectedDownloadKinds,
    validateDownloadTargets,
} from "../lib/downloads.ts";

import type {
    Pupil,
} from "../types/pupil.ts";

/*
 * Evidence file uploaded by steps with uploadEvidence.
 * k6 resolves open() paths relative to this script.
 * Override with -e EVIDENCE_FILE=<path>.
 */
const EVIDENCE_FILE_PATH: string =
    __ENV.EVIDENCE_FILE ?? "../data/evidence-upload.pdf";

const evidenceFile = {
    name:
        EVIDENCE_FILE_PATH.split("/").pop() ??
        EVIDENCE_FILE_PATH,

    contentType: "application/pdf",

    data: open(EVIDENCE_FILE_PATH, "b"),
};

/*
 * Resolved at init. An invalid configuration throws here,
 * before setup() and before any request is sent.
 */
const workload = resolveWorkload();


/*
 * "count" is needed for the business-metric sample counts in
 * the HTML report. k6 omits it from trend summaries by default.
 */
export const options = {
    setupTimeout: setupTimeout(),
    ...workload.options,
    summaryTrendStats: [
        "avg",
        "min",
        "med",
        "max",
        "p(90)",
        "p(95)",
        "count",
    ],
};

interface TestData {
    pupilsByWindow: Partial<Record<WindowKey, Pupil[]>>;
    runId: string;
}

function secondsSince(start: number): string {
    return ((Date.now() - start) / 1000).toFixed(1);
}

export function setup(): TestData {
    const setupStarted = Date.now();

    /*
     * Fails before any request when the command line has
     * changed the execution model (for example --vus).
     */
    workload.assertExecutionModel();

    for (const line of workload.describe()) {
        console.log(line);
    }

    /*
     * Chosen once here, so every VU uses the same run ID.
     * Pass -e RUN_ID=<id> to reuse one, for example to
     * repeat a run. Fails before any request if it is invalid.
     */
    const runId = chooseRunId();

    console.log(`Run ID: ${runId}`);

    /*
     * setup() needs admin access because the pupil
     * data file is exposed through the admin storage
     * download endpoint.
     */
    const setupWindow = workload.windows[0];

    if (setupWindow === undefined) {
        throw new Error("No checking window is configured for setup");
    }

    validateAuthentication(
        BASE_URL,
        `/CheckYourPupilData/${WINDOW_PROFILES[setupWindow].windowId}`,
        "admin",
        authentication
    );

    // The contact page prefills the DfE number from the signed-in LAESTAB claim; the landing page needs the DfE Sign-in API.
    const contactPage = getPage(
        BASE_URL,
        "/contact",
        { transaction: "validate-journey-organisation" }
    );

    if (contactPage.status !== 200) {
        throw new Error(
            `Journey organisation validation failed: status=${contactPage.status}`
        );
    }

    // Each query type has its own DfE number input. All of them have the same prefilled value.
    const laestab = (contactPage.html().find("input[name$='dfe-number']").first().attr("value") ?? "").trim();

    if (laestab.replace(/[\s/]/g, "") !== "8604070") {
        throw new Error(
            "Journey setup requires Kingsmead School, LAESTAB 860/4070, " +
            `found LAESTAB "${laestab || "none"}". ` +
            "Sign in as Kingsmead School, then refresh the cookie"
        );
    }

    console.log("Journey organisation validation passed");

    validateStorageBrowserGrant(BASE_URL);

    console.log(
        `Loading test data for ${workload.windows.join(", ")}. ` +
        "This can take several minutes."
    );

    const pupilsByWindow: Partial<Record<WindowKey, Pupil[]>> = {};

    /*
     * Only the windows the selected journeys use. A run
     * that avoids KS2 does not need KS2 pupil data.
     */
    for (const key of workload.windows) {
        const windowStarted = Date.now();

        console.log(`${key}: finding the newest release in admin storage...`);

        const blobs =
            resolveWindowBlobs(
                BASE_URL,
                WINDOW_PROFILES[key]
            );

        console.log(`${key}: downloading pupil data...`);

        const pupils =
            loadPupils(
                BASE_URL,
                key,
                blobs
            );

        console.log(
            `Loaded ${pupils.length} pupils for ${key} in ${secondsSince(windowStarted)} s`
        );

        if (pupils.length === 0) {
            throw new Error(
                `No pupils were returned for ${key}`
            );
        }

        pupilsByWindow[key] = pupils;
    }

    /*
     * After the pupil data: this signs in as the editor, and the
     * pupil data needs the admin storage endpoint.
     */
    if (workload.downloadTargets !== undefined) {
        validateDownloadTargets(workload.downloadTargets);
    }

    console.log(
        `Setup complete in ${secondsSince(setupStarted)} s. Starting journeys.`
    );

    return {
        pupilsByWindow,
        runId,
    };
}

export default function (
    data: TestData
): void {
    setRunId(data.runId);
    resetPagePauseTracking();

    const iteration =
        exec.scenario.iterationInTest;

    const config =
        workload.journeyFor(iteration);

    /*
     * Tag every metric from this iteration, including
     * authentication, so results and thresholds can be
     * read per journey.
     */
    exec.vu.metrics.tags.journey =
        config.id;

    exec.vu.metrics.tags.journey_type =
        config.journeyType;

    exec.vu.metrics.tags.window =
        windowOf(config);

    startJourneyContext(
        config.id,
        windowOf(config),
        iteration
    );

    /*
     * Set once a window is known and once runJourney
     * returns a reference. The catch block uses them to
     * clean up a request that a failed run left behind.
     * If runJourney throws before it returns, no reference
     * is known and nothing is cleaned up.
     */
    let windowId: string | undefined;
    let requestReference: string | undefined;
    let cleanedUp = false;

    /*
     * Authentication and pupil selection are inside the
     * try block. A throw there must still record a failed
     * journey, or an aborted iteration counts as a pass.
     */
    try {
        /*
         * setup() authentication is not sufficient for
         * journey VUs. Each VU establishes its own editor
         * session before making journey requests.
         */
        authenticate(
            BASE_URL,
            "editor",
            authentication
        );

        const profile =
            windowProfileFor(
                config.window
            );

        windowId =
            profile.windowId;

        console.log(
            `Journey: ${config.journeyType} - ${config.reason}`
        );

        /*
         * Journeys may restrict the pupils they use. The
         * filter is applied before choosing by iteration.
         */
        const windowPupils =
            data.pupilsByWindow[profile.key];

        if (!windowPupils) {
            throw new Error(
                `No pupils were loaded for ${profile.key}`
            );
        }

        const pupils =
            config.pupilFilter
                ? windowPupils.filter(
                    config.pupilFilter
                )
                : windowPupils;

        /*
         * Regression uses pupil index 0 for every journey,
         * matching each journey's solo run.
         */
        const pupilIteration =
            workload.pupilIterationFor(iteration);

        /*
         * Only journeys with a pupil search select a pupil.
         */
        const pupil =
            config.pupilSearch
                ? getPupilForCurrentIteration(
                    pupils,
                    pupilIteration
                )
                : undefined;

        /*
         * The pupil id only. Names and dates of birth are
         * personal data and must not reach the logs.
         */
        if (pupil) {
            console.log(
                `Using pupil ${pupil.id}`
            );
        }

        const secondPupil =
            config.secondPupilSearch
                ? getSecondPupilForCurrentIteration(
                    pupils,
                    pupilIteration
                )
                : undefined;

        if (secondPupil) {
            console.log(
                `Using second pupil ${secondPupil.id}`
            );
        }

        const journeyStarted = Date.now();

        const result =
            runJourney({
                baseUrl:
                    BASE_URL,

                profile,

                pupil,

                secondPupil,

                iteration,

                evidenceFile,

                config,
            });

        requestReference =
            result.referenceNumber;

        setJourneyReference(
            result.referenceNumber
        );

        const journeyElapsedMs =
            Date.now() - journeyStarted;

        console.log(
            `Completed (${result.completion}): ` +
            `reference ${result.referenceNumber}`
        );

        /*
         * Every journey's request is withdrawn after
         * submission, so repeated runs do not accumulate
         * requests in the application.
         */
        cleanupRequest({
            baseUrl:
                BASE_URL,

            windowId:
                profile.windowId,

            requestReferenceNumber:
                result.referenceNumber,
        });

        cleanedUp = true;

        console.log(
            `Cleaned up request ${result.referenceNumber}`
        );

        const pauseMs =
            pagePauseMsInJourney();

        journeyDuration.add(journeyElapsedMs);
        journeyPauseDuration.add(pauseMs);
        journeyActiveDuration.add(
            Math.max(0, journeyElapsedMs - pauseMs)
        );
        journeysCompleted.add(1);
        journeyCompletion.add(true);
    } catch (error) {
        journeyCompletion.add(false);

        /*
         * Read before the cleanup below: its requests would
         * replace the step and the recorded failure. A throw
         * that no assertion recorded, such as a sign-in or
         * test-data error, counts as "other".
         */
        const failure = takeFailure();
        const reason = failure?.reason ?? "other";

        journeyFailures.add(1, { reason, journey: config.id });

        console.log(
            `Journey failed: reason=${reason}, ` +
            contextText(failure?.step ?? currentStep()) +
            (failure !== undefined && failure.detail !== ""
                ? `, ${failure.detail}`
                : "")
        );

        /*
         * Best-effort cleanup. The original error is
         * rethrown, so a cleanup failure here is only logged.
         */
        if (
            requestReference !== undefined &&
            windowId !== undefined &&
            !cleanedUp
        ) {
            try {
                cleanupRequest({
                    baseUrl:
                        BASE_URL,

                    windowId,

                    requestReferenceNumber:
                        requestReference,
                });

                console.log(
                    `Cleaned up request ${requestReference} after a failure`
                );
            } catch {
                console.log(
                    `Cleanup failed for request ${requestReference}; ` +
                    "remove it by hand in the application"
                );
            }
        }

        if (workload.profile === "sequential") {
            sleep(workload.pauseSeconds);
        }

        throw error;
    }

    sleep(workload.pauseSeconds);
}

/*
 * The downloads scenario of PROFILE=load, which runs beside
 * the journeys when DOWNLOAD_RATE_PER_MINUTE is set.
 */
export function downloads(): void {
    const targets = workload.downloadTargets;

    if (targets === undefined || targets.length === 0) {
        throw new Error("The downloads scenario has no download targets");
    }

    const { target, fileIndex } =
        downloadFor(targets, exec.scenario.iterationInTest);

    runDownload(target, fileIndex);
}

/*
 * setup_data holds the pupil lists, which are personal
 * data. The report copies only the run ID and the metrics.
 */
export function handleSummary(
    data: SummaryData & {
        setup_data?: { runId?: string };
    }
): Record<string, string> {
    const runId = reportRunId(data.setup_data?.runId);

    const downloadKinds = workload.downloadTargets === undefined
        ? undefined
        : selectedDownloadKinds(workload.downloadTargets);

    return summaryOutputs(
        runId,
        workload.profile,
        workload.describe(),
        data,
        downloadKinds
    );
}