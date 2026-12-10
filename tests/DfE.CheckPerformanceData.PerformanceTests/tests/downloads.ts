import exec from "k6/execution";

import {
    BASE_URL,
} from "../lib/config.ts";

import {
    resolveDownloadWorkload,
} from "../lib/download-workload.ts";

import {
    runDownload,
} from "../lib/downloads.ts";

import {
    summaryOutputs,
} from "../lib/report.ts";

import type {
    SummaryData,
} from "../lib/report.ts";

import {
    authentication,
    validateStorageBrowserGrant,
    validateAuthentication,
} from "../lib/auth.ts";

import {
    WINDOW_PROFILES,
} from "../lib/windows.ts";

import {
    chooseRunId,
    reportRunId,
} from "../lib/run-id.ts";

/*
 * k6 entry point for the Check your pupil data downloads.
 * Downloads only read data, so nothing is cleaned up.
 * RUN_ID only names the report.
 */
const workload = resolveDownloadWorkload();

export const options = {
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
    runId: string;
}

export function setup(): TestData {
    workload.assertExecutionModel();

    for (const line of workload.describe()) {
        console.log(line);
    }

    const runId = chooseRunId();

    console.log(`Run ID: ${runId}`);

    const firstWindow = workload.targetFor(0).target.window;

    if (firstWindow !== undefined) {
        try {
            validateAuthentication(
                BASE_URL,
                `/CheckYourPupilData/${WINDOW_PROFILES[firstWindow].windowId}`,
                "editor",
                authentication
            );
            console.log("Authentication validation passed");
            validateStorageBrowserGrant(BASE_URL);
        } catch (error) {
            console.log(
                `Authentication validation failed: ${
                    error instanceof Error ? error.message : String(error)
                }`
            );
            throw error;
        }
    }

    return { runId };
}

export default function (): void {
    const { target, fileIndex } =
        workload.targetFor(exec.scenario.iterationInTest);

    runDownload(target, fileIndex);
}

export function handleSummary(
    data: SummaryData & {
        setup_data?: { runId?: string };
    }
): Record<string, string> {
    const runId = reportRunId(data.setup_data?.runId);

    return summaryOutputs(
        runId,
        workload.profile,
        workload.describe(),
        data,
        workload.downloadKinds
    );
}
