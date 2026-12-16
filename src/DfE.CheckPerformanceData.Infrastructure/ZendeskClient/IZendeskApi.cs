using DfE.CheckPerformanceData.Infrastructure.ZendeskClient.Models;
using Refit;
using System;
using System.Collections.Generic;
using System.Text;

namespace DfE.CheckPerformanceData.Infrastructure.ZendeskClient
{
    public interface IZendeskApi
    {
        [Post("/api/v2/tickets.json")]
        Task<CreateTicketResponse> CreateTicket([Body] CreateTicketRequest request);

        // The Contact us form sends an idempotency key. Zendesk creates one ticket for one key,
        // so a retry of a request that did arrive does not make a second ticket.
        [Post("/api/v2/tickets.json")]
        Task<CreateTicketResponse> CreateTicketIdempotent(
            [Body] CreateTicketRequest request,
            [Header("Idempotency-Key")] string idempotencyKey);
       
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
