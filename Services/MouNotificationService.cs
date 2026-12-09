using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using System.Net.Http.Json;
namespace ShaydreCrm.Api.Services;

// Implement this by reusing the code behind whatsapp/download-customer-mou/{id}
public interface IMouPdfProvider
{
    Task<byte[]> GenerateMouPdfAsync(int customerId, int? quotationId);
}

public record SendResult(bool Sent, string? Error = null);

// NuGet: MailKit
// appsettings.json:
//  "Smtp": { "Host": "smtp.example.com", "Port": 587, "User": "...", "Password": "...", "From": "Sahyadri <no-reply@yourdomain.com>" },
//  "Sms":  { "AuthKey": "...", "TemplateId": "...", "Sender": "..." },      // MSG91 (DLT-registered template)
//  "Mou":  { "PublicApiUrl": "https://sahyadriapi.runasp.net" }
public class MouNotificationService(IConfiguration cfg, IHttpClientFactory httpFactory, ILogger<MouNotificationService> log)
{
    public async Task<SendResult> SendEmailAsync(string to, string customerName, string link)
    {
        try
        {
            var s = cfg.GetSection("Smtp");

            var msg = new MimeMessage();
            msg.From.Add(MailboxAddress.Parse(s["From"]!));
            msg.To.Add(MailboxAddress.Parse(to));
            msg.Subject = "Your MOU document - Sahyadri Industrial Consultancy";
            msg.Body = new BodyBuilder
            {
                HtmlBody = $"<p>Dear {System.Net.WebUtility.HtmlEncode(customerName)},</p>" +
                           $"<p>Please download your MOU document using the link below:</p>" +
                           $"<p><a href=\"{link}\">Download MOU (PDF)</a></p>" +
                           $"<p>This link is valid for a limited time.</p><p>Regards,<br>Sahyadri Industrial Consultancy</p>",
                TextBody = $"Dear {customerName},\n\nDownload your MOU: {link}\n\nThis link is valid for a limited time.\n\nRegards,\nSahyadri Industrial Consultancy"
            }.ToMessageBody();

            var host = s["Host"]?.Trim();
            if (string.IsNullOrWhiteSpace(host)) throw new InvalidOperationException("Smtp:Host is not configured.");
            if (string.IsNullOrWhiteSpace(s["User"]) || string.IsNullOrWhiteSpace(s["Password"]))
                throw new InvalidOperationException("Smtp:User / Smtp:Password are not configured.");


            //using var client = new MailKit.Net.Smtp.SmtpClient();
            using var client = new MailKit.Net.Smtp.SmtpClient(new MailKit.ProtocolLogger("smtp.log"));
            log.LogWarning("SMTP host = [{Host}] port = [{Port}]", s["Host"], s["Port"]);
            //await client.ConnectAsync(s["Host"], int.Parse(s["Port"] ?? "587"), SecureSocketOptions.StartTls);
            await client.ConnectAsync("smtp.gmail.com", 465, SecureSocketOptions.SslOnConnect);


            await client.AuthenticateAsync(s["User"], s["Password"]);
            await client.SendAsync(msg);
            await client.DisconnectAsync(true);
            return new SendResult(true);
        }
        catch (Exception ex) { log.LogError(ex, "Email failed"); return new SendResult(false, ex.Message); }
    }

    // MSG91 Flow API (verify the payload against MSG91's current docs and your DLT template variables)
    public async Task<SendResult> SendSmsAsync(string mobile10, string customerName, string link)
    {
        try
        {
            var s = cfg.GetSection("Sms");
            var templateId = s["TemplateId"]?.Trim();
            var authKey = s["AuthKey"]?.Trim();

            if (string.IsNullOrWhiteSpace(templateId))
                return new SendResult(false, "Sms:TemplateId is missing in appsettings.json");
            if (string.IsNullOrWhiteSpace(authKey))
                return new SendResult(false, "Sms:AuthKey is missing in appsettings.json");

            var http = httpFactory.CreateClient();
            var req = new HttpRequestMessage(HttpMethod.Post, "https://control.msg91.com/api/v5/flow/")
            {
                Content = JsonContent.Create(new
                {
                    template_id = templateId,
                    short_url = "0",
                    recipients = new[] { new Dictionary<string, string> {
                    ["mobiles"] = "91" + mobile10,
                    ["name"] = customerName,     // template variable ##name##
                    ["link"] = link              // template variable ##link##
                } }
                })
            };
            req.Headers.Add("authkey", authKey);
            var res = await http.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            return res.IsSuccessStatusCode ? new SendResult(true) : new SendResult(false, body);
        }
        catch (Exception ex) { log.LogError(ex, "SMS failed"); return new SendResult(false, ex.Message); }
    }

}