import type {
    Options,
} from "k6/options";

import {
    assertScenarios,
    durationFrom,
    expectedArrivalCount,
    positiveInteger,
    vuPool,
} from "./workload-config.ts";

import type {
    ScenarioFields,
} from "./workload-config.ts";

import type {
    JourneyConfig,
} from "../types/journey-config.ts";

import type {
    WindowKey,
} from "../types/window.ts";

import {
    BASE_URL,
    env,
} from "./config.ts";

import {
    DOWNLOAD_BASELINE_VARIABLES,
    DOWNLOAD_TARGET_VARIABLES,
    describeTargets,
    downloadThresholds,
    minimumDownloadCount,
    minimumDownloadLabel,
    resolveDownloadTargets,
} from "./downloads.ts";

import type {
    DownloadTarget,
} from "./downloads.ts";

import {
    buildSchedule,
    defaultLoadWeights,
    findJourney,
    isAddPupil,
    isResultsEnquiry,
    journeysInWindows,
    parseJourneyWeights,
    windowOf,
} from "./journey-selection.ts";

import {
    resolveWindowKeys,
} from "./window-selection.ts";

import {
    failureThresholds,
} from "./failure-reasons.ts";

import {
    resolvePagePause,
} from "./page-pause.ts";

import {
    windowProfileFor,
} from "./windows.ts";

import type {
    PagePause,
} from "./page-pause.ts";

/*
 * Profiles and their execution model. The profile is
 * chosen with PROFILE. All checks run at init, before
 * any request is sent.
 */
export const PROFILES = [
    "smoke",
    "regression",
    "single",
    "sequential",
    "concurrent",
    "load",
] as const;

export type ProfileName =
    (typeof PROFILES)[number];

type FixedProfile =
    "smoke" | "regression" | "single";

/* Journey run by PROFILE=smoke. */
const SMOKE_JOURNEY_ID = "ks4-remove-pupil-died";

/*
 * PROVISIONAL response-time threshold, p(95) in ms, for
 * the submit and cleanup transactions. This is a
 * placeholder for review, not an agreed SLO.
 */
const PROVISIONAL_P95_MS = 1000;

/* Add Pupil surnames use 26^3 values per RUN_ID. */
const ADD_PUPIL_ITERATIONS_PER_RUN = 26 ** 3;

const SUBMIT_TRANSACTIONS = [
    "summary-page",
    "submit-amendment-request",
    "confirmation-page",
];

/* Transactions of the cleanup journey, run after amendments. */
const CLEANUP_TRANSACTIONS = [
    "amendment-requests-page",
    "cleanup-request-confirmation-page",
    "cleanup-request-submit",
    "cleanup-request-result-page",
];

/* Variables that add a download scenario to PROFILE=load. */
const MIXED_DOWNLOAD_VARIABLES = [
    "DOWNLOAD_RATE_PER_MINUTE",
    "DOWNLOAD_PREALLOCATED_VUS",
    "DOWNLOAD_MAX_VUS",
    "DOWNLOAD_MIN_COMPLETED",
    "ZIP_P95_THRESHOLD_MS",
    "CSV_P95_THRESHOLD_MS",
    ...DOWNLOAD_TARGET_VARIABLES,
];

/* Download variables belong to tests/downloads.ts or its mixed-load scenario. */
const DOWNLOAD_ONLY_VARIABLES = [
    "DOWNLOAD_DURATION",
    "DOWNLOAD_PEAK_RATE_PER_MINUTE",
    "DOWNLOAD_RAMP_DURATION",
    "DOWNLOAD_HOLD_DURATION",
    ...DOWNLOAD_BASELINE_VARIABLES,
];

/* Variables that only PROFILE=load reads. */
const LOAD_ONLY_VARIABLES = [
    "LOAD_RATE_PER_MINUTE",
    "LOAD_DURATION",
    "LOAD_PREALLOCATED_VUS",
    "LOAD_MAX_VUS",
    ...MIXED_DOWNLOAD_VARIABLES,
];

const CONCURRENT_ONLY_VARIABLES = [
    "CONCURRENT_ITERATIONS",
];

