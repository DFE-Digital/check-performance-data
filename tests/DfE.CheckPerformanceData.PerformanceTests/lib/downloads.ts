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
const ZIP32_SENTINEL_16 = 0xffff;
const ZIP32_SENTINEL_32 = 0xffffffff;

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

/* Expected size, rows and header of one single-file CSV. */
export interface CsvBaseline {
    bytes: number;
    rows: number;
    header: string;
}

/*
 * Expected contents of one window's downloads. csv is keyed by
 * link label, zipEntries by ZIP entry file name. Holds counts,
 * sizes and column names only, never pupil data.
 */
export interface WindowBaseline {
    zipEntries: Record<string, number>;
    csv: Record<string, CsvBaseline>;
}

export interface DownloadBaseline {
    host: string;
    windows: Partial<Record<WindowKey, WindowBaseline>>;
}

export function validateBaselinePageCoverage(
    baseline: DownloadBaseline,
    windows: WindowKey[]
): void {
    authenticate(BASE_URL, "editor");

    for (const window of windows) {
        const windowBaseline = baseline.windows[window];

        if (windowBaseline === undefined) {
            throw new Error(
                `The download baseline has no entry for ${window}. ` +
                "Record a new baseline"
            );
        }

        const windowId = WINDOW_PROFILES[window].windowId;
        const links = downloadLinks(openDownloadPage(window, "validate-download-baseline"), windowId);
        const csvLinks = links.filter(isCsvLink);
        const pageLabels = csvLinks.map((href) => baselineLinkLabel(href, windowId));
        const duplicatePageLabels = duplicateValues(pageLabels);

        if (duplicatePageLabels.length > 0) {
            throw new Error(
                `Download baseline coverage failed for ${window}: ` +
                `${duplicatePageLabels.length} duplicate CSV link labels. ` +
                "The baseline cannot tell the files apart"
            );
        }

        const baselineLabels = Object.keys(windowBaseline.csv);

        const missing = pageLabels.filter((label) => windowBaseline.csv[label] === undefined);
        const extra = baselineLabels.filter((label) => !pageLabels.includes(label));

        if (missing.length > 0 || extra.length > 0) {
            throw new Error(
                `Download baseline coverage failed for ${window}. ` +
                `Missing labels: ${missing.join(", ") || "none"}. ` +
                `Extra labels: ${extra.join(", ") || "none"}`
            );
        }

        if (Object.keys(windowBaseline.zipEntries).length !== csvLinks.length) {
            throw new Error(
                `Download baseline coverage failed for ${window}: ` +
                `ZIP baseline has ${Object.keys(windowBaseline.zipEntries).length} entries, ` +
                `but the page has ${csvLinks.length} CSV links`
            );
        }

        console.log(
            `Download baseline coverage passed for ${window}: ` +
            `${csvLinks.length} CSV links, ` +
            `${Object.keys(windowBaseline.zipEntries).length} ZIP entries`
        );
    }
}

/* Variables read by downloadBaselineMode(). */
export const DOWNLOAD_BASELINE_VARIABLES = [
    "DOWNLOAD_BASELINE",
    "DOWNLOAD_BASELINE_RECORD",
];

export type DownloadBaselineMode =
    | { mode: "none" }
    | { mode: "record" }
    | { mode: "compare"; path: string; baseline: DownloadBaseline };

