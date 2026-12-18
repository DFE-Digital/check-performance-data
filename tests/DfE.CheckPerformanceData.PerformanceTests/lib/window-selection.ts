import {
    env,
} from "./config.ts";

import type {
    WindowKey,
} from "../types/window.ts";

export const ALL_WINDOWS: WindowKey[] = [
    "ks2",
    "ks4",
    "post16",
];

/**
 * Reads a comma-separated window setting.
 * The setting defaults to every window.
 */
export function resolveWindowKeys(
    name: "JOURNEY_WINDOWS" | "DOWNLOAD_WINDOWS"
): WindowKey[] {
    const text = env(name);

    if (text === undefined) {
        return [...ALL_WINDOWS];
    }

    const values = [...new Set(
        text.split(",").map((value) => value.trim())
    )];

    for (const value of values) {
        if (
            value === "" ||
            !(ALL_WINDOWS as readonly string[]).includes(value)
        ) {
            throw new Error(
                `${name} has an unknown value "${value}". ` +
                `Use a comma-separated list of: ${ALL_WINDOWS.join(", ")}`
            );
        }
    }

    return values as WindowKey[];
}
