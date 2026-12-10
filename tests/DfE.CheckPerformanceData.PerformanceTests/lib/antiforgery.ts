import type {
    Response,
} from "k6/http";

/**
 * Extracts the establishment-context stamp from an HTML response.
 */
export function getEstablishmentContext(
    response: Response
): string | undefined {
    const hidden = response
        .html()
        .find('input[name="EstablishmentContext"]')
        .attr("value");

    if (hidden) return hidden;

    return response
        .html()
        .find('meta[name="establishment-context"]')
        .attr("content") || undefined;
}

/**
 * Extracts the ASP.NET Core anti-forgery token.
 * Throws when the response has no __RequestVerificationToken input.
 */
export function getAntiforgeryToken(
    response: Response
): string {
    const token =
        response
            .html()
            .find(
                'input[name="__RequestVerificationToken"]'
            )
            .attr("value");

    if (!token) {
        throw new Error(
            "Anti-forgery token not found on " +
            `${response.url}.`
        );
    }

    return token;
}