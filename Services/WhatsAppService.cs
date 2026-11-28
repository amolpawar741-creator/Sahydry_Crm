using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ShaydreCrm.Api.Services
{
    public class WhatsAppService
    {
        private readonly HttpClient _http;
        private readonly string _phoneId;
        private readonly string _template;

        public WhatsAppService(HttpClient http, IConfiguration cfg)
        {
            _http = http;
            _phoneId = cfg["WhatsApp:PhoneNumberId"]!;
            _template = cfg["WhatsApp:TemplateName"]!;
            _http.BaseAddress = new Uri("https://graph.facebook.com/v21.0/");
            _http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", cfg["WhatsApp:Token"]);
        }

        // 1) Upload PDF bytes to Meta, get media id
        public async Task<string> UploadPdf(byte[] pdf, string fileName)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent("whatsapp"), "messaging_product");
            form.Add(new StringContent("application/pdf"), "type");

            var bytes = new ByteArrayContent(pdf);
            bytes.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            form.Add(bytes, "file", fileName);

            var res = await _http.PostAsync($"{_phoneId}/media", form);
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode) throw new Exception(body);
            return JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;
        }

        // 2) Send the document to the number using the approved template
        public async Task<string> SendPdf(string to, string mediaId, string fileName)
        {
            var payload = new
            {
                messaging_product = "whatsapp",
                to,
                type = "template",
                template = new
                {
                    name = _template,
                    language = new { code = "en" },
                    components = new[]
                    {
                        new
                        {
                            type = "header",
                            parameters = new[]
                            {
                                new
                                {
                                    type = "document",
                                    document = new { id = mediaId, filename = fileName }
                                }
                            }
                        }
                    }
                }
            };

            var content = new StringContent(JsonSerializer.Serialize(payload),
                                            Encoding.UTF8, "application/json");
            var res = await _http.PostAsync($"{_phoneId}/messages", content);
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode) throw new Exception(body);
            return body;
        }
    }
}