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
    authenticate,
    safeRedirectLocation,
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
 * Default download thresholds. These remain marked provisional
 * until the target environment and stakeholders agree limits.
 */
const DEFAULT_PROVISIONAL_ZIP_P95_MS = 2000;
const DEFAULT_PROVISIONAL_CSV_P95_MS = 2000;
const DEFAULT_PROVISIONAL_PAGE_P95_MS = 2000;

export function p95VariableName(kind: DownloadKind): string {
    return kind === "zip"
        ? "ZIP_P95_THRESHOLD_MS"
        : "CSV_P95_THRESHOLD_MS";
}

function configuredP95Threshold(
    kind: DownloadKind
): number {
    const name = p95VariableName(kind);

    const text = env(name);

    if (text === undefined) {
        return kind === "zip"
            ? DEFAULT_PROVISIONAL_ZIP_P95_MS
            : DEFAULT_PROVISIONAL_CSV_P95_MS;
    }

    const value = Number(text);

    if (!Number.isInteger(value) || value < 1) {
        throw new Error(
            `${name} must be a whole number of at least 1, got "${text}"`
        );
    }

    return value;
}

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
    targets: DownloadTarget[],
    minimumCompleted?: number
): Record<string, string[]> {
    const thresholds: Record<string, string[]> = {
        download_success: ["rate==1"],
    };

    if (minimumCompleted !== undefined) {
        thresholds.downloads_completed = [
            `count>=${minimumCompleted}`,
        ];
    }

    thresholds[
        "http_req_duration{transaction:download-check-data-page}"
    ] = [`p(95)<${DEFAULT_PROVISIONAL_PAGE_P95_MS}`];

    for (const kind of new Set(targets.map((target) => target.kind))) {
        thresholds[
            `http_req_duration{transaction:${DOWNLOAD_TRANSACTIONS[kind]}}`
        ] = [`p(95)<${configuredP95Threshold(kind)}`];
    }

    return thresholds;
}

export function describeTargets(
    targets: DownloadTarget[]
): string[] {
    const kinds = [...new Set(targets.map((target) => target.kind))];

    return [
        `Download targets (${targets.length}, run in turn):`,
        `Download page p(95) threshold: ${DEFAULT_PROVISIONAL_PAGE_P95_MS} ms (PROVISIONAL)`,
        ...targets.map((target) => `  ${target.window}: ${target.kind}`),
        ...kinds.map((kind) => {
            const limit = configuredP95Threshold(kind);
            const source = env(p95VariableName(kind)) === undefined
                ? "PROVISIONAL"
                : "CONFIGURED";

            return `${kind.toUpperCase()} p(95) threshold: ${limit} ms (${source})`;
        }),
    ];
}

export interface MinimumDownloadCount {
    value: number;
    source:
        | "default-100"
        | "default-n-minus-one"
        | "default-n-minus-one-clamped"
        | "configured";
}

export function minimumDownloadCount(
    expected: number,
    stress: boolean = false
): MinimumDownloadCount {
    const override = env("DOWNLOAD_MIN_COMPLETED");

    if (override === undefined) {
        if (stress) {
            const value = expected - 1;

            if (value < 1) {
                return {
                    value: 1,
                    source: "default-n-minus-one-clamped",
                };
            }

            return {
                value,
                source: "default-n-minus-one",
            };
        }

        return {
            value: Math.max(1, expected),
            source: "default-100",
        };
    }

    const value = Number(override);

    if (!Number.isInteger(value) || value < 1 || value > expected) {
        throw new Error(
            `DOWNLOAD_MIN_COMPLETED must be a whole number from 1 to ${expected}, got "${override}"`
        );
    }

    return {
        value,
        source: "configured",
    };
}

export function minimumDownloadLabel(
    minimum: MinimumDownloadCount
): string {
    switch (minimum.source) {
        case "configured":
            return `${minimum.value} (CONFIGURED)`;
        case "default-n-minus-one":
            return `${minimum.value} (N-1 of expected)`;
        case "default-n-minus-one-clamped":
            return `${minimum.value} (N-1 clamped to 1)`;
        case "default-100":
            return `${minimum.value} (100% of expected)`;
    }
}