export interface Workload {
    profile: ProfileName;

    pauseSeconds: number;

    pagePause: PagePause;

    /* Windows the run uses. setup() loads pupils only for these. */
    windows: WindowKey[];

    options: Options;

    /* Returns the journey for an iteration. */
    journeyFor(iteration: number): JourneyConfig;

    /* Returns the pupil iteration index for an iteration. */
    pupilIterationFor(iteration: number): number;

    /* Files that the mixed-load download scenario fetches, in turn. */
    downloadTargets?: DownloadTarget[];

    /*
     * Fails when the command line has replaced the
     * scenarios (for example --vus or --iterations).
     * Called from setup(), before any request.
     */
    assertExecutionModel(): void;

    /* Lines printed from setup() to describe the run. */
    describe(): string[];
}

function isProfile(value: string): value is ProfileName {
    return (PROFILES as readonly string[]).includes(value);
}

/**
 * Returns the profile. Without PROFILE, JOURNEY=all
 * means regression and any other JOURNEY means single.
 */
function resolveProfile(): ProfileName {
    const requested = env("PROFILE");
    const journey = env("JOURNEY");

    if (requested === undefined) {
        if (journey === undefined) {
            throw new Error(
                "PROFILE is required: smoke, regression, single, sequential, concurrent or load. " +
                "Example: -e PROFILE=smoke"
            );
        }

        return journey === "all"
            ? "regression"
            : "single";
    }

    if (!isProfile(requested)) {
        throw new Error(
            `Unknown PROFILE "${requested}". ` +
            "Use smoke, regression, single, sequential, concurrent or load."
        );
    }

    return requested;
}

/**
 * Checks that JOURNEY matches the profile.
 */
function checkJourneyVariable(
    profile: ProfileName,
    journey: string | undefined
): void {
    if (
        profile === "smoke" ||
        profile === "load" ||
        profile === "sequential" ||
        profile === "concurrent"
    ) {
        if (journey !== undefined) {
            throw new Error(
                `JOURNEY is not used by PROFILE=${profile}. ` +
                "Remove it, or use PROFILE=single with JOURNEY=<id>."
            );
        }

        return;
    }

    if (profile === "single") {
        if (journey === undefined) {
            throw new Error(
                "PROFILE=single requires JOURNEY=<id>. " +
                "Example: -e PROFILE=single -e JOURNEY=ks4-remove-pupil-died"
            );
        }

        if (journey === "all") {
            throw new Error(
                "JOURNEY=all requires PROFILE=regression"
            );
        }

        return;
    }

    if (journey !== undefined && journey !== "all") {
        throw new Error(
            "PROFILE=regression runs every journey. " +
            "Use PROFILE=single to run one journey by id."
        );
    }
}

/**
 * Rejects profile-specific variables when another profile
 * is active, so they cannot be set by accident.
 */
function rejectProfileVariables(
    profile: ProfileName
): void {
    if (
        (profile === "smoke" || profile === "single") &&
        env("JOURNEY_WINDOWS") !== undefined
    ) {
        throw new Error(
            `JOURNEY_WINDOWS is not used by PROFILE=${profile}. ` +
            "Use PROFILE=regression, sequential, concurrent or load."
        );
    }

    for (const name of ["SEQUENTIAL_ITERATIONS", "SEQUENTIAL_PAUSE_SECONDS"]) {
        if (profile !== "sequential" && env(name) !== undefined) {
            throw new Error(`${name} is only used by PROFILE=sequential`);
        }
    }

    if (
        profile !== "load" &&
        profile !== "sequential" &&
        profile !== "concurrent" &&
        env("JOURNEY_WEIGHTS") !== undefined
    ) {
        throw new Error(
            "JOURNEY_WEIGHTS is only used by PROFILE=load, PROFILE=sequential or PROFILE=concurrent"
        );
    }

    if (profile !== "concurrent") {
        for (const name of CONCURRENT_ONLY_VARIABLES) {
            if (env(name) !== undefined) {
                throw new Error(
                    `${name} is only used by PROFILE=concurrent`
                );
            }
        }
    }

    if (profile === "load") {
        for (const name of DOWNLOAD_ONLY_VARIABLES) {
            if (env(name) !== undefined) {
                throw new Error(
                    `${name} is only used by tests/downloads.ts, not PROFILE=load in tests/journey.ts`
                );
            }
        }

        return;
    }

    for (const name of DOWNLOAD_ONLY_VARIABLES) {
        if (env(name) !== undefined) {
            throw new Error(
                `${name} is only used by a download profile in tests/downloads.ts`
            );
        }
    }

    for (const name of LOAD_ONLY_VARIABLES) {
        if (env(name) !== undefined) {
            throw new Error(
                `${name} is only used by PROFILE=load`
            );
        }
    }
}

