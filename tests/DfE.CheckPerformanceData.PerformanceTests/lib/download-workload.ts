import type {
    Options,
} from "k6/options";

import {
    BASE_URL,
    env,
} from "./config.ts";

import {
    describeTargets,
    downloadFor,
    downloadThresholds,
    expectedDownloadCount,
    minimumDownloadCount,
    minimumDownloadLabel,
    resolveDownloadTargets,
    selectedDownloadKinds,
    stressDownloadCount,
} from "./downloads.ts";

import type {
    DownloadKind,
    DownloadTarget,
} from "./downloads.ts";

import {
    assertScenarios,
    durationFrom,
    positiveInteger,
} from "./workload-config.ts";

import type {
    ScenarioFields,
} from "./workload-config.ts";

/*
 * Profiles of tests/downloads.ts. Downloads only read data,
 * so no profile needs a RUN_ID or a cleanup step.
 */
export const DOWNLOAD_PROFILES = [
    "smoke",
    "load",
    "stress",
] as const;

export type DownloadProfileName =
    (typeof DOWNLOAD_PROFILES)[number];

const PROFILE_VARIABLES: Record<DownloadProfileName, string[]> = {
    smoke: [
        "ZIP_P95_THRESHOLD_MS",
        "CSV_P95_THRESHOLD_MS",
    ],
    load: [
        "DOWNLOAD_RATE_PER_MINUTE",
        "DOWNLOAD_DURATION",
        "DOWNLOAD_PREALLOCATED_VUS",
        "DOWNLOAD_MAX_VUS",
        "DOWNLOAD_MIN_COMPLETED",
        "ZIP_P95_THRESHOLD_MS",
        "CSV_P95_THRESHOLD_MS",
    ],
    stress: [
        "DOWNLOAD_PEAK_RATE_PER_MINUTE",
        "DOWNLOAD_RAMP_DURATION",
        "DOWNLOAD_HOLD_DURATION",
        "DOWNLOAD_PREALLOCATED_VUS",
        "DOWNLOAD_MAX_VUS",
        "DOWNLOAD_MIN_COMPLETED",
        "ZIP_P95_THRESHOLD_MS",
        "CSV_P95_THRESHOLD_MS",
    ],
};

/* Variables of tests/journey.ts that this script does not read. */
const JOURNEY_VARIABLES = [
    "JOURNEY",
    "JOURNEY_WEIGHTS",
    "SEQUENTIAL_ITERATIONS",
    "SEQUENTIAL_PAUSE_SECONDS",
    "CONCURRENT_ITERATIONS",
    "LOAD_RATE_PER_MINUTE",
    "LOAD_DURATION",
    "LOAD_PREALLOCATED_VUS",
    "LOAD_MAX_VUS",
];

export interface DownloadWorkload {
    profile: DownloadProfileName;

    options: Options;

    /* Returns the target and file index for an iteration. */
    downloadFor(iteration: number): { target: DownloadTarget; fileIndex: number };

    /* Download kinds included in this run. */
    downloadKinds: DownloadKind[];

    /* Fails when the command line has replaced the scenarios. */
    assertExecutionModel(): void;

    /* Lines printed from setup() to describe the run. */
    describe(): string[];
}

function resolveProfile(): DownloadProfileName {
    const requested = env("PROFILE");

    if (requested === undefined) {
        throw new Error(
            "PROFILE is required: smoke, load or stress. Example: -e PROFILE=smoke"
        );
    }

    if (!(DOWNLOAD_PROFILES as readonly string[]).includes(requested)) {
        throw new Error(
            `Unknown PROFILE "${requested}" for tests/downloads.ts. Use smoke, load or stress.`
        );
    }

    return requested as DownloadProfileName;
}

function rejectOtherVariables(profile: DownloadProfileName): void {
    for (const name of JOURNEY_VARIABLES) {
        if (env(name) !== undefined) {
            throw new Error(`${name} is not used by tests/downloads.ts`);
        }
    }

    const allowed = new Set(PROFILE_VARIABLES[profile]);

    for (const [other, names] of Object.entries(PROFILE_VARIABLES)) {
        for (const name of names) {
            if (!allowed.has(name) && env(name) !== undefined) {
                throw new Error(`${name} is only used by PROFILE=${other}`);
            }
        }
    }
}

function vuPool(profile: DownloadProfileName): {
    preAllocatedVUs: number;
    maxVUs: number;
} {
    const preAllocatedVUs = positiveInteger("DOWNLOAD_PREALLOCATED_VUS", profile);
    const maxVUs = positiveInteger("DOWNLOAD_MAX_VUS", profile);

    if (preAllocatedVUs > maxVUs) {
        throw new Error(
            "DOWNLOAD_PREALLOCATED_VUS cannot exceed DOWNLOAD_MAX_VUS"
        );
    }

    return { preAllocatedVUs, maxVUs };
}

