import exec from "k6/execution";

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

    return { runId };
}

export default function (): void {
    const { target, fileIndex } =
        workload.downloadFor(exec.scenario.iterationInTest);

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
