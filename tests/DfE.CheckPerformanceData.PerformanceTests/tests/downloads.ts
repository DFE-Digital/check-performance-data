import exec from "k6/execution";

import {
    BASE_URL,
} from "../lib/config.ts";

import {
    resolveDownloadWorkload,
} from "../lib/download-workload.ts";

import {
    downloadBaselineMode,
    recordDownloadBaseline,
    resolveDownloadTargets,
    runDownload,
    validateBaselinePageCoverage,
    validateDownloadTargets,
} from "../lib/downloads.ts";

import type {
    DownloadBaseline,
} from "../lib/downloads.ts";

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
    authentication,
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

const baselineMode = downloadBaselineMode();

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
    runId: string;
    recordedBaseline?: DownloadBaseline;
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
        } catch (error) {
            console.log(
                `Authentication validation failed: ${
                    error instanceof Error ? error.message : String(error)
                }`
            );
            throw error;
        }
    }

    if (baselineMode.mode === "compare") {
        console.log(`Download baseline: compare with ${baselineMode.path}`);

        const windows = [...new Set(resolveDownloadTargets().map((target) => target.window))];
        validateBaselinePageCoverage(baselineMode.baseline, windows);
    }

    if (baselineMode.mode === "record") {
        const windows = [...new Set(resolveDownloadTargets().map((target) => target.window))];

        console.log(`Download baseline: record for ${windows.join(", ")}`);

        return { runId, recordedBaseline: recordDownloadBaseline(windows) };
    }

    validateDownloadTargets(resolveDownloadTargets());

    return { runId };
}

export default function (data: TestData): void {
    const { target, fileIndex } =
        workload.targetFor(exec.scenario.iterationInTest);

    runDownload(
        target,
        fileIndex,
        baselineMode.mode === "compare"
            ? baselineMode.baseline
            : data.recordedBaseline
    );
}

export function handleSummary(
    data: SummaryData & {
        setup_data?: TestData;
    }
): Record<string, string> {
    const runId = reportRunId(data.setup_data?.runId);

    const outputs = summaryOutputs(
        runId,
        workload.profile,
        workload.describe(),
        data,
        workload.downloadKinds
    );

    const recorded = data.setup_data?.recordedBaseline;

    if (recorded !== undefined) {
        const path = `reports/${runId}-download-baseline.json`;

        outputs[path] = JSON.stringify(recorded, null, 2);
        outputs.stdout += `Download baseline: ${path}\n`;
    }

    return outputs;
}