/**
 * Resolves the download profile from the environment.
 * Throws on any invalid configuration. Call at init, so
 * the run stops before any request is sent.
 */
export function resolveDownloadWorkload(): DownloadWorkload {
    if (!/^https?:\/\/[^/\s]+/.test(BASE_URL)) {
        throw new Error(
            `BASE_URL must be an http or https URL, got "${BASE_URL}"`
        );
    }

    const profile = resolveProfile();

    rejectOtherVariables(profile);

    const targets = resolveDownloadTargets();

    const thresholds: Record<string, string[]> = {
        checks: ["rate==1"],
        http_req_failed: ["rate==0"],
    };

    let minimumCompleted: number | undefined;

    let scenario: ScenarioFields;

    /* Fields that assertScenarios() cannot compare, such as stages. */
    let unchecked: string[] = [];

    let settings: string[];

    switch (profile) {
        case "smoke": {
            scenario = {
                executor: "shared-iterations",
                vus: 1,
                iterations: targets.length,
                maxDuration: "10m",
            };

            minimumCompleted = targets.length;

            settings = [
                "Virtual users: 1",
                `Iterations: ${targets.length} (each target once)`,
            ];

            break;
        }

        case "load": {
            const ratePerMinute = positiveInteger("DOWNLOAD_RATE_PER_MINUTE", profile);
            const duration = durationFrom("DOWNLOAD_DURATION", profile);
            const pool = vuPool(profile);

            scenario = {
                executor: "constant-arrival-rate",
                rate: ratePerMinute,
                timeUnit: "1m",
                duration: duration.text,
                ...pool,
            };

            thresholds.dropped_iterations = ["count==0"];

            const expectedDownloads =
                expectedDownloadCount(ratePerMinute, duration.seconds);

            const minimumCompletedCount =
                minimumDownloadCount(expectedDownloads);

            minimumCompleted = minimumCompletedCount.value;

            settings = [
                `Rate: ${ratePerMinute} downloads per minute for ${duration.text}`,
                `Expected downloads: about ${expectedDownloads}`,
                `Minimum downloads completed: ${minimumDownloadLabel(minimumCompletedCount)}`,
                `Virtual users: pre-allocated ${pool.preAllocatedVUs}, max ${pool.maxVUs}`,
            ];

            break;
        }

        case "stress": {
            const peak = positiveInteger("DOWNLOAD_PEAK_RATE_PER_MINUTE", profile);
            const ramp = durationFrom("DOWNLOAD_RAMP_DURATION", profile);
            const hold = durationFrom("DOWNLOAD_HOLD_DURATION", profile);
            const pool = vuPool(profile);

            scenario = {
                executor: "ramping-arrival-rate",
                startRate: 0,
                timeUnit: "1m",
                stages: [
                    { target: peak, duration: ramp.text },
                    { target: peak, duration: hold.text },
                    { target: 0, duration: ramp.text },
                ],
                ...pool,
            };

            unchecked = ["stages"];

            thresholds.dropped_iterations = ["count==0"];

            const expectedDownloads =
                stressDownloadCount(peak, ramp.seconds, hold.seconds);

            if (expectedDownloads < 1) {
                throw new Error(
                    "The stress profile is expected to start at least one download"
                );
            }

            const minimumCompletedCount = minimumDownloadCount(expectedDownloads, true);

            minimumCompleted = minimumCompletedCount.value;

            settings = [
                `Expected downloads: about ${expectedDownloads}`,
                `Minimum downloads completed: ${minimumDownloadLabel(minimumCompletedCount)}`,
                `Rate: 0 to ${peak} downloads per minute over ${ramp.text}, ` +
                `hold for ${hold.text}, then down to 0 over ${ramp.text}`,
                `Virtual users: pre-allocated ${pool.preAllocatedVUs}, max ${pool.maxVUs}`,
                "A failed threshold here shows where the service stops coping.",
            ];

            break;
        }
    }

    Object.assign(
        thresholds,
        downloadThresholds(targets, minimumCompleted)
    );

    const expectedScenarios = { [profile]: scenario };

    const assertable = {
        [profile]: Object.fromEntries(
            Object.entries(scenario).filter(([key]) => !unchecked.includes(key))
        ),
    };

    return {
        profile,

        options: {
            scenarios:
                expectedScenarios as unknown as NonNullable<Options["scenarios"]>,
            thresholds,
        },

        downloadFor(iteration) {
            return downloadFor(targets, iteration);
        },

        downloadKinds: selectedDownloadKinds(targets),

        assertExecutionModel() {
            assertScenarios(assertable);
        },

        describe() {
            return [
                `Profile: ${profile} (downloads)`,
                ...settings,
                ...describeTargets(targets),
            ];
        },
    };
}
