using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Services;

namespace ShaydreCrm.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class WhatsAppController : ControllerBase
    {
        private readonly IWhatsAppService _whatsAppService;
        private readonly CustomerPdfService _pdfService;
        private readonly AppDbContext _db;   // <- use your actual DbContext class name

        public WhatsAppController(
            IWhatsAppService whatsAppService,
            CustomerPdfService pdfService,
            AppDbContext db)
        {
            _whatsAppService = whatsAppService;
            _pdfService = pdfService;
            _db = db;
        }

        [HttpPost("send-pdf")]
        public async Task<IActionResult> SendPdf([FromForm] SendWhatsAppPdfRequest request)
        {
            if (request.PdfFile == null || request.PdfFile.Length == 0)
                return BadRequest(new { message = "Please attach a valid PDF file." });

            if (string.IsNullOrWhiteSpace(request.PhoneNumber))
                return BadRequest(new { message = "Customer WhatsApp number is required." });

            // Convert uploaded IFormFile to byte[]
            using var memoryStream = new MemoryStream();
            await request.PdfFile.CopyToAsync(memoryStream);
            var pdfBytes = memoryStream.ToArray();

            var fileName = string.IsNullOrWhiteSpace(request.FileName)
                ? request.PdfFile.FileName
                : request.FileName;

            if (!fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                fileName += ".pdf";

            var isSent = await _whatsAppService.SendPdfAsync(
                request.PhoneNumber,
                pdfBytes,
                fileName,
                request.Caption ?? "Please find your document attached."
            );

            if (!isSent)
                return StatusCode(500, new { message = "Failed to send PDF via WhatsApp Cloud API." });

            return Ok(new { message = "PDF sent to WhatsApp successfully!" });
        }

        // NEW: auto-generate MOU from customer data and send
        [HttpPost("send-customer-mou/{customerId:int}")]
        public async Task<IActionResult> SendCustomerMou(int customerId, [FromBody] SendMouRequest? request)
        {
            // 1. Fetch customer from DB
            var customer = await _db.Customers
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == customerId);

            if (customer == null)
                return NotFound(new { message = "Customer not found." });

            // 2. Pick phone number: override from request, else customer's mobile
            var phone = !string.IsNullOrWhiteSpace(request?.PhoneNumber)
                ? request!.PhoneNumber
                : customer.Mobile;

            if (string.IsNullOrWhiteSpace(phone))
                return BadRequest(new { message = "Customer WhatsApp number is required." });

            var quotation = await _db.Quotations
    .AsNoTracking()
    .Include(q => q.Plot)
        .ThenInclude(p => p!.Location)
    .Where(q => q.CustomerId == customer.Id)
    .OrderByDescending(q => q.QuotationDate)
    .ThenByDescending(q => q.Id)
    .FirstOrDefaultAsync();

            if (quotation?.Plot == null)
                return BadRequest(new { message = "Fill plot details / create a quotation for this customer before sending the MOU." });


            // 3. Generate PDF
            byte[] pdfBytes;
            try
            {
                pdfBytes = _pdfService.Build(customer, quotation);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { message = "Failed to generate PDF.", detail = ex.Message });
            }

            // 4. File name
            var safeName = string.Concat((customer.CompanyName ?? "Customer")
                .Where(ch => char.IsLetterOrDigit(ch) || ch == ' ' || ch == '-'))
                .Trim().Replace(' ', '_');
            var fileName = $"MOU_{safeName}.pdf";

            // 5. Send via WhatsApp
            var isSent = await _whatsAppService.SendPdfAsync(
                phone,
                pdfBytes,
                fileName,
                request?.Caption ?? "Please find your MOU attached."
            );

            if (!isSent)
                return StatusCode(500, new { message = "Failed to send PDF via WhatsApp Cloud API." });

            return Ok(new { message = "MOU sent to WhatsApp successfully!" });
        }
        // Replace your existing DownloadCustomerMou action with this one (same route, same parameters).
        [HttpGet("download-customer-mou/{customerId:int}")]
        public async Task<IActionResult> DownloadCustomerMou(
            int customerId,
            [FromQuery] int? quotationId = null,
            [FromQuery] string process = "Direct Allotment")
        {
            var customer = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId);
            if (customer == null)
                return NotFound(new { message = "Customer not found." });

            // an agent may only download MOUs of their own customers
            var isAgent = User.IsInRole("Agent");
            var myAgentId = int.TryParse(User.FindFirst("agentId")?.Value, out var a) ? a : -1;
            if (isAgent && customer.AgentId != myAgentId)
                return NotFound(new { message = "Customer not found." });

            // the requested quotation, otherwise the latest one (ids only: the service loads the rest)
            var quotation = await _db.Quotations.AsNoTracking()
                .Where(q => q.CustomerId == customerId && (quotationId == null || q.Id == quotationId))
                .OrderByDescending(q => q.QuotationDate).ThenByDescending(q => q.Id)
                .Select(q => new { q.Id, q.MidcPlotRecordId, q.PlotId })
                .FirstOrDefaultAsync();

            if (quotation == null)
                return BadRequest(new { message = "No quotation saved for this customer yet. Please create a quotation first." });

            // a plot can come from the quotation or from the customer
            if (quotation.MidcPlotRecordId == null && quotation.PlotId == null &&
                customer.MidcPlotRecordId == null && string.IsNullOrWhiteSpace(customer.PlotNumber))
                return BadRequest(new { message = "No plot is selected for this customer or quotation. Please select a plot on the customer screen." });

            byte[] pdfBytes;
            try
            {
                // loads the plot record, old plot / location rows and builds the MOU
                pdfBytes = await _pdfService.BuildAsync(_db, customerId, quotation.Id, process);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { message = "Failed to generate PDF.", detail = ex.Message });
            }

            var safeName = string.Concat((customer.CompanyName ?? "Customer")
                .Where(ch => char.IsLetterOrDigit(ch) || ch == ' ' || ch == '-'))
                .Trim().Replace(' ', '_');

            return File(pdfBytes, "application/pdf", $"MOU_{safeName}.pdf");
        }
    }

    public class SendMouRequest
    {
        public string? PhoneNumber { get; set; }   // optional override
        public string? Caption { get; set; }
    }

    public class SendWhatsAppPdfRequest
    {
        public string PhoneNumber { get; set; } = string.Empty;
        public IFormFile? PdfFile { get; set; }
        public string? FileName { get; set; }
        public string? Caption { get; set; }
    }
}