/**
 * Thresholds shared by every profile. Fixed profiles add
 * an exact completion count.
 */
function thresholdsFor(
    expectedCompletions: number | undefined,
    journeys: readonly JourneyConfig[]
): Record<string, string[]> {
    const thresholds: Record<string, string[]> = {
        checks: ["rate==1"],
        http_req_failed: ["rate==0"],
        journey_completion: ["rate==1"],
        ...failureThresholds(journeys.map((journey) => journey.id)),
    };

    if (expectedCompletions !== undefined) {
        thresholds.journeys_completed = [
            `count==${expectedCompletions}`,
        ];
    }

    const transactions = [...SUBMIT_TRANSACTIONS, ...CLEANUP_TRANSACTIONS];

    for (const transaction of transactions) {
        thresholds[
            `http_req_duration{transaction:${transaction}}`
        ] = [`p(95)<${PROVISIONAL_P95_MS}`];
    }

    return thresholds;
}

/**
 * Returns the distinct windows of the given journeys.
 */
function windowsOf(
    journeys: JourneyConfig[]
): WindowKey[] {
    return [...new Set(journeys.map(windowOf))];
}

/* k6 gives running iterations this long to finish after a scenario ends. */
const DEFAULT_GRACEFUL_STOP_SECONDS = 30;

/* Time allowed for the requests of one journey and its cleanup. */
const JOURNEY_REQUEST_ALLOWANCE_SECONDS = 60;

/**
 * Counts the page pauses in one journey. Each count matches
 * a pauseForPage() call in journeys/. Update both together.
 */
function pagePausesIn(
    journey: JourneyConfig
): number {
    let pauses: number;

    if (journey.journeyType === "ResultsEnquiry") {
        pauses = 2;
    } else {
        /* A window without a What to change page skips its POST. */
        pauses = windowProfileFor(journey.window).whatToChangeHeading
            ? 3
            : 2;
    }

    for (const step of [...(journey.preSteps ?? []), ...journey.steps]) {
        pauses += step.uploadEvidence ? 3 : 2;
    }

    if (journey.pupilSearch) {
        pauses += 2;
    }

    if (journey.secondPupilSearch) {
        pauses += 1;
    }

    pauses += journey.completion === "submit" ? 2 : 3;

    return pauses;
}

function longestPauseSeconds(
    journeys: readonly JourneyConfig[],
    pagePause: PagePause
): number {
    return Math.max(0, ...journeys.map(pagePausesIn)) *
        pagePause.maxSeconds;
}

/**
 * Fails at init when the page pauses alone would pass the
 * profile's maxDuration, so k6 would stop the run early.
 */
function checkPausesFit(
    pauseSeconds: number,
    limitSeconds: number,
    profile: ProfileName
): void {
    if (pauseSeconds > limitSeconds) {
        throw new Error(
            `PAGE_PAUSE_SECONDS adds about ${Math.ceil(pauseSeconds / 60)} minutes ` +
            `of page pauses, but PROFILE=${profile} stops after ${limitSeconds / 60} minutes. ` +
            "Lower PAGE_PAUSE_SECONDS or run fewer journeys."
        );
    }
}

/**
 * Builds a fixed profile: smoke, regression or single.
 * Each iteration runs the journey at its index, once.
 */
