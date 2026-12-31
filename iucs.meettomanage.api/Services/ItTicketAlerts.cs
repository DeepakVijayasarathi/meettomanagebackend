using System.Net;
using iucs.meettomanage.domain.Entities.Saas;

namespace iucs.meettomanage.api.Services;

/// <summary>
/// Emails the platform team when an IT ticket is raised. ItTickets:AlertEmail holds one or more
/// addresses separated by commas or semicolons; unset, the Marketing:LeadAlertEmail list is used.
/// Best effort: the ticket is already saved, so a mail failure is only logged.
/// </summary>
public class ItTicketAlerts(HttpClient http, IConfiguration configuration, ILogger<ItTicketAlerts> logger)
{
    public async Task NewTicketAsync(ItTicket ticket)
    {
        var configured = configuration["ItTickets:AlertEmail"] is { Length: > 0 } own ? own : configuration["Marketing:LeadAlertEmail"];
        var recipients = (configured ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var apiKey = configuration["Resend:ApiKey"];
        if (recipients.Length == 0 || string.IsNullOrWhiteSpace(apiKey))
        {
            logger.LogWarning("No email sent for IT ticket {Number}: set Resend:ApiKey and ItTickets:AlertEmail.", ticket.Number);
            return;
        }

        static string H(string? value) => WebUtility.HtmlEncode(value ?? "");
        var reference = $"IT-{ticket.Number:D4}";
        var from = configuration["Resend:From"] is { Length: > 0 } f ? f : "Meet to Manage <notifications@meettomanage.cloud>";
        var subject = $"New {ticket.Priority} ticket {reference}: {ticket.Title}".ReplaceLineEndings(" ");
        var html = $"<p><b>{H(reference)}</b> ({ticket.Type}, {ticket.Priority} priority) from " +
            $"<b>{H(ticket.ClientName ?? ticket.TenantName ?? "the platform team")}</b> {H(ticket.RaisedByName)} {H(ticket.RaisedByEmail)}</p>" +
            $"<p><b>{H(ticket.Title)}</b></p><p style=\"white-space:pre-wrap\">{H(ticket.Description)}</p>" +
            "<p>Open Todo Tickets to see any images and reply.</p>";

        // One send per address: a bad address doesn't stop the others getting the alert.
        foreach (var to in recipients)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails")
                {
                    Content = JsonContent.Create(new { from, to = new[] { to }, subject, html }),
                };
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
                using var response = await http.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                    logger.LogWarning("Resend refused the alert for IT ticket {Number} ({Status})", ticket.Number, (int)response.StatusCode);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Couldn't email the alert for IT ticket {Number}", ticket.Number);
            }
        }
    }
}
