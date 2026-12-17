import {
    sleep,
} from "k6";

import {
    env,
} from "./config.ts";

export interface PagePause {
    text: string;
    fixedSeconds: number;
    maxSeconds: number;
}

const MAX_PAGE_PAUSE_SECONDS = 300;

let pauseMsInJourney = 0;

export const PAGE_PAUSE =
    resolvePagePause();

export function resolvePagePause(): PagePause {
    const text = env("PAGE_PAUSE_SECONDS");

    if (text === undefined) {
        return {
            text: "0",
            fixedSeconds: 0,
            maxSeconds: 0,
        };
    }

    const fixedMatch =
        /^([0-9]+(?:\.[0-9]+)?)$/.exec(text);

    if (fixedMatch) {
        const fixed = Number(fixedMatch[1]);

        validatePagePauseValue(text, fixed);

        return {
            text,
            fixedSeconds: fixed,
            maxSeconds: fixed,
        };
    }

    const rangeMatch =
        /^([0-9]+(?:\.[0-9]+)?)-([0-9]+(?:\.[0-9]+)?)$/
            .exec(text);

    if (!rangeMatch) {
        throw invalidPagePause(text);
    }

    const minimum = Number(rangeMatch[1]);
    const maximum = Number(rangeMatch[2]);

    if (!Number.isFinite(minimum) || !Number.isFinite(maximum) ||
        minimum < 0 || minimum > maximum ||
        maximum > MAX_PAGE_PAUSE_SECONDS) {
        throw invalidPagePause(text);
    }

    return {
        text,
        fixedSeconds: minimum,
        maxSeconds: maximum,
    };
}

function validatePagePauseValue(
    text: string,
    value: number
): void {
    if (!Number.isFinite(value) ||
        value < 0 ||
        value > MAX_PAGE_PAUSE_SECONDS) {
        throw invalidPagePause(text);
    }
}

function invalidPagePause(text: string): Error {
    return new Error(
        `PAGE_PAUSE_SECONDS must be a number from 0 to ${MAX_PAGE_PAUSE_SECONDS}, ` +
        `or a range such as 3-8, got "${text}"`
    );
}

export function resetPagePauseTracking(): void {
    pauseMsInJourney = 0;
}

export function pauseForPage(
    pagePause: PagePause
): void {
    if (pagePause.maxSeconds === 0) {
        return;
    }

    const seconds =
        pagePause.fixedSeconds === pagePause.maxSeconds
            ? pagePause.fixedSeconds
            : pagePause.fixedSeconds +
                Math.random() *
                (pagePause.maxSeconds - pagePause.fixedSeconds);

    const milliseconds = seconds * 1000;

    sleep(seconds);
    pauseMsInJourney += milliseconds;
}

export function pagePauseMsInJourney(): number {
    return pauseMsInJourney;
}
