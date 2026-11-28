using Microsoft.AspNetCore.Mvc;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Services;

namespace ShaydreCrm.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class WhatsAppController : ControllerBase
    {
        private readonly WhatsAppService _wa;
        private readonly CustomerPdfService _pdf;
        private readonly AppDbContext _db;

        public WhatsAppController(WhatsAppService wa, CustomerPdfService pdf, AppDbContext db)
        {
            _wa = wa;
            _pdf = pdf;
            _db = db;
        }

        [HttpPost("customer/{id:int}")]
        public async Task<IActionResult> SendCustomerPdf(int id)
        {
            var c = await _db.Customers.FindAsync(id);
            if (c == null) return NotFound();

            var digits = new string((c.Mobile ?? "").Where(char.IsDigit).ToArray());
            var to = digits.Length == 10 ? "91" + digits : digits;   // India country code

            var pdf = _pdf.Build(c);
            var fileName = $"Profile_{c.Agent}.pdf".Replace(" ", "_");

            var mediaId = await _wa.UploadPdf(pdf, fileName);
            await _wa.SendPdf(to, mediaId, fileName);
            return Ok(new { sent = true });
        }
    }
}