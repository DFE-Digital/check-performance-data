

namespace DfE.CheckPerformanceData.Application.ZendeskClient
{
    /// <summary>Reads and creates Zendesk tickets, with retries.</summary>
    public interface IZendeskService
    {
        Task<ListViewsResponseDto> ListViewsAsync(int? pageSize);
        Task<ListViewTicketsResponseDto> GetTicketsForView(long viewId, Dictionary<string, object>? query = null);
        Task<TicketFieldsResponseDto> GetTicketFields();
        Task<UserFieldsResponseDto> GetUserFieldsAsync();

        /// <summary>
        /// Creates a ticket. <see cref="CreateTicketDto.ExternalId"/> is also the idempotency key, so
        /// a repeat of the same request within two hours returns the first ticket.
        /// </summary>
        /// <param name="request">The ticket to create. It must have an external id.</param>
        /// <returns>The created ticket.</returns>
        /// <exception cref="ArgumentException">The ticket has no external id.</exception>
        /// <exception cref="ZendeskApiException">Zendesk refused the ticket, or did not answer. With no answer, the ticket can exist.</exception>
        /// <exception cref="OperationCanceledException">The call was cut short. The ticket can exist.</exception>
        Task<CreateTicketResponseDto> CreateTicketAsync(CreateTicketRequestDto request);

        /// <summary>Finds the ticket that was created with an external id.</summary>
        /// <param name="externalId">The external id.</param>
        /// <returns>The id of the oldest matching ticket, or null when there is none.</returns>
        /// <exception cref="ArgumentException">The external id is empty.</exception>
        /// <exception cref="ZendeskApiException">Zendesk refused the call, or did not answer.</exception>
        /// <exception cref="OperationCanceledException">The call was cut short.</exception>
        Task<long?> FindTicketIdByExternalIdAsync(string externalId);

        Task<TicketsViewModel> GetTicketsViewModelAsync(long viewId, Dictionary<string, object>? query = null);
        Task<GetTicketResponseDto> GetTicketAsync(long ticketId);
        Task<TicketCommentsResponseDto> GetTicketComments(long ticketId);
        Task<GetTicketViewModel> GetTicketViewModelAsync(long ticketId);
    }
}