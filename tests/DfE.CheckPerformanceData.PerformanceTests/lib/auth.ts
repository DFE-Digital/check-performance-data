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

    const match = /^https?:\/\/([^/]+)(\/[^?\s]*)?/i.exec(location);

    if (match !== null) {
        return `${match[1]!}${match[2] ?? "/"}`;
    }

    const path = /^([^?\s]+)/.exec(location);

    return path?.[1] ?? "none";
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
        const match = /^https?:\/\/([^/:\s]+)/i.exec(BASE_URL);

        if (match === null) {
            throw new Error("BASE_URL must be a valid http or https URL");
        }

        const host = match[1]!.toLowerCase();
        const isLocalHost =
            host === "localhost" ||
            host === "127.0.0.1" ||
            host === "::1" ||
            host === "host.docker.internal";

        if (!isLocalHost) {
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
        config.cookieValue ?? ""
    );
}

export const authentication = resolveAuthentication();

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
            ? "the external cookie is invalid or expired"
            : "the impersonation authentication failed";

        throw new Error(
            `Authentication failed: mode=${config.mode}, ` +
            `status=${response.status}, location=${safeRedirectLocation(location)}. ` +
            `${reason}. Refresh or replace AUTH_COOKIE_FILE.`
        );
    }
}

/**
 * Authenticates the current k6 execution context
 * against a development impersonation endpoint or an external application cookie.
 *
 * Cookie mode applies the external cookie once in setup and
 * once per k6 execution context. Impersonation is repeated
 * at the start of every iteration because k6 clears the VU
 * cookie jar between iterations.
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

        throw new Error(
            "Authentication failed: " +
            `role=${role}, ` +
            `status=${response.status}, ` +
            `location=${safeRedirectLocation(location)}`
        );
    }
}