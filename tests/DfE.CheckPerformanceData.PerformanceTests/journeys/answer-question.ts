import {
    getPage,
    postForm,
} from "../lib/navigation.ts";

import {
    checkPage,
    checkRedirect,
} from "../lib/assertions.ts";

import {
    getAntiforgeryToken,
    getEstablishmentContext,
} from "../lib/antiforgery.ts";

import {
    uploadEvidenceFile,
} from "./upload-evidence.ts";

import {
    evidenceUploadDuration,
    timed,
} from "../lib/metrics.ts";

import type {
    JourneyStep,
} from "../types/journey-step.ts";

import type {
    EvidenceFile,
} from "../types/evidence.ts";

import {
    PAGE_PAUSE,
    pauseForPage,
} from "../lib/page-pause.ts";

export interface AnswerQuestionPageOptions
    extends JourneyStep {
    baseUrl: string;
    location: string;
    evidenceFile?: EvidenceFile | undefined;
}

/**
 * Opens a configured journey question page,
 * validates the expected heading, uploads evidence
 * when configured, submits the configured answers
 * and returns the next location.
 */
export function answerQuestionPage({
    baseUrl,
    location,
    pageId,
    expectedHeading,
    answers,
    expectedRedirect,
    uploadEvidence,
    evidenceFile,
}: AnswerQuestionPageOptions): string {
    pauseForPage(PAGE_PAUSE);

    const page =
        getPage(
            baseUrl,
            location,
            {
                transaction:
                    `${pageId}-page`,
            }
        );

    checkPage(
        page,
        expectedHeading
    );

    let token =
        getAntiforgeryToken(
            page
        );

    let establishmentContext: string | undefined =
        getEstablishmentContext(page);

    if (uploadEvidence) {
        if (!evidenceFile) {
            throw new Error(
                `Page "${pageId}" requires an evidence file`
            );
        }

        const uploadResult = timed(evidenceUploadDuration, () =>
            uploadEvidenceFile({
                baseUrl,
                location,
                antiforgeryToken: token,
                establishmentContext,
                evidenceFile,
            })
        );

        token = uploadResult.antiforgeryToken;
        establishmentContext = uploadResult.establishmentContext;
    }

    pauseForPage(PAGE_PAUSE);

    const response =
        postForm(
            baseUrl,
            location,
            {
                __RequestVerificationToken:
                    token,

                FromSummary:
                    "false",

                ...answers,
            },
            {
                transaction:
                    `${pageId}-submit`,
            },
            establishmentContext
        );

    return checkRedirect(
        response,
        expectedRedirect
    );
}