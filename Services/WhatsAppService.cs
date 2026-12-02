using Microsoft.Extensions.Options;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ShaydreCrm.Api.Services
{
    public class WhatsAppSettings
    {
        public string ApiVersion { get; set; } = "v25.0";
        public string PhoneNumberId { get; set; } = string.Empty;
        public string AccessToken { get; set; } = string.Empty;
    }

    public interface IWhatsAppService
    {
        Task<bool> SendPdfAsync(string recipientPhone, byte[] pdfBytes, string fileName, string caption = "");
    }

    public class WhatsAppService : IWhatsAppService
    {
        private readonly HttpClient _httpClient;
        private readonly WhatsAppSettings _settings;

        public WhatsAppService(HttpClient httpClient, IOptions<WhatsAppSettings> settings)
        {
            _httpClient = httpClient;
            _settings = settings.Value;
        }

        public async Task<bool> SendPdfAsync(string recipientPhone, byte[] pdfBytes, string fileName, string caption = "")
        {
            // Clean phone number (ensure format like "917666382332" without '+' or spaces)
            var cleanPhone = new string(recipientPhone.Where(char.IsDigit).ToArray());

            // 1. Upload PDF to WhatsApp Media API
            var mediaId = await UploadPdfMediaAsync(pdfBytes, fileName);
            if (string.IsNullOrEmpty(mediaId))
                return false;

            // 2. Send Document Message using Media ID
            var messageUrl = $"https://graph.facebook.com/{_settings.ApiVersion}/{_settings.PhoneNumberId}/messages";

            var payload = new
            {
                messaging_product = "whatsapp",
                recipient_type = "individual",
                to = cleanPhone,
                type = "document",
                document = new
                {
                    id = mediaId,
                    filename = fileName,
                    caption = caption
                }
            };

            var request = new HttpRequestMessage(HttpMethod.Post, messageUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.AccessToken);
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync();
                throw new Exception($"WhatsApp Message Error ({response.StatusCode}): {err}");
            }
            return response.IsSuccessStatusCode;
        }

        private async Task<string?> UploadPdfMediaAsync(byte[] pdfBytes, string fileName)
        {
            var uploadUrl = $"https://graph.facebook.com/{_settings.ApiVersion}/{_settings.PhoneNumberId}/media";

            using var form = new MultipartFormDataContent();
            form.Add(new StringContent("whatsapp"), "messaging_product");

            var fileContent = new ByteArrayContent(pdfBytes);
            fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("application/pdf");
            form.Add(fileContent, "file", fileName);

            var request = new HttpRequestMessage(HttpMethod.Post, uploadUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.AccessToken);
            request.Content = form;

            var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync();
                var tokenPreview = string.IsNullOrEmpty(_settings.AccessToken)
                    ? "EMPTY_TOKEN"
                    : $"{_settings.AccessToken[..6]}... (len: {_settings.AccessToken.Length})";
                throw new Exception($"URL: {uploadUrl} | Token: {tokenPreview} | Meta Error: {err}");
            }

            var jsonResponse = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(jsonResponse);
            return doc.RootElement.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
        }
    }
}