export function stressDownloadCount(
    peakPerMinute: number,
    rampSeconds: number,
    holdSeconds: number
): number {
    return Math.floor(
        peakPerMinute * (rampSeconds + holdSeconds) / 60
    );
}

export function selectedDownloadKinds(
    targets: DownloadTarget[]
): DownloadKind[] {
    return [...new Set(targets.map((target) => target.kind))];
}

/**
 * Signs in as the dev editor, opens Check your pupil data
 * and downloads the target file from a link on that page.
 *
 * Never log a response body or ZIP entry names: the files hold pupil data.
 */
export function runDownload(
    target: DownloadTarget,
    fileIndex: number
): void {
    const profile = WINDOW_PROFILES[target.window];

    exec.vu.metrics.tags.window = target.window;
    exec.vu.metrics.tags.download = target.kind;

    let link = "(not chosen)";

    try {
        /* k6 clears the cookie jar between iterations. */
        authenticate(BASE_URL, "editor");

        const page = getPage(
            BASE_URL,
            `/CheckYourPupilData/${profile.windowId}`,
            { transaction: "download-check-data-page" }
        );

        const heading = page
            .html()
            .find("h1")
            .text()
            .trim();

        const pagePassed = check(page, {
            "Download page returned 200":
                (r) => r.status === 200,
            "Download page heading is correct": () =>
                heading.includes(profile.checkPupilDataHeading),
        });

        if (!pagePassed) {
            const location =
                page.headers.Location ??
                page.headers.location ??
                "";

            const reason = page.status >= 500
                ? "the target application or dependency failed"
                : page.status === 404
                  ? "the page or window was not found"
                  : page.status === 302 || page.status === 303
                    ? "authentication was redirected"
                    : "the download page or access check failed";

            fail(
                `Download page check failed: ` +
                `status=${page.status}, ` +
                `location=${safeRedirectLocation(location)}. ${reason}`
            );
        }

        const href = chooseLink(
            downloadLinks(page, profile.windowId),
            target.kind,
            fileIndex
        );

        link = linkLabel(href, profile.windowId);

        console.log(
            `Download: ${target.window} ${target.kind} - ${link}`
        );

        const result = target.kind === "zip"
            ? downloadZip(href)
            : downloadCsv(href);

        console.log(
            `Downloaded (${target.kind}): ${result.fileName}, ` +
            `${result.status}, ${result.bytes} bytes, ` +
            `${result.durationMs.toFixed(0)} ms` +
            (result.entries === undefined ? "" : `, ${result.entries} entries`)
        );

        downloadBytes.add(result.bytes);
        downloadsCompleted.add(1);
        downloadSuccess.add(true);
    } catch (error) {
        downloadSuccess.add(false);

        console.log(
            `Download failed (${target.kind}): ${target.window} - ${link}: ` +
            safeForLog(error instanceof Error ? error.message : String(error))
        );

        throw error;
    }
}

