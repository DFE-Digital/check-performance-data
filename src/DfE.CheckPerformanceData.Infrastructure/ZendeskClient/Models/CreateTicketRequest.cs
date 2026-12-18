using Newtonsoft.Json;
using System.Collections.Generic;

namespace DfE.CheckPerformanceData.Infrastructure.ZendeskClient.Models
{
    public sealed class CreateTicketRequest
    {
        [JsonProperty("ticket")]
        public CreateTicketBody? Ticket { get; set; }
    }

    public sealed class CreateTicketBody
    {
        [JsonProperty("subject")]
        public string? Subject { get; set; }

        [JsonProperty("external_id", NullValueHandling = NullValueHandling.Ignore)]
        public string? ExternalId { get; set; }

        [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
        public string? Status { get; set; }

        [JsonProperty("group_id")]
        public long? GroupId { get; set; }

        [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)]
        public string? Type { get; set; }

        [JsonProperty("comment")]
        public CreateTicketComment? Comment { get; set; }

        [JsonProperty("requester_id")]
        public long? RequesterId { get; set; }

        [JsonProperty("priority", NullValueHandling = NullValueHandling.Ignore)]
        public string? Priority { get; set; }

        [JsonProperty("custom_fields")]
        public List<CustomField>? CustomFields { get; set; }

        [JsonProperty("brand_id")]
        public long? BrandId { get; set; }

        [JsonProperty("ticket_form_id", NullValueHandling = NullValueHandling.Ignore)]
        public long? TicketFormId { get; set; }

        [JsonProperty("requester", NullValueHandling = NullValueHandling.Ignore)]
        public CreateTicketRequester? Requester { get; set; }
    }

    public sealed class CreateTicketRequester
    {
        [JsonProperty("name")]
        public string? Name { get; set; }

        [JsonProperty("email")]
        public string? Email { get; set; }
    }

    public sealed class CreateTicketComment
    {
        [JsonProperty("body")]
        public string? Body { get; set; }

        [JsonProperty("public")]
        public bool Public { get; set; }

        [JsonProperty("uploads", NullValueHandling = NullValueHandling.Ignore)]
        public List<string>? Uploads { get; set; }
    }
}