function fixedWorkload(
    profile: FixedProfile,
    journeys: JourneyConfig[],
    pagePause: PagePause
): Workload {
    const iterations = journeys.length;

    /* One VU runs the journeys one after another, so the pauses add up. */
    checkPausesFit(
        journeys.reduce((total, journey) => total + pagePausesIn(journey), 0) *
            pagePause.maxSeconds,
        profile === "regression" ? 2 * 60 * 60 : 30 * 60,
        profile
    );

    const expectedScenarios: Record<string, ScenarioFields> = {
        [profile]: {
            executor: "shared-iterations",
            vus: 1,
            iterations,
            maxDuration:
                profile === "regression"
                    ? "2h"
                    : "30m",
        },
    };

    const options: Options = {
        scenarios:
            expectedScenarios as unknown as NonNullable<Options["scenarios"]>,

        thresholds:
            thresholdsFor(
                iterations,
                journeys
            ),
    };

    return {
        profile,

        pauseSeconds: 1,
        pagePause,

        windows: windowsOf(journeys),

        options,

        journeyFor(iteration) {
            const journey = journeys[iteration];

            if (!journey) {
                throw new Error(
                    `No journey for iteration ${iteration}`
                );
            }

            return journey;
        },

        /*
         * Regression keeps pupil index 0 for every
         * journey, as each journey did in its solo run.
         */
        pupilIterationFor(iteration) {
            return profile === "regression"
                ? 0
                : iteration;
        },

        assertExecutionModel() {
            assertScenarios(expectedScenarios);
        },

        describe() {
            return [
                `Profile: ${profile}`,
                `Iterations: ${iterations}`,
                `Expected completions: ${iterations}`,
                `Journey windows: ${windowsOf(journeys).join(", ")}`,
                `Page pause: ${pagePause.text}s`,
            ];
        },
    };
}

function sequentialWorkload(
    pagePause: PagePause
): Workload {
    const iterations = positiveInteger("SEQUENTIAL_ITERATIONS", "sequential");
    const pauseText = env("SEQUENTIAL_PAUSE_SECONDS");
    const pauseSeconds = Number(pauseText);

    if (pauseText === undefined || pauseText.trim() === "" || !Number.isFinite(pauseSeconds) || pauseSeconds < 0) {
        throw new Error("SEQUENTIAL_PAUSE_SECONDS is required and must be a finite number of at least 0");
    }

    const windows = resolveWindowKeys("JOURNEY_WINDOWS");
    const weightsText = env("JOURNEY_WEIGHTS");
    const weights = weightsText === undefined
        ? defaultLoadWeights(windows)
        : parseJourneyWeights(weightsText, windows);
    const schedule = buildSchedule(weights, windows);
    const mix = journeysInWindows(windows).filter(
        (journey) => (weights[journey.id] ?? 0) > 0
    );

    let sequentialPauses = 0;

    for (let iteration = 0; iteration < iterations; iteration++) {
        sequentialPauses += pagePausesIn(schedule[iteration % schedule.length]!);
    }

    checkPausesFit(
        sequentialPauses * pagePause.maxSeconds,
        2 * 60 * 60,
        "sequential"
    );

    if (mix.some(isAddPupil) && iterations > ADD_PUPIL_ITERATIONS_PER_RUN) {
        throw new Error(`Add Pupil allows at most ${ADD_PUPIL_ITERATIONS_PER_RUN} iterations per RUN_ID`);
    }

    const expectedScenarios: Record<string, ScenarioFields> = {
        sequential: {
            executor: "shared-iterations",
            vus: 1,
            iterations,
            maxDuration: "2h",
        },
    };

    return {
        profile: "sequential",
        pauseSeconds,
        pagePause,
        windows: windowsOf(schedule),
        options: {
            scenarios: expectedScenarios as unknown as NonNullable<Options["scenarios"]>,
            thresholds: thresholdsFor(iterations, mix),
        },
        journeyFor(iteration) {
            return schedule[iteration % schedule.length]!;
        },
        pupilIterationFor(iteration) {
            return iteration;
        },
        assertExecutionModel() {
            assertScenarios(expectedScenarios);
        },
        describe() {
            return [
                "Profile: sequential",
                "Virtual users: 1",
                `Iterations: ${iterations}`,
                `Expected completions: ${iterations}`,
                `Pause between journeys: ${pauseSeconds}s`,
                "Maximum duration: 2h (including pauses)",
                `Journey windows: ${windows.join(", ")}`,
                `Page pause: ${pagePause.text}s`,
                ...mix.map((journey) => `  ${journey.id}: weight ${weights[journey.id] ?? 0}`),
                "Default mix is PROVISIONAL unless JOURNEY_WEIGHTS is set.",
            ];
        },
    };
}

