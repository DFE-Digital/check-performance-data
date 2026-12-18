import exec from "k6/execution";

import type {
    FailureReason,
} from "./failure-reasons.ts";

/*
 * What the current VU is doing, for failure and slow-response
 * log lines. Each VU has its own copy of this module.
 *
 * Holds ids and reference numbers only, never pupil data.
 */
interface JourneyContext {
    journey: string;
    window: string;
    iteration: number;
    reference?: string;
}

export interface RecordedFailure {
    reason: FailureReason;
    step: string;
    detail: string;
}

let journeyContext: JourneyContext | undefined;
let lastStep = "none";
let failure: RecordedFailure | undefined;

export function startJourneyContext(
    journey: string,
    window: string,
    iteration: number
): void {
    journeyContext = { journey, window, iteration };
    lastStep = "none";
    failure = undefined;
}

export function setJourneyReference(reference: string): void {
    if (journeyContext !== undefined) {
        journeyContext.reference = reference;
    }
}

/* Called before each request with its transaction tag. */
export function recordStep(step: string | undefined): void {
    lastStep = step ?? "untagged";
}

export function currentStep(): string {
    return lastStep;
}

/* Called by an assertion just before it fails the iteration. */
export function recordFailure(
    reason: FailureReason,
    detail: string
): void {
    failure = { reason, step: lastStep, detail };
}

/* Returns the recorded failure once, then forgets it. */
export function takeFailure(): RecordedFailure | undefined {
    const recorded = failure;
    failure = undefined;
    return recorded;
}

function vuId(): string {
    try {
        return String(exec.vu.idInTest);
    } catch {
        return "setup";
    }
}

/*
 * UTC time, VU, step and, inside a journey, the journey id,
 * window, iteration and request reference. App logs use UTC,
 * so the time lines a k6 failure up with the app logs.
 */
export function contextText(step: string = lastStep): string {
    const parts = [`utc=${new Date().toISOString()}`];

    if (journeyContext !== undefined) {
        parts.push(
            `journey=${journeyContext.journey}`,
            `window=${journeyContext.window}`,
            `iteration=${journeyContext.iteration}`
        );
    }

    parts.push(`vu=${vuId()}`, `step=${step}`);

    if (journeyContext?.reference !== undefined) {
        parts.push(`reference=${journeyContext.reference}`);
    }

    return parts.join(", ");
}