function hostOf(baseUrl: string): string {
    return (/^https?:\/\/([^/?#]+)/i.exec(baseUrl)?.[1] ?? "").toLowerCase();
}

function isCount(value: unknown): value is number {
    return typeof value === "number" && Number.isInteger(value) && value >= 0;
}

function isPositiveCount(value: unknown): value is number {
    return typeof value === "number" && Number.isInteger(value) && value >= 1;
}

function isZipSize(value: unknown): value is number {
    return isPositiveCount(value) && value < ZIP32_SENTINEL_32;
}

function duplicateJsonKeys(text: string): string[] {
    let index = 0;
    const duplicates = new Set<string>();

    function skipWhitespace(): void {
        while (/\s/.test(text[index] ?? "")) index++;
    }

    function parseString(): string {
        if (text[index] !== "\"") {
            throw new Error("Expected JSON string");
        }

        index++;
        let value = "";

        for (; index < text.length; index++) {
            const char = text[index]!;

            if (char === "\"") {
                index++;
                return value;
            }

            if (char === "\\") {
                index++;
                const escape = text[index]!;

                if (escape === "u") {
                    const hex = text.slice(index + 1, index + 5);
                    value += String.fromCharCode(Number.parseInt(hex, 16));
                    index += 4;
                } else {
                    const escapes: Record<string, string> = {
                        "\"": "\"",
                        "\\": "\\",
                        "/": "/",
                        "b": "\b",
                        "f": "\f",
                        "n": "\n",
                        "r": "\r",
                        "t": "\t",
                    };
                    value += escapes[escape] ?? escape;
                }
            } else {
                value += char;
            }
        }

        throw new Error("Unterminated JSON string");
    }

    function parseObject(): void {
        index++;
        skipWhitespace();
        const keys = new Set<string>();

        if (text[index] === "}") {
            index++;
            return;
        }

        while (index < text.length) {
            skipWhitespace();
            const key = parseString();

            if (keys.has(key)) duplicates.add(key);
            keys.add(key);

            skipWhitespace();
            index++;
            skipWhitespace();
            parseValue();
            skipWhitespace();

            if (text[index] === "}") {
                index++;
                return;
            }

            if (text[index] === ",") {
                index++;
                continue;
            }

            throw new Error("Invalid JSON object");
        }

        throw new Error("Unterminated JSON object");
    }

    function parseArray(): void {
        index++;
        skipWhitespace();

        if (text[index] === "]") {
            index++;
            return;
        }

        while (index < text.length) {
            parseValue();
            skipWhitespace();

            if (text[index] === "]") {
                index++;
                return;
            }

            if (text[index] === ",") {
                index++;
                skipWhitespace();
                continue;
            }

            throw new Error("Invalid JSON array");
        }

        throw new Error("Unterminated JSON array");
    }

    function parseValue(): void {
        skipWhitespace();

        if (text[index] === "{") {
            parseObject();
        } else if (text[index] === "[") {
            parseArray();
        } else if (text[index] === "\"") {
            parseString();
        } else {
            while (index < text.length && !/[\s,}\]]/.test(text[index]!)) index++;
        }

        skipWhitespace();
    }

    skipWhitespace();
    parseValue();

    return [...duplicates];
}

function parseBaseline(path: string, text: string): DownloadBaseline {
    let parsed: unknown;

    try {
        parsed = JSON.parse(text);
    } catch {
        throw new Error(`DOWNLOAD_BASELINE ${path} is not valid JSON`);
    }

    const duplicateKeys = duplicateJsonKeys(text);

    if (duplicateKeys.length > 0) {
        throw new Error(
            `DOWNLOAD_BASELINE ${path} is not valid: duplicate JSON key ` +
            `"${duplicateKeys[0]}"`
        );
    }

    const invalid = (reason: string): Error =>
        new Error(`DOWNLOAD_BASELINE ${path} is not a download baseline: ${reason}`);

    if (typeof parsed !== "object" || parsed === null) {
        throw invalid("expected an object");
    }

    const { host, windows } = parsed as { host?: unknown; windows?: unknown };

    if (typeof host !== "string" || host === "") {
        throw invalid("host is missing");
    }

    if (typeof windows !== "object" || windows === null) {
        throw invalid("windows is missing");
    }

    for (const [key, value] of Object.entries(windows)) {
        if (!(ALL_WINDOWS as string[]).includes(key)) {
            throw invalid(`unknown window "${key}"`);
        }

        const window = value as Partial<WindowBaseline> | null;

        if (
            window === null ||
            typeof window.zipEntries !== "object" ||
            window.zipEntries === null
        ) {
            throw invalid(`window "${key}" has no zipEntries object`);
        }

        const invalidZipSize = Object.values(window.zipEntries)
            .find((size) => !isZipSize(size));

        if (invalidZipSize !== undefined) {
            throw invalid(
                `window "${key}" has a ZIP size that is not from 1 to 4294967294 bytes`
            );
        }

        if (
            typeof window.csv !== "object" ||
            window.csv === null
        ) {
            throw invalid(`window "${key}" has no csv object`);
        }

        for (const [label, csv] of Object.entries(window.csv)) {
            if (
                typeof csv !== "object" ||
                csv === null ||
                !isPositiveCount(csv.bytes) ||
                !isPositiveCount(csv.rows) ||
                typeof csv.header !== "string" ||
                csv.header.trim() === ""
            ) {
                throw invalid(
                    `window "${key}" CSV "${label}" needs bytes and rows of at least 1 ` +
                    "and a non-empty header"
                );
            }
        }
    }

    return parsed as DownloadBaseline;
}

/**
 * Reads DOWNLOAD_BASELINE and DOWNLOAD_BASELINE_RECORD. Call at
 * init: open() is not available after it. A relative path
 * resolves from the tests/ folder, so use ../reports/<file>.
 */
export function downloadBaselineMode(): DownloadBaselineMode {
    const path = env("DOWNLOAD_BASELINE");
    const record = env("DOWNLOAD_BASELINE_RECORD");

    if (record !== undefined && record !== "true") {
        throw new Error(
            `DOWNLOAD_BASELINE_RECORD must be "true" when set, got "${record}"`
        );
    }

    if (record !== undefined && path !== undefined) {
        throw new Error(
            "Set DOWNLOAD_BASELINE or DOWNLOAD_BASELINE_RECORD, not both"
        );
    }

    if (record !== undefined) {
        return { mode: "record" };
    }

    if (path === undefined) {
        return { mode: "none" };
    }

    const baseline = parseBaseline(path, open(path));

    if (baseline.host !== hostOf(BASE_URL)) {
        throw new Error(
            `DOWNLOAD_BASELINE ${path} was recorded for ${baseline.host}, ` +
            `not ${hostOf(BASE_URL)}. Record a baseline for this environment`
        );
    }

    const targets = resolveDownloadTargets();

    for (const target of targets) {
        const window = baseline.windows[target.window];

        if (window === undefined) {
            throw new Error(
                `DOWNLOAD_BASELINE ${path} has no entry for ${target.window}. ` +
                "Record a baseline that contains this window"
            );
        }

        if (target.kind === "zip" && Object.keys(window.zipEntries).length === 0) {
            throw new Error(
                `DOWNLOAD_BASELINE ${path} has no ZIP entries for ${target.window}. ` +
                "Record a new baseline"
            );
        }

        if (target.kind === "csv" && Object.keys(window.csv).length === 0) {
            throw new Error(
                `DOWNLOAD_BASELINE ${path} has no CSV files for ${target.window}. ` +
                "Record a new baseline"
            );
        }
    }

    return { mode: "compare", path, baseline };
}

/* Opens the window's Check your pupil data page and fails unless it is the right page. */
function openDownloadPage(
    window: WindowKey,
    transaction: string = "download-check-data-page"
): Response {
    const profile = WINDOW_PROFILES[window];

    const page = getPage(
        BASE_URL,
        `/CheckYourPupilData/${profile.windowId}`,
        { transaction }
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

    return page;
}

/**
 * Downloads every file of each window once, from setup(). Fails
 * unless each ZIP entry has the same size as its single CSV.
 * Returns counts, sizes and headers only.
 */
export function recordDownloadBaseline(
    windows: WindowKey[]
): DownloadBaseline {
    const baseline: DownloadBaseline = {
        host: hostOf(BASE_URL),
        windows: {},
    };

    authenticate(BASE_URL, "editor");

    for (const window of windows) {
        const windowId = WINDOW_PROFILES[window].windowId;
        const links = downloadLinks(openDownloadPage(window), windowId);
        const zipHref = links.find(isZipLink);

        if (zipHref === undefined) {
            throw new Error(`Baseline: ${window} has no ZIP link`);
        }

        const zip = getFile(zipHref, "zip", "record-download-baseline");
        const zipRead = zip.status === 200
            ? zipEntries(bodyBytes(zip))
            : { entries: undefined, zip64: false };

        if (zipRead.entries === undefined) {
            throw new Error(
                zipRead.zip64
                    ? `Baseline: ${window} ZIP64 or unsupported ZIP64 metadata is not readable`
                    : `Baseline: ${window} ZIP is not readable, status=${zip.status}`
            );
        }

        const entries = zipRead.entries;

        const duplicateEntryNames = duplicateValues(entries.map((entry) => entry.name));

        if (duplicateEntryNames.length > 0) {
            throw new Error(
                `Baseline: ${window} ZIP has ${duplicateEntryNames.length} duplicate entry names`
            );
        }

        const zipSizes = new Map(entries.map((entry) => [entry.name, entry.size]));
        const csv: Record<string, CsvBaseline> = {};
        const matched = new Map<string, string>();

        for (const href of links.filter(isCsvLink)) {
            const label = baselineLinkLabel(href, windowId);

            if (csv[label] !== undefined) {
                throw new Error(
                    `Baseline: ${window} has duplicate CSV link labels. ` +
                    "The baseline cannot tell the files apart"
                );
            }
            const response = getFile(href, "csv", "record-download-baseline");
            const body = bodyBytes(response);
            const shape = csvShape(body);

            if (shape.unterminatedQuote) {
                throw new Error(
                    `Baseline: ${window} ${label} has an unterminated quote`
                );
            }

            if (response.status !== 200 || shape.rows < 1) {
                throw new Error(
                    `Baseline: ${window} ${label} has no data rows, status=${response.status}`
                );
            }

            const rawFileName = rawFileNameOf(response);

            if (rawFileName === undefined) {
                throw new Error(
                    `Baseline: ${window} ${label} has no file name in Content-Disposition`
                );
            }

            if (zipSizes.get(rawFileName) !== body.byteLength) {
                throw new Error(
                    `Baseline: ${window} ${label} (${safeForLog(rawFileName)}) is ` +
                    `${body.byteLength} bytes, but its ZIP entry is ` +
                    `${zipSizes.get(rawFileName) ?? "missing"}`
                );
            }

            const firstLabel = matched.get(rawFileName);

            if (firstLabel !== undefined) {
                throw new Error(
                    `Baseline: ${window} ${label} has the same file name as ${firstLabel}`
                );
            }

            matched.set(rawFileName, label);
            csv[label] = { bytes: body.byteLength, rows: shape.rows, header: shape.header };
        }

        if (matched.size !== entries.length) {
            throw new Error(
                `Baseline: ${window} ZIP has ${entries.length} entries, ` +
                `but only ${matched.size} match CSV links on the page`
            );
        }

        baseline.windows[window] = {
            zipEntries: Object.fromEntries(zipSizes),
            csv,
        };

        console.log(
            `Baseline: ${window} recorded ${entries.length} ZIP entries and ` +
            `${Object.keys(csv).length} CSV files`
        );
    }

    return baseline;
}

/**
 * Signs in as the dev editor, opens Check your pupil data
 * and downloads the target file from a link on that page.
 * With a baseline, the file must match it exactly.
 *
 * Never log a response body or ZIP entry names: the files hold pupil data.
 */
export function runDownload(
    target: DownloadTarget,
    fileIndex: number,
    baseline?: DownloadBaseline
): void {
    const profile = WINDOW_PROFILES[target.window];

    exec.vu.metrics.tags.window = target.window;
    exec.vu.metrics.tags.download = target.kind;

    let link = "(not chosen)";

    try {
        /* k6 clears the cookie jar between iterations. */
        authenticate(BASE_URL, "editor");

        const links = downloadLinks(
            openDownloadPage(target.window),
            profile.windowId
        );

        const href = chooseLink(
            links,
            target.kind,
            fileIndex
        );

        link = linkLabel(href, profile.windowId);

        console.log(
            `Download: ${target.window} ${target.kind} - ${link}`
        );

        let windowBaseline: WindowBaseline | undefined;

        if (baseline !== undefined) {
            windowBaseline = baseline.windows[target.window];

            if (windowBaseline === undefined) {
                fail(`The download baseline has no entry for ${target.window}`);
            }
        }

        let csvBaseline: CsvBaseline | undefined;

        if (windowBaseline !== undefined && target.kind === "csv") {
            csvBaseline = windowBaseline.csv[baselineLinkLabel(href, profile.windowId)];

            if (csvBaseline === undefined) {
                fail(`The download baseline has no entry for ${target.window} ${link}`);
            }
        }

        const result = target.kind === "zip"
            ? downloadZip(
                href,
                links.filter(isCsvLink).length,
                windowBaseline?.zipEntries
            )
            : downloadCsv(href, csvBaseline);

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

/* Baseline identity is stable across reseeding. Exercise UUIDs become one placeholder. */
function baselineLinkLabel(
    href: string,
    windowId: string
): string {
    const label = linkLabel(href, windowId);

    return label.replace(
        /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi,
        "<uuid>"
    );
}

/* Names of baseline entries that are missing or a different size. */
function duplicateValues(values: string[]): string[] {
    const counts = new Map<string, number>();

    for (const value of values) {
        counts.set(value, (counts.get(value) ?? 0) + 1);
    }

    return [...counts.entries()]
        .filter(([, count]) => count > 1)
        .map(([value]) => value);
}

function zipBaselineDifferences(
    entries: ZipEntry[],
    expected: Record<string, number>
): number {
    const actual = new Map(entries.map((entry) => [entry.name, entry.size]));
    const names = new Set([...actual.keys(), ...Object.keys(expected)]);

    return [...names].filter((name) => actual.get(name) !== expected[name]).length;
}

function downloadZip(
    href: string,
    csvLinkCount: number,
    baseline?: Record<string, number>
): DownloadResult {
    const response = getFile(href, "zip");
    const body = bodyBytes(response);
    const zipRead = zipEntries(body);
    const entries = zipRead.entries;
    const differences = entries === undefined || baseline === undefined
        ? undefined
        : zipBaselineDifferences(entries, baseline);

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
            () => entries !== undefined && entries.every((entry) => entry.name.endsWith(".csv")),

        "ZIP has one entry for each CSV link on the page":
            () => entries !== undefined && entries.length === csvLinkCount,

        "ZIP entries are not empty":
            () => entries !== undefined && entries.every((entry) => entry.size > 0),

        "ZIP entry names are unique":
            () => entries !== undefined &&
                duplicateValues(entries.map((entry) => entry.name)).length === 0,

        "ZIP uses supported 32-bit entry metadata":
            () => !zipRead.zip64,
    });

    const baselinePassed = baseline === undefined || check(response, {
        "ZIP entries match the baseline":
            () => differences === 0,
    });

    if (!passed || !baselinePassed) {
        fail(
            "ZIP download check failed: " +
            `status=${response.status}, bytes=${body.byteLength}, ` +
            `entries=${entries?.length ?? "unreadable"}, csvLinks=${csvLinkCount}, ` +
            `zip64=${zipRead.zip64}` +
            (differences === undefined ? "" : `, entriesDifferentFromBaseline=${differences}`)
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

function downloadCsv(
    href: string,
    baseline?: CsvBaseline
): DownloadResult {
    const response = getFile(href, "csv");
    const body = bodyBytes(response);
    const shape = csvShape(body);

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
            () => shape.header !== "" && shape.rows >= 1,

        "CSV quotes are balanced":
            () => !shape.unterminatedQuote,
    });

    const baselinePassed = baseline === undefined || check(response, {
        "CSV rows match the baseline":
            () => shape.rows === baseline.rows,
        "CSV header matches the baseline":
            () => shape.header === baseline.header,
        "CSV size matches the baseline":
            () => body.byteLength === baseline.bytes,
    });

    if (!passed || !baselinePassed) {
        fail(
            "CSV download check failed: " +
            `status=${response.status}, bytes=${body.byteLength}, rows=${shape.rows}, ` +
            `unterminatedQuote=${shape.unterminatedQuote}` +
            (baseline === undefined
                ? ""
                : `, baselineBytes=${baseline.bytes}, baselineRows=${baseline.rows}, ` +
                  `headerMatches=${shape.header === baseline.header}`)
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

/* The raw file name from Content-Disposition. The RFC 5987 form wins when present. */
function rawFileNameOf(response: Response): string | undefined {
    const disposition = header(response, "Content-Disposition");
    const encoded = /filename\*=UTF-8''([^;]+)/i.exec(disposition)?.[1];
    const plain = /filename="?([^";]+)"?/i.exec(disposition)?.[1];

    if (encoded !== undefined) {
        try {
            return decodeURIComponent(encoded);
        } catch {
            return plain ?? encoded;
        }
    }

    return plain;
}

/* A safe display name for logs and reports. */
function fileNameOf(response: Response): string {
    return safeForLog(rawFileNameOf(response) ?? "(no file name)");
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
    kind: DownloadKind,
    transaction: string = DOWNLOAD_TRANSACTIONS[kind]
): Response {
    return http.get(
        absoluteUrl(BASE_URL, href),
        {
            redirects: 0,
            responseType: "binary",
            tags: { transaction },
        }
    );
}

/* Decodes UTF-8 bytes. k6 has no TextDecoder. */
function utf8(bytes: Uint8Array): string {
    let encoded = "";

    for (const byte of bytes) {
        encoded += `%${byte.toString(16).padStart(2, "0")}`;
    }

    try {
        return decodeURIComponent(encoded);
    } catch {
        return String.fromCharCode(...bytes);
    }
}

/*
 * The header line and the number of non-blank data records.
 * A line break inside a quoted field does not end a record.
 */
function csvShape(body: ArrayBuffer): {
    header: string;
    rows: number;
    unterminatedQuote: boolean;
} {
    const bytes = new Uint8Array(body);

    const start =
        bytes.length >= 3 &&
        bytes[0] === 0xef &&
        bytes[1] === 0xbb &&
        bytes[2] === 0xbf
            ? 3
            : 0;

    let records = 0;
    let headerEnd = start;
    let inQuotes = false;
    let recordHasContent = false;

    for (let index = start; index < bytes.length; index++) {
        const byte = bytes[index]!;

        if (byte === 0x22) {
            inQuotes = !inQuotes;
            recordHasContent = true;
            continue;
        }

        if (!inQuotes && (byte === 0x0a || byte === 0x0d)) {
            if (recordHasContent) {
                if (records === 0) {
                    headerEnd = index;
                }

                records++;
                recordHasContent = false;
            }

            continue;
        }

        if (byte !== 0x20 && byte !== 0x09) {
            recordHasContent = true;
        }
    }

    if (recordHasContent) {
        if (records === 0) {
            headerEnd = bytes.length;
        }

        records++;
    }

    return {
        header: utf8(bytes.subarray(start, headerEnd)).trim(),
        rows: Math.max(0, records - 1),
        unterminatedQuote: inQuotes,
    };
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

interface ZipEntry {
    name: string;
    size: number;
}

interface ZipReadResult {
    entries: ZipEntry[] | undefined;
    zip64: boolean;
}

/**
 * Reads the entry names and uncompressed sizes from the ZIP
 * central directory. Returns undefined when the archive is
 * not readable.
 */
function zipEntries(buffer: ArrayBuffer): ZipReadResult {
    const view = new DataView(buffer);

    /* The end record can be followed by a comment of up to 65,535 bytes. */
    const lowest = Math.max(0, buffer.byteLength - ZIP_END_RECORD_LENGTH - 0xffff);

    for (let end = buffer.byteLength - ZIP_END_RECORD_LENGTH; end >= lowest; end--) {
        if (view.getUint32(end, true) !== ZIP_END_SIGNATURE) {
            continue;
        }

        const count = view.getUint16(end + 10, true);
        const centralDirectorySize = view.getUint32(end + 12, true);
        const offset = view.getUint32(end + 16, true);

        if (
            count === ZIP32_SENTINEL_16 ||
            centralDirectorySize === ZIP32_SENTINEL_32 ||
            offset === ZIP32_SENTINEL_32
        ) {
            return { entries: undefined, zip64: true };
        }

        let entryOffset = offset;
        const names: ZipEntry[] = [];

        for (let index = 0; index < count; index++) {
            if (
                entryOffset + ZIP_CENTRAL_HEADER_LENGTH > buffer.byteLength ||
                view.getUint32(entryOffset, true) !== ZIP_CENTRAL_HEADER_SIGNATURE
            ) {
                return { entries: undefined, zip64: false };
            }

            const compressedSize = view.getUint32(entryOffset + 20, true);
            const uncompressedSize = view.getUint32(entryOffset + 24, true);
            const localHeaderOffset = view.getUint32(entryOffset + 42, true);

            if (
                compressedSize === ZIP32_SENTINEL_32 ||
                uncompressedSize === ZIP32_SENTINEL_32 ||
                localHeaderOffset === ZIP32_SENTINEL_32
            ) {
                return { entries: undefined, zip64: true };
            }

            const nameLength = view.getUint16(entryOffset + 28, true);
            const extraLength = view.getUint16(entryOffset + 30, true);
            const commentLength = view.getUint16(entryOffset + 32, true);

            if (entryOffset + ZIP_CENTRAL_HEADER_LENGTH + nameLength > buffer.byteLength) {
                return { entries: undefined, zip64: false };
            }

            names.push({
                name: utf8(new Uint8Array(buffer, entryOffset + ZIP_CENTRAL_HEADER_LENGTH, nameLength)),
                size: uncompressedSize,
            });

            entryOffset += ZIP_CENTRAL_HEADER_LENGTH + nameLength + extraLength + commentLength;
        }

        return { entries: names, zip64: false };
    }

    return { entries: undefined, zip64: false };
}