/**
 * Builds PROFILE=concurrent. Each VU runs one journey
 * iteration, so the configured journeys start together.
 */
function concurrentWorkload(
    pagePause: PagePause
): Workload {
    const iterations =
        positiveInteger("CONCURRENT_ITERATIONS", "concurrent");

    const windows = resolveWindowKeys("JOURNEY_WINDOWS");
    const weightsText = env("JOURNEY_WEIGHTS");
    const weights = weightsText === undefined
        ? defaultLoadWeights(windows)
        : parseJourneyWeights(weightsText, windows);
    const schedule = buildSchedule(weights, windows);
    const mix = journeysInWindows(windows).filter(
        (journey) => (weights[journey.id] ?? 0) > 0
    );

    /* Every VU runs one journey at the same time, so the longest one sets the time. */
    checkPausesFit(
        longestPauseSeconds(
            schedule.slice(0, Math.min(iterations, schedule.length)),
            pagePause
        ),
        2 * 60 * 60,
        "concurrent"
    );

    if (mix.some(isAddPupil) && iterations > ADD_PUPIL_ITERATIONS_PER_RUN) {
        throw new Error(`Add Pupil allows at most ${ADD_PUPIL_ITERATIONS_PER_RUN} iterations per RUN_ID`);
    }

    const expectedScenarios: Record<string, ScenarioFields> = {
        concurrent: {
            executor: "per-vu-iterations",
            vus: iterations,
            iterations: 1,
            maxDuration: "2h",
        },
    };

    const addPupilShare =
        schedule.filter(isAddPupil).length /
        schedule.length;

    const resultsEnquiryShare =
        schedule.filter(isResultsEnquiry).length /
        schedule.length;

    const mixLines = mix.map(
        (journey) =>
            `  ${journey.id}: weight ${weights[journey.id] ?? 0}`
    );

    return {
        profile: "concurrent",
        pauseSeconds: 1,
        pagePause,
        windows: windowsOf(schedule),
        options: {
            scenarios: expectedScenarios as unknown as NonNullable<Options["scenarios"]>,
            thresholds: thresholdsFor(iterations, mix),
        },
        journeyFor(iteration) {
            return schedule[iteration % schedule.length]!;
        },
        pupilIterationFor(iteration) {
            return iteration;
        },
        assertExecutionModel() {
            assertScenarios(expectedScenarios);
        },
        describe() {
            return [
                "Profile: concurrent",
                `Concurrent iterations: ${iterations}`,
                `Virtual users: ${iterations} (one iteration per VU)`,
                `Expected completions: ${iterations}`,
                "Maximum duration: 2h",
                `Journey windows: ${windows.join(", ")}`,
                `Page pause: ${pagePause.text}s`,
                `Journey mix (${schedule.length} schedule slots):`,
                ...mixLines,
                `Expected ks4-add-pupil iterations: about ${Math.round(iterations * addPupilShare)}`,
                `Expected results enquiry iterations: about ${Math.round(iterations * resultsEnquiryShare)}`,
                "Default mix is PROVISIONAL unless JOURNEY_WEIGHTS is set.",
            ];
        },
    };
}

/**
 * Returns the optional download scenario of PROFILE=load.
 * It runs beside the journeys, so downloads share the load
 * with amendments. DOWNLOAD_RATE_PER_MINUTE turns it on.
 */