interface DownloadResult {
    fileName: string;
    status: number;
    bytes: number;
    durationMs: number;
    entries?: number;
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

function isJsonLink(href: string): boolean {
    return /\/download\/exercise\/[^/]+\/json(?:\?|$)/.test(
        href.split("?")[0]!
    );
}

function isCsvLink(href: string): boolean {
    const path = href.split("?")[0]!;

    if (isZipLink(href) || isJsonLink(href)) {
        return false;
    }

    return /\/download\/(?:included|non-included|results)$/.test(path) ||
        /\/download\/exercise\/[^/]+\/[^/]+(?:\/)?$/.test(path);
}

/* The ZIP link, or the single-file link at fileIndex. */
function chooseLink(
    links: string[],
    kind: DownloadKind,
    fileIndex: number
): string {
    if (kind === "zip") {
        const href = links.find(isZipLink);

        if (href === undefined) {
            fail("The page has no Download all CSV files as a ZIP file link");
        }

        return href;
    }

    const files = links.filter(isCsvLink);

    if (files.length === 0) {
        fail("The page has no single-file download link");
    }

    return files[fileIndex % files.length]!;
}

/* The part of the link after /download/, including the tab key for split exercise datasets. */
function linkLabel(
    href: string,
    windowId: string
): string {
    const prefix = `/CheckYourPupilData/${windowId}/download/`;
    const withoutOrigin = href.startsWith(prefix)
        ? href.slice(prefix.length)
        : href;

    const [path, query] = withoutOrigin.split("?", 2);

    if (query === undefined) {
        return safeForLog(path);
    }

    const tabMatch = /(?:^|&)tab=([^&]+)/.exec(query);
    const tab = tabMatch === null
        ? null
        : safeDecodeURIComponent(tabMatch[1]!);

    return tab === null
        ? safeForLog(path)
        : safeForLog(`${path}?tab=${tab}`);
}

function downloadZip(href: string): DownloadResult {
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

    return {
        fileName: fileNameOf(response),
        status: response.status,
        bytes: body.byteLength,
        durationMs: response.timings.duration,
        entries: entries?.length ?? 0,
    };
}

function downloadCsv(href: string): DownloadResult {
    const response = getFile(href, "csv");
    const body = bodyBytes(response);
    const hasHeaderAndData = csvHasHeaderAndData(body);

    const passed = check(response, {
        "CSV download returned 200":
            (r: Response) => r.status === 200,

        "CSV download is text/csv":
            (r: Response) => header(r, "Content-Type").startsWith("text/csv"),

        "CSV download is a .csv attachment":
            (r: Response) => /attachment;.*filename=[^;]+\.csv/.test(header(r, "Content-Disposition")),

        "CSV download is not stored":
            (r: Response) => header(r, "Cache-Control").includes("no-store"),

        "CSV download has a header and data row":
            () => hasHeaderAndData,
    });

    if (!passed) {
        fail(
            "CSV download check failed: " +
            `status=${response.status}, bytes=${body.byteLength}`
        );
    }

    csvDownloadDuration.add(response.timings.duration);

    return {
        fileName: fileNameOf(response),
        status: response.status,
        bytes: body.byteLength,
        durationMs: response.timings.duration,
    };
}

/* The file name from Content-Disposition. The RFC 5987 form wins when present. */
function fileNameOf(response: Response): string {
    const disposition = header(response, "Content-Disposition");
    const encoded = /filename\*=UTF-8''([^;]+)/i.exec(disposition)?.[1];
    const plain = /filename="?([^";]+)"?/i.exec(disposition)?.[1];

    let name = plain;

    if (encoded !== undefined) {
        try {
            name = decodeURIComponent(encoded);
        } catch {
            name = plain ?? encoded;
        }
    }

    return name === undefined
        ? "(no file name)"
        : safeForLog(name);
}

/* Decodes a tab key when the URL contains valid percent encoding. */
function safeDecodeURIComponent(text: string): string {
    try {
        return decodeURIComponent(text);
    } catch {
        return text;
    }
}

/* Stops a header or an error message from adding lines to the log. */
function safeForLog(text: string): string {
    return text.replace(/[\u0000-\u001f\u007f]/g, " ").slice(0, 300);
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

function csvHasHeaderAndData(body: ArrayBuffer): boolean {
    const bytes = new Uint8Array(body);

    if (bytes.length === 0) {
        return false;
    }

    let index =
        bytes.length >= 3 &&
        bytes[0] === 0xef &&
        bytes[1] === 0xbb &&
        bytes[2] === 0xbf
            ? 3
            : 0;

    let nonBlankLines = 0;
    let lineHasContent = false;

    for (; index < bytes.length; index++) {
        const byte = bytes[index]!;

        if (byte === 0x0a || byte === 0x0d) {
            if (lineHasContent) {
                nonBlankLines++;

                if (nonBlankLines >= 2) {
                    return true;
                }

                lineHasContent = false;
            }

            continue;
        }

        if (byte !== 0x20 && byte !== 0x09) {
            lineHasContent = true;
        }
    }

    if (lineHasContent) {
        nonBlankLines++;
    }

    return nonBlankLines >= 2;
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
