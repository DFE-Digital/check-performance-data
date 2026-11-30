import {
    check,
    fail,
} from "k6";

import exec from "k6/execution";

import http from "k6/http";

import type {
    Response,
} from "k6/http";

import {
    checkPage,
} from "./assertions.ts";

import {
    authenticate,
} from "./auth.ts";

import {
    BASE_URL,
    env,
} from "./config.ts";

import {
    csvDownloadDuration,
    downloadBytes,
    downloadsCompleted,
    downloadSuccess,
    zipDownloadDuration,
} from "./metrics.ts";

import {
    absoluteUrl,
    getPage,
} from "./navigation.ts";

import {
    WINDOW_PROFILES,
} from "./windows.ts";

import type {
    WindowKey,
} from "../types/window.ts";

/*
 * zip: "Download all CSV files as a ZIP file".
 * csv: one single-file CSV link from the same page.
 */
export const DOWNLOAD_KINDS = ["zip", "csv"] as const;

export type DownloadKind =
    (typeof DOWNLOAD_KINDS)[number];

export interface DownloadTarget {
    window: WindowKey;
    kind: DownloadKind;
}

export const DOWNLOAD_TRANSACTIONS: Record<DownloadKind, string> = {
    zip: "download-all-zip",
    csv: "download-single-csv",
};

/*
 * PROVISIONAL response-time threshold, p(95) in ms, for
 * the download transactions. Not an agreed SLO.
 */
const PROVISIONAL_DOWNLOAD_P95_MS = 2000;

const ZIP_LOCAL_HEADER_SIGNATURE = 0x04034b50;
const ZIP_CENTRAL_HEADER_SIGNATURE = 0x02014b50;
const ZIP_END_SIGNATURE = 0x06054b50;
const ZIP_END_RECORD_LENGTH = 22;
const ZIP_CENTRAL_HEADER_LENGTH = 46;

const ALL_WINDOWS = Object.keys(WINDOW_PROFILES) as WindowKey[];

/* Variables read by resolveDownloadTargets(). */
export const DOWNLOAD_TARGET_VARIABLES = [
    "DOWNLOAD_WINDOWS",
    "DOWNLOAD_KINDS",
];

function listFrom<T extends string>(
    name: string,
    allowed: readonly T[]
): T[] {
    const text = env(name);

    if (text === undefined) {
        return [...allowed];
    }

    const values = [...new Set(
        text.split(",").map((value) => value.trim())
    )];

    for (const value of values) {
        if (!(allowed as readonly string[]).includes(value)) {
            throw new Error(
                `${name} has an unknown value "${value}". ` +
                `Use a comma-separated list of: ${allowed.join(", ")}`
            );
        }
    }

    return values as T[];
}

/**
 * Returns every window and kind pair selected by
 * DOWNLOAD_WINDOWS and DOWNLOAD_KINDS. Both default to all.
 */
export function resolveDownloadTargets(): DownloadTarget[] {
    const windows = listFrom("DOWNLOAD_WINDOWS", ALL_WINDOWS);
    const kinds = listFrom("DOWNLOAD_KINDS", DOWNLOAD_KINDS);

    return kinds.flatMap((kind) =>
        windows.map((window) => ({ window, kind }))
    );
}

/**
 * Returns the target for an iteration, and which of the
 * page's single-file links a csv target downloads. The file
 * index moves on once per full cycle of the targets, so
 * every link is reached.
 */
export function downloadFor(
    targets: DownloadTarget[],
    iteration: number
): { target: DownloadTarget; fileIndex: number } {
    return {
        target: targets[iteration % targets.length]!,
        fileIndex: Math.floor(iteration / targets.length),
    };
}

export function downloadThresholds(
    targets: DownloadTarget[]
): Record<string, string[]> {
    const thresholds: Record<string, string[]> = {
        download_success: ["rate==1"],
    };

    for (const kind of new Set(targets.map((target) => target.kind))) {
        thresholds[
            `http_req_duration{transaction:${DOWNLOAD_TRANSACTIONS[kind]}}`
        ] = [`p(95)<${PROVISIONAL_DOWNLOAD_P95_MS}`];
    }

    return thresholds;
}

export function describeTargets(
    targets: DownloadTarget[]
): string[] {
    return [
        `Download targets (${targets.length}, run in turn):`,
        ...targets.map((target) => `  ${target.window}: ${target.kind}`),
        `Download p(95) threshold: ${PROVISIONAL_DOWNLOAD_P95_MS} ms (PROVISIONAL)`,
    ];
}

/**
 * Signs in as the dev editor, opens Check your pupil data
 * and downloads the target file from a link on that page.
 *
 * Never log a response body: the files hold pupil data.
 */
export function runDownload(
    target: DownloadTarget,
    fileIndex: number
): void {
    const profile = WINDOW_PROFILES[target.window];

    exec.vu.metrics.tags.window = target.window;
    exec.vu.metrics.tags.download = target.kind;

    try {
        /* k6 clears the cookie jar between iterations. */
        authenticate(BASE_URL, "editor");

        const page = getPage(
            BASE_URL,
            `/CheckYourPupilData/${profile.windowId}`,
            { transaction: "download-check-data-page" }
        );

        checkPage(page, profile.checkPupilDataHeading);

        const links = downloadLinks(page, profile.windowId);

        const response = target.kind === "zip"
            ? downloadZip(links)
            : downloadCsv(links, fileIndex);

        downloadBytes.add(bodyBytes(response).byteLength);
        downloadsCompleted.add(1);
        downloadSuccess.add(true);
    } catch (error) {
        downloadSuccess.add(false);

        throw error;
    }
}

