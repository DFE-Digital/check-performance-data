using DfE.CheckPerformanceData.Infrastructure.ZendeskClient.Models;
using Refit;
using System;
using System.Collections.Generic;
using System.Text;

namespace DfE.CheckPerformanceData.Infrastructure.ZendeskClient
{
    /// <summary>The Zendesk REST calls that the service uses.</summary>
    public interface IZendeskApi
    {
        /// <summary>
        /// Creates a ticket. A repeat with the same key and body returns the first ticket and makes
        /// no second one. Zendesk keeps a key for two hours. The same key with another body is a 400.
        /// </summary>
        /// <param name="request">The ticket to create.</param>
        /// <param name="idempotencyKey">The id of the record that the ticket is for.</param>
        /// <returns>The created ticket, or the ticket that the first call created.</returns>
        /// <exception cref="ApiException">Zendesk refused the ticket.</exception>
        /// <exception cref="ApiRequestException">Zendesk did not answer.</exception>
        [Post("/api/v2/tickets.json")]
        Task<CreateTicketResponse> CreateTicketIdempotent(
            [Body] CreateTicketRequest request,
            [Header("Idempotency-Key")] string idempotencyKey);

        /// <summary>Lists the tickets that have an external id. Archived tickets are not listed.</summary>
        /// <param name="external_id">The external id that the ticket was created with.</param>
        /// <returns>The first page of tickets. External ids are not unique in Zendesk.</returns>
        /// <exception cref="ApiException">Zendesk refused the call.</exception>
        /// <exception cref="ApiRequestException">Zendesk did not answer.</exception>
        [Get("/api/v2/tickets")]
        Task<ListViewTicketsResponse> GetTicketsByExternalId([Query] string external_id);
       
        [Get("/api/v2/views.json")]
        Task<ListViewsResponse> GetViews([Query] int? per_page = null);

        [Get("/api/v2/views/{view_id}/tickets")]
        Task<ListViewTicketsResponse> GetTicketsForView(long view_id, [Query, QueryConverter(typeof(DictionaryQueryConverter))] Dictionary<string, object>? query = null);

        [Get("/api/v2/tickets/{ticket_id}")]
        Task<GetTicketResponse> GetTicket(long ticket_id);

        // Bulk read for the LDS egress (AB#294553): up to 100 comma-separated ids per call. Returns
        // the same {"tickets":[...]} envelope as a view listing, so the model is reused.
        [Get("/api/v2/tickets/show_many.json")]
        Task<ListViewTicketsResponse> ShowManyTickets([Query] string ids);

        [Get("/api/v2/user_fields.json")]
 
        Task <UserFieldsResponse> GetUserFields();

        [Get("/api/v2/ticket_fields.json")]
        Task<TicketFieldsResponse> GetTicketFields();

        [Get("/api/v2/tickets/{ticket_id}/comments.json")]
        Task<TicketCommentsResponse> GetTicketComments(long ticket_id);

        [Headers("Content-Type: application/binary")]
        [Post("/api/v2/uploads.json?filename={fileName}")]
        Task<UploadResponse> UploadFile(
            string fileName,
            [Body] Stream fileContent
        );

        [Put("/api/v2/tickets/{ticketId}.json")]
        Task<UpdateTicketResponse> AddCommentWithAttachment(
            long ticketId,
            [Body] UpdateTicketRequest request
        );



    }
}
