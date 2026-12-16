import exec from "k6/execution";

import { env } from "./config.ts";

export type ScenarioFields = Record<string, unknown>;

export function positiveInteger(name: string, profile: string = "load"): number {
    const text = env(name);

    if (text === undefined) {
        throw new Error(
            `${name} is required for PROFILE=${profile}`
        );
    }

    const value = Number(text);

    if (!Number.isInteger(value) || value < 1) {
        throw new Error(
            `${name} must be a whole number of at least 1, got "${text}"`
        );
    }

    return value;
}

export function vuPool(
    profile: string,
    preAllocatedName: string,
    maxName: string
): {
    preAllocatedVUs: number;
    maxVUs: number;
} {
    const preAllocatedVUs = positiveInteger(preAllocatedName, profile);
    const maxVUs = positiveInteger(maxName, profile);

    if (preAllocatedVUs > maxVUs) {
        throw new Error(
            `${preAllocatedName} cannot exceed ${maxName}`
        );
    }

    return { preAllocatedVUs, maxVUs };
}

export function expectedArrivalCount(
    ratePerMinute: number,
    durationSeconds: number
): number {
    return Math.ceil(ratePerMinute * durationSeconds / 60);
}

export function setupTimeout(): string {
    const text = env("SETUP_TIMEOUT") ?? "5m";

    if (!/^([1-9]\d*)([sm])$/.test(text)) {
        throw new Error(
            `SETUP_TIMEOUT must be a whole number greater than zero followed by s or m, got "${text}"`
        );
    }

    return text;
}

export function durationFrom(name: string, profile: string = "load"): {
    text: string;
    seconds: number;
} {
    const text = env(name);

    if (text === undefined) {
        throw new Error(
            `${name} is required for PROFILE=${profile}, for example 5m or 300s`
        );
    }

    const match = /^([1-9]\d*)([sm])$/.exec(text);

    if (!match) {
        throw new Error(
            `${name} must be a whole number greater than zero followed by s or m, got "${text}"`
        );
    }

    const amount = Number(match[1]);

    return {
        text,
        seconds:
            match[2] === "m"
                ? amount * 60
                : amount,
    };
}

function durationMs(text: string): number | undefined {
    const match =
        /^(?:(\d+(?:\.\d+)?)h)?(?:(\d+(?:\.\d+)?)m(?!s))?(?:(\d+(?:\.\d+)?)s)?(?:(\d+(?:\.\d+)?)ms)?$/
            .exec(text);

    if (!match || text === "") {
        return undefined;
    }

    const [, hours, minutes, seconds, millis] = match;

    return (
        Number(hours ?? 0) * 3_600_000 +
        Number(minutes ?? 0) * 60_000 +
        Number(seconds ?? 0) * 1_000 +
        Number(millis ?? 0)
    );
}

function sameDuration(actual: unknown, expected: unknown): boolean {
    if (typeof actual !== "string" || typeof expected !== "string") {
        return false;
    }

    const actualMs = durationMs(actual);

    return (
        actualMs !== undefined &&
        actualMs === durationMs(expected)
    );
}

const DURATION_FIELDS = new Set(["timeUnit", "duration"]);

export function assertScenarios(
    expected: Record<string, ScenarioFields>
): void {
    const actual = exec.test.options as unknown as {
        scenarios?: Record<string, ScenarioFields>;
    };

    const actualScenarios = actual.scenarios ?? {};

    if (actualScenarios.default !== undefined) {
        throw new Error(
            "The command line overrides the execution model " +
            "(--vus, --iterations, --duration or --stages). " +
            "Remove them; the PROFILE sets them."
        );
    }

    const expectedNames = Object.keys(expected).sort();
    const actualNames = Object.keys(actualScenarios).sort();

    if (expectedNames.join(",") !== actualNames.join(",")) {
        throw new Error(
            "The execution model does not match the profile. " +
            `Expected scenarios: ${expectedNames.join(", ")}; ` +
            `found: ${actualNames.join(", ")}`
        );
    }

    for (const name of expectedNames) {
        const fields = expected[name] ?? {};
        const scenario = actualScenarios[name] ?? {};

        for (const [key, value] of Object.entries(fields)) {
            if (key === "maxDuration" || key === "gracefulStop") {
                continue;
            }

            if (DURATION_FIELDS.has(key)) {
                if (sameDuration(scenario[key], value)) {
                    continue;
                }
            } else if (scenario[key] === value) {
                continue;
            }

            throw new Error(
                `The execution model does not match the profile: ` +
                `${name}.${key} is ${JSON.stringify(scenario[key])}, ` +
                `expected ${JSON.stringify(value)}`
            );
        }
    }
}
