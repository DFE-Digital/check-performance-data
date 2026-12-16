using DfE.CheckPerformanceData.Application.ContactForm;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using DfE.CheckPerformanceData.Infrastructure.Mappers;
using DfE.CheckPerformanceData.Infrastructure.Resilience;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;

namespace DfE.CheckPerformanceData.Infrastructure.ContactForm;

/// <summary>Sends Contact us tickets to the real Zendesk, with the same retries as the other Zendesk calls.</summary>
public sealed class ZendeskContactTicketGateway : IContactTicketGateway
{
    private readonly IZendeskApi _api;
    private readonly ResiliencePipeline _pipeline;
    private readonly ILogger<ZendeskContactTicketGateway> _logger;

    public ZendeskContactTicketGateway(
        IZendeskApi api, IOptions<PollySettings> settings, ILogger<ZendeskContactTicketGateway> logger)
    {
        _api = api;
        _logger = logger;
        _pipeline = ResiliencePipelineFactory.CreateRetryPipeline(settings.Value, logger);
    }

    public async Task<string> UploadAsync(string fileName, byte[] content, CancellationToken cancellationToken)
    {
        // A new stream for each attempt: a retry cannot read a stream that an attempt has read.
        var response = await ResiliencePipelineHelper.ExecuteWithResilienceAsync(
            _pipeline,
            () => _api.UploadFile(fileName, new MemoryStream(content, writable: false)),
            "Upload Contact us attachment",
            _logger,
            errorFactory: ex => new ZendeskApiException("Failed to upload a Contact us attachment.", ex));

        var token = response?.Upload?.Token;
        return string.IsNullOrWhiteSpace(token)
            ? throw new ZendeskApiException("Zendesk did not return an upload token.")
            : token;
    }

    public async Task<long> CreateTicketAsync(
        CreateTicketRequestDto ticket, string idempotencyKey, CancellationToken cancellationToken)
    {
        var response = await ResiliencePipelineHelper.ExecuteWithResilienceAsync(
            _pipeline,
            () => _api.CreateTicketIdempotent(ZendeskMapper.ToEntity(ticket), idempotencyKey),
            "Create Contact us ticket",
            _logger,
            errorFactory: ex => new ZendeskApiException("Failed to create a Contact us ticket.", ex));

        var ticketId = response?.Ticket?.Id ?? 0;
        return ticketId > 0
            ? ticketId
            : throw new ZendeskApiException("Zendesk did not return a ticket id.");
    }
}
