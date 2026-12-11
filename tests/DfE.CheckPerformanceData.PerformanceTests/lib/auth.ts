import http from "k6/http";
import { CookieJar } from "k6/http";

import {
    BASE_URL,
    env,
} from "./config.ts";

export type AuthenticationRole =
    | "admin"
    | "editor";

export type AuthenticationMode =
    | "impersonate"
    | "cookie";

export interface AuthenticationConfig {
    mode: AuthenticationMode;
    cookieName: string;
    cookieValue: string | undefined;
}

export function safeRedirectLocation(location: string): string {
    if (location === "") {
        return "none";
    }

    const match = /^https?:\/\/([^/?#]+)(\/[^?#\s]*)?/i.exec(location);

    if (match !== null) {
        return `${match[1]!}${match[2] ?? "/"}`;
    }

    const path = /^([^?#\s]+)/.exec(location);

    return path?.[1] ?? "none";
}

function baseUrlHost(baseUrl: string): string | undefined {
    const match = /^https?:\/\/([^/\s]+)/i.exec(baseUrl);

    if (match === null) {
        return undefined;
    }

    const authority = match[1]!;

    if (authority.includes("@")) {
        return undefined;
    }

    if (authority.startsWith("[")) {
        const ipv6 = /^\[([^\]]+)\](?::\d+)?$/i.exec(authority);
        return ipv6?.[1]?.toLowerCase();
    }

    const host = authority.split(":", 1)[0]!;

    return host.toLowerCase();
}

function ipv4Octets(host: string): number[] | undefined {
    const parts = host.split(".");

    if (parts.length !== 4) {
        return undefined;
    }

    if (parts.some((part) => !/^\d{1,3}$/.test(part))) {
        return undefined;
    }

    const octets = parts.map((part) => Number(part));

    if (octets.some((octet) => octet > 255)) {
        return undefined;
    }

    return octets;
}

function isLocalHost(host: string): boolean {
    if (
        host === "localhost" ||
        host === "127.0.0.1" ||
        host === "::1" ||
        host === "host.docker.internal"
    ) {
        return true;
    }

    const octets = ipv4Octets(host);

    if (octets !== undefined) {
        if (octets[0] === 10) {
            return true;
        }

        if (octets[0] === 192 && octets[1] === 168) {
            return true;
        }

        if (
            octets[0] === 172 &&
            octets[1]! >= 16 &&
            octets[1]! <= 31
        ) {
            return true;
        }
    }

    if (!host.includes(".") && /^[a-z0-9-]+$/i.test(host)) {
        return true;
    }

    return false;
}

function cookieEnvironment(host: string): "development" | "qa" | "preproduction" | undefined {
    switch (host) {
        case "check-performance-data-development.test.teacherservices.cloud":
        case "development.check-performance-data.education.gov.uk":
            return "development";
        case "check-performance-data-qa.test.teacherservices.cloud":
        case "qa.check-performance-data.education.gov.uk":
            return "qa";
        case "check-performance-data-preproduction.teacherservices.cloud":
        case "preproduction.check-performance-data.education.gov.uk":
            return "preproduction";
        default:
            return undefined;
    }
}

function cookieOrigin(baseUrl: string): string {
    const match = /^(https?:\/\/[^/\s]+)/i.exec(baseUrl);

    if (match === null) {
        throw new Error("BASE_URL must be a valid http or https URL");
    }

    return match[1]!;
}

export function resolveAuthentication(): AuthenticationConfig {
    const modeValue = env("AUTH_MODE") ?? "impersonate";

    if (modeValue !== "impersonate" && modeValue !== "cookie") {
        throw new Error(
            `AUTH_MODE must be "impersonate" or "cookie", got "${modeValue}"`
        );
    }

    if (modeValue === "impersonate") {
        const host = baseUrlHost(BASE_URL);

        if (host === undefined) {
            throw new Error("BASE_URL must be a valid http or https URL");
        }

        if (!isLocalHost(host)) {
            throw new Error(
                "AUTH_MODE=impersonate is only allowed for local hosts; " +
                "use AUTH_MODE=cookie for an external environment"
            );
        }

        return {
            mode: modeValue,
            cookieName: "",
            cookieValue: undefined,
        };
    }

    if (!/^https:\/\/[^/\s]+/i.test(BASE_URL)) {
        throw new Error(
            "AUTH_MODE=cookie requires an HTTPS BASE_URL"
        );
    }

    const host = baseUrlHost(BASE_URL);

    if (host === undefined) {
        throw new Error("BASE_URL must be a valid HTTPS URL");
    }

    const hostEnvironment = cookieEnvironment(host);

    if (hostEnvironment === undefined) {
        throw new Error(
            "AUTH_MODE=cookie requires a known development, qa or preproduction host"
        );
    }

    const cookieName = env("AUTH_COOKIE_NAME") ?? ".AspNetCore.Cookies";

    if (cookieName.trim() === "" || /[;\u0000-\u0020\u007f]/.test(cookieName)) {
        throw new Error(
            "AUTH_COOKIE_NAME must be a valid, non-empty cookie name"
        );
    }

    let cookieValue = env("AUTH_COOKIE_VALUE");

    if (cookieValue === undefined) {
        const cookieFile = env("AUTH_COOKIE_FILE");

        if (cookieFile === undefined) {
            throw new Error(
                "AUTH_MODE=cookie requires AUTH_COOKIE_VALUE or AUTH_COOKIE_FILE"
            );
        }

        const isAbsolute =
            /^\/(?!\/)/.test(cookieFile) ||
            /^\\\\/.test(cookieFile) ||
            /^[A-Za-z]:[\\/]/.test(cookieFile);

        if (!isAbsolute) {
            throw new Error(
                "AUTH_COOKIE_FILE must be an absolute path"
            );
        }

        cookieValue = open(cookieFile).trim();
    }

    if (cookieValue === undefined || cookieValue === "") {
        throw new Error("The external authentication cookie is empty");
    }

    if (/[,;\u0000-\u001f\u007f]/.test(cookieValue)) {
        throw new Error("The external authentication cookie contains invalid characters");
    }

    if (cookieValue.length > 8192) {
        throw new Error("The external authentication cookie is unexpectedly long");
    }

    return {
        mode: modeValue,
        cookieName,
        cookieValue,
    };
}

function cookieFailureReason(status: number): string {
    if (status === 302 || status === 303) {
        return "the external cookie was not accepted or is expired";
    }

    if (status === 401 || status === 403) {
        return "the account is signed out or lacks access";
    }

    if (status === 404) {
        return "the protected page or window was not found";
    }

    if (status >= 500) {
        return "the target application or dependency failed";
    }

    if (status === 0) {
        return "the target could not be reached or timed out";
    }

    return "the protected page returned an unexpected response";
}

export function applyExternalCookie(
    baseUrl: string,
    config: AuthenticationConfig
): void {
    if (config.mode !== "cookie") return;

    const jar = http.cookieJar() as CookieJar;
    const origin = cookieOrigin(baseUrl);

    jar.set(
        origin,
        config.cookieName,
        config.cookieValue ?? "",
        { secure: true, http_only: true }
    );
}

export const authentication = resolveAuthentication();

export function validateStorageBrowserGrant(
    baseUrl: string
): void {
    const response = http.get(
        `${baseUrl}/admin/storage`,
        {
            redirects: 0,
            tags: {
                transaction: "validate-storage-browser-grant",
            },
        }
    );

    if (response.status === 200) {
        console.log("Storage browser grant validation passed");
        return;
    }

    const location =
        response.headers.Location ??
        response.headers.location ??
        "";

    throw new Error(
        `Storage browser grant validation failed: ` +
        `status=${response.status}, location=${safeRedirectLocation(location)}. ` +
        `Grant the storage-browser admin section to this account.`
    );
}

export function validateAuthentication(
    baseUrl: string,
    protectedPath: string,
    role: AuthenticationRole,
    config: AuthenticationConfig = authentication
): void {
    applyExternalCookie(baseUrl, config);

    if (config.mode === "impersonate") {
        authenticate(baseUrl, role, config);
    }

    const response = http.get(
        `${baseUrl}${protectedPath}`,
        {
            redirects: 0,
            tags: {
                transaction: "authenticate-protected-page",
            },
        }
    );

    if (response.status !== 200) {
        const location =
            response.headers.Location ??
            response.headers.location ??
            "";

        const reason = config.mode === "cookie"
            ? cookieFailureReason(response.status)
            : "impersonation authentication failed";

        const credentialAdvice = config.mode === "cookie"
            ? "Refresh AUTH_COOKIE_VALUE or replace AUTH_COOKIE_FILE"
            : "Check the impersonation role and target environment";

        throw new Error(
            `Authentication failed: mode=${config.mode}, ` +
            `status=${response.status}, location=${safeRedirectLocation(location)}. ` +
            `${reason}. ${credentialAdvice}.`
        );
    }
}

/**
 * Authenticates each iteration with an external cookie or a development impersonation endpoint.
 */
export function authenticate(
    baseUrl: string,
    role: AuthenticationRole,
    config: AuthenticationConfig = authentication
): void {
    if (config.mode === "cookie") {
        applyExternalCookie(baseUrl, config);
        return;
    }

    const response =
        http.get(
            `${baseUrl}/dev/impersonate/${role}`,
            {
                redirects: 0,

                tags: {
                    transaction:
                        `authenticate-${role}`,
                },
            }
        );

    if (
        response.status < 200 ||
        response.status >= 400
    ) {
        const location =
            response.headers.Location ??
            response.headers.location ??
            "";

        const reason = response.status >= 500
            ? "the target application or dependency failed"
            : response.status === 404
              ? "the impersonation target or window was not found"
              : "impersonation authentication failed";

        throw new Error(
            "Authentication failed: " +
            `mode=impersonate, role=${role}, ` +
            `status=${response.status}, ` +
            `location=${safeRedirectLocation(location)}. ${reason}. ` +
            "Check the impersonation role and target environment."
        );
    }
}