function mixedDownloads(duration: string): {
    ratePerMinute: number;
    targets: DownloadTarget[];
    scenario: ScenarioFields;
} | undefined {
    if (env("DOWNLOAD_RATE_PER_MINUTE") === undefined) {
        for (const name of MIXED_DOWNLOAD_VARIABLES) {
            if (env(name) !== undefined) {
                throw new Error(
                    `${name} requires DOWNLOAD_RATE_PER_MINUTE`
                );
            }
        }

        return undefined;
    }

    const ratePerMinute = positiveInteger("DOWNLOAD_RATE_PER_MINUTE");
    const { preAllocatedVUs, maxVUs } = vuPool(
        "load",
        "DOWNLOAD_PREALLOCATED_VUS",
        "DOWNLOAD_MAX_VUS"
    );

    return {
        ratePerMinute,
        targets: resolveDownloadTargets(),
        scenario: {
            executor: "constant-arrival-rate",
            exec: "downloads",
            rate: ratePerMinute,
            timeUnit: "1m",
            duration,
            preAllocatedVUs,
            maxVUs,
        },
    };
}

/**
 * Builds PROFILE=load. It runs a weighted, deterministic
 * schedule at a constant arrival rate.
 */
function loadWorkload(
    pagePause: PagePause
): Workload {
    const ratePerMinute =
        positiveInteger("LOAD_RATE_PER_MINUTE");

    const duration =
        durationFrom("LOAD_DURATION");

    const preAllocatedVUs =
        positiveInteger("LOAD_PREALLOCATED_VUS");

    const maxVUs =
        positiveInteger("LOAD_MAX_VUS");

    if (preAllocatedVUs > maxVUs) {
        throw new Error(
            "LOAD_PREALLOCATED_VUS cannot exceed LOAD_MAX_VUS"
        );
    }

    const windows = resolveWindowKeys("JOURNEY_WINDOWS");
    const weightsText = env("JOURNEY_WEIGHTS");

    const weights =
        weightsText === undefined
            ? defaultLoadWeights(windows)
            : parseJourneyWeights(weightsText, windows);

    const schedule = buildSchedule(weights, windows);

    const mix = journeysInWindows(windows).filter(
        (journey) => (weights[journey.id] ?? 0) > 0
    );

    const expectedIterations =
        expectedArrivalCount(ratePerMinute, duration.seconds);

    /*
     * When LOAD_DURATION ends, k6 stops a running journey after
     * gracefulStop. A stopped journey skips its cleanup and leaves
     * its request behind. Page pauses make journeys longer than the
     * 30s default, so give the longest journey time to finish.
     */
    const gracefulStopSeconds =
        pagePause.maxSeconds === 0
            ? DEFAULT_GRACEFUL_STOP_SECONDS
            : Math.max(
                DEFAULT_GRACEFUL_STOP_SECONDS,
                Math.ceil(
                    longestPauseSeconds(schedule, pagePause) +
                    JOURNEY_REQUEST_ALLOWANCE_SECONDS
                )
            );

    if (
        mix.some(isAddPupil) &&
        expectedIterations > ADD_PUPIL_ITERATIONS_PER_RUN
    ) {
        throw new Error(
            `The run would start about ${expectedIterations} iterations, ` +
            `but Add Pupil surnames allow ${ADD_PUPIL_ITERATIONS_PER_RUN} per RUN_ID. ` +
            "Lower the rate or duration, or remove ks4-add-pupil from the mix."
        );
    }

    const downloads = mixedDownloads(duration.text);

    const mixedMinimum = downloads === undefined
        ? undefined
        : minimumDownloadCount(
            expectedArrivalCount(downloads.ratePerMinute, duration.seconds)
        );

    const expectedScenarios: Record<string, ScenarioFields> = {
        load: {
            executor: "constant-arrival-rate",
            rate: ratePerMinute,
            timeUnit: "1m",
            duration: duration.text,
            preAllocatedVUs,
            maxVUs,
            ...(pagePause.maxSeconds === 0
                ? {}
                : { gracefulStop: `${gracefulStopSeconds}s` }),
        },
        ...(downloads ? { downloads: downloads.scenario } : {}),
    };

    const options: Options = {
        scenarios:
            expectedScenarios as unknown as NonNullable<Options["scenarios"]>,

        thresholds: {
            ...thresholdsFor(undefined, mix),
            dropped_iterations: ["count==0"],
            ...(downloads
                ? downloadThresholds(
                    downloads.targets,
                    mixedMinimum?.value
                )
                : {}),
        },
    };

    const addPupilShare =
        schedule.filter(isAddPupil).length /
        schedule.length;

    const resultsEnquiryShare =
        schedule.filter(isResultsEnquiry).length /
        schedule.length;

    const mixLines = mix.map(
        (journey) =>
            `  ${journey.id}: weight ${weights[journey.id] ?? 0}`
    );

    const averagePauses =
        schedule.reduce(
            (total, journey) => total + pagePausesIn(journey),
            0
        ) / schedule.length;

    const estimatedMinimumVUs =
        pagePause.maxSeconds === 0
            ? 0
            : Math.ceil(
                ratePerMinute *
                averagePauses *
                pagePause.maxSeconds /
                60
            );

    return {
        profile: "load",

        pauseSeconds: 1,
        pagePause,

        windows: windowsOf(schedule),

        options,

        journeyFor(iteration) {
            return schedule[iteration % schedule.length]!;
        },

        pupilIterationFor(iteration) {
            return iteration;
        },

        ...(downloads ? { downloadTargets: downloads.targets } : {}),

        assertExecutionModel() {
            assertScenarios(expectedScenarios);
        },

        describe() {
            const downloadLines = downloads
                ? [
                    `Downloads: ${downloads.ratePerMinute} per minute beside the journeys`,
                    `Minimum downloads completed: ${mixedMinimum === undefined
                        ? "not configured"
                        : minimumDownloadLabel(mixedMinimum)}`,
                    ...describeTargets(downloads.targets),
                ]
                : ["Downloads: none (set DOWNLOAD_RATE_PER_MINUTE to add them)"];

            return [
                "Profile: load",
                `Rate: ${ratePerMinute} iterations per minute for ${duration.text}`,
                `Expected iterations: about ${expectedIterations}`,
                `Virtual users: pre-allocated ${preAllocatedVUs}, max ${maxVUs}`,
                `Journey windows: ${windows.join(", ")}`,
                `Page pause: ${pagePause.text}s`,
                estimatedMinimumVUs === 0
                    ? "Estimated minimum journey VUs: no page pause"
                    : `Estimated minimum journey VUs: ${estimatedMinimumVUs} (page pause only)`,
                `Journeys running at the end get ${gracefulStopSeconds}s to finish and clean up`,
                `Journey mix (${schedule.length} schedule slots):`,
                ...mixLines,
                `Expected ks4-add-pupil iterations: about ${Math.round(expectedIterations * addPupilShare)}`,
                `Expected results enquiry iterations: about ${Math.round(expectedIterations * resultsEnquiryShare)}`,
                "Default mix is PROVISIONAL unless JOURNEY_WEIGHTS is set.",
                ...downloadLines,
            ];
        },
    };
}

/**
 * Resolves the profile from the environment. Throws on
 * any invalid configuration. Call at init, so the run
 * stops before any request is sent.
 */
export function resolveWorkload(): Workload {
    if (!/^https?:\/\/[^/\s]+/.test(BASE_URL)) {
        throw new Error(
            `BASE_URL must be an http or https URL, got "${BASE_URL}"`
        );
    }

    const profile = resolveProfile();
    const journey = env("JOURNEY");
    const pagePause = resolvePagePause();

    checkJourneyVariable(profile, journey);
    rejectProfileVariables(profile);

    switch (profile) {
        case "smoke":
            return fixedWorkload(
                "smoke",
                [findJourney(SMOKE_JOURNEY_ID)],
                pagePause
            );

        case "single":
            return fixedWorkload(
                "single",
                [findJourney(journey ?? "")],
                pagePause
            );

        case "regression": {
            const windows = resolveWindowKeys("JOURNEY_WINDOWS");
            return fixedWorkload(
                "regression",
                journeysInWindows(windows),
                pagePause
            );
        }

        case "sequential":
            return sequentialWorkload(pagePause);

        case "concurrent":
            return concurrentWorkload(pagePause);

        case "load":
            return loadWorkload(pagePause);
    }
}
