export const BASE_URL =
    __ENV.BASE_URL ??
    "http://localhost:8080";

/**
 * Returns an environment variable, or undefined when it
 * is unset or empty.
 */
export function env(name: string): string | undefined {
    const value: string | undefined = __ENV[name];

    return value === undefined || value === ""
        ? undefined
        : value;
}