/* Download links that the page renders for this school, in page order. */
function downloadLinks(
    page: Response,
    windowId: string
): string[] {
    const prefix = `/CheckYourPupilData/${windowId}/download/`;

    const hrefs = page
        .html()
        .find("a")
        .toArray()
        .map((link) => link.attr("href") ?? "")
        .filter((href) => href.startsWith(prefix));

    return [...new Set(hrefs)];
}

function isZipLink(href: string): boolean {
    return href.split("?")[0]!.endsWith("/download/all");
}

function downloadZip(links: string[]): Response {
    const href = links.find(isZipLink);

    if (href === undefined) {
        fail("The page has no Download all CSV files as a ZIP file link");
    }

    const response = getFile(href, "zip");
    const body = bodyBytes(response);
    const entries = zipEntryNames(body);

    const passed = check(response, {
        "ZIP download returned 200":
            (r: Response) => r.status === 200,

        "ZIP download is application/zip":
            (r: Response) => header(r, "Content-Type").startsWith("application/zip"),

        "ZIP download is a .zip attachment":
            (r: Response) => /attachment;.*filename=[^;]+\.zip/.test(header(r, "Content-Disposition")),

        "ZIP download is not stored":
            (r: Response) => header(r, "Cache-Control").includes("no-store"),

        "ZIP download starts with a ZIP signature":
            () => body.byteLength >= 4 &&
                new DataView(body).getUint32(0, true) === ZIP_LOCAL_HEADER_SIGNATURE,

        "ZIP download has at least one entry":
            () => entries !== undefined && entries.length > 0,

        "ZIP entries are CSV files":
            () => entries !== undefined && entries.every((name) => name.endsWith(".csv")),
    });

    if (!passed) {
        fail(
            "ZIP download check failed: " +
            `status=${response.status}, bytes=${body.byteLength}, ` +
            `entries=${entries?.length ?? "unreadable"}`
        );
    }

    zipDownloadDuration.add(response.timings.duration);

    return response;
}

function downloadCsv(
    links: string[],
    fileIndex: number
): Response {
    const files = links.filter((href) => !isZipLink(href));

    if (files.length === 0) {
        fail("The page has no single-file download link");
    }

    const response = getFile(files[fileIndex % files.length]!, "csv");
    const body = bodyBytes(response);

    const passed = check(response, {
        "CSV download returned 200":
            (r: Response) => r.status === 200,

        "CSV download is text/csv":
            (r: Response) => header(r, "Content-Type").startsWith("text/csv"),

        "CSV download is a .csv attachment":
            (r: Response) => /attachment;.*filename=[^;]+\.csv/.test(header(r, "Content-Disposition")),

        "CSV download is not stored":
            (r: Response) => header(r, "Cache-Control").includes("no-store"),

        "CSV download is not empty":
            () => body.byteLength > 0,
    });

    if (!passed) {
        fail(
            "CSV download check failed: " +
            `status=${response.status}, bytes=${body.byteLength}`
        );
    }

    csvDownloadDuration.add(response.timings.duration);

    return response;
}

function getFile(
    href: string,
    kind: DownloadKind
): Response {
    return http.get(
        absoluteUrl(BASE_URL, href),
        {
            redirects: 0,
            responseType: "binary",
            tags: { transaction: DOWNLOAD_TRANSACTIONS[kind] },
        }
    );
}

function bodyBytes(response: Response): ArrayBuffer {
    return response.body instanceof ArrayBuffer
        ? response.body
        : new ArrayBuffer(0);
}

function header(
    response: Response,
    name: string
): string {
    return response.headers[name] ??
        response.headers[name.toLowerCase()] ??
        "";
}

/**
 * Reads the entry names from the ZIP central directory.
 * Returns undefined when the archive is not readable.
 */
function zipEntryNames(buffer: ArrayBuffer): string[] | undefined {
    const view = new DataView(buffer);

    /* The end record can be followed by a comment of up to 65,535 bytes. */
    const lowest = Math.max(0, buffer.byteLength - ZIP_END_RECORD_LENGTH - 0xffff);

    for (let end = buffer.byteLength - ZIP_END_RECORD_LENGTH; end >= lowest; end--) {
        if (view.getUint32(end, true) !== ZIP_END_SIGNATURE) {
            continue;
        }

        const count = view.getUint16(end + 10, true);
        let offset = view.getUint32(end + 16, true);
        const names: string[] = [];

        for (let index = 0; index < count; index++) {
            if (
                offset + ZIP_CENTRAL_HEADER_LENGTH > buffer.byteLength ||
                view.getUint32(offset, true) !== ZIP_CENTRAL_HEADER_SIGNATURE
            ) {
                return undefined;
            }

            const nameLength = view.getUint16(offset + 28, true);
            const extraLength = view.getUint16(offset + 30, true);
            const commentLength = view.getUint16(offset + 32, true);

            if (offset + ZIP_CENTRAL_HEADER_LENGTH + nameLength > buffer.byteLength) {
                return undefined;
            }

            names.push(String.fromCharCode(
                ...new Uint8Array(buffer, offset + ZIP_CENTRAL_HEADER_LENGTH, nameLength)
            ));

            offset += ZIP_CENTRAL_HEADER_LENGTH + nameLength + extraLength + commentLength;
        }

        return names;
    }

    return undefined;
}
