using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;
using ShaydreCrm.Api.Services;
namespace ShaydreCrm.Api.Controllers;

public class ShareMouRequest
{
    public int? QuotationId { get; set; }
    public bool Email { get; set; } = true;
    public bool Sms { get; set; } = true;
    public int ValidDays { get; set; } = 7;
}

[ApiController]
public class MouShareController(AppDbContext db, MouNotificationService notify, IMouPdfProvider pdf, IConfiguration cfg) : ControllerBase
{
    // Staff (admin or agent) sends the MOU link to the customer by SMS and/or email
    [Authorize, HttpPost("api/customers/{id:int}/send-mou")]
    public async Task<IActionResult> Send(int id, ShareMouRequest req)
    {
        var c = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (c is null) return NotFound();
        if (!req.Email && !req.Sms) return BadRequest(new { message = "Choose email, SMS or both." });

        var hasQuotation = await db.Quotations.AnyAsync(q => q.CustomerId == id && q.PlotId != null
            && (req.QuotationId == null || q.Id == req.QuotationId));
        if (!hasQuotation)
            return BadRequest(new { message = "Create a quotation with a plot for this customer before sending the MOU." });

        var link = new MouLink
        {
            Code = NewCode(),
            CustomerId = id,
            QuotationId = req.QuotationId,
            ExpiresAt = DateTime.UtcNow.AddDays(Math.Clamp(req.ValidDays, 1, 30))
        };
        db.MouLinks.Add(link);
        await db.SaveChangesAsync();

        var url = $"{cfg["Mou:PublicApiUrl"]!.TrimEnd('/')}/m/{link.Code}";
        var name = string.IsNullOrWhiteSpace(c.ContactPerson) ? c.CompanyName : c.ContactPerson;

        SendResult? email = null, sms = null;
        if (req.Email)
            email = string.IsNullOrWhiteSpace(c.Email) ? new SendResult(false, "Customer has no email.") : await notify.SendEmailAsync(c.Email, name, url);
        if (req.Sms)
            sms = string.IsNullOrWhiteSpace(c.Mobile) ? new SendResult(false, "Customer has no mobile.") : await notify.SendSmsAsync(c.Mobile, name, url);

        return Ok(new { link = url, expiresAt = link.ExpiresAt, email, sms });
    }

    // Public: the customer opens the link and gets the PDF (no login). Short code, expires, can be revoked by deleting the row.
    [AllowAnonymous, HttpGet("/m/{code}")]
    public async Task<IActionResult> Download(string code)
    {
        var l = await db.MouLinks.FirstOrDefaultAsync(x => x.Code == code);
        if (l is null || l.ExpiresAt < DateTime.UtcNow)
            return NotFound("This link is invalid or has expired. Please contact Sahyadri Industrial Consultancy for a new one.");

        l.DownloadCount++;
        await db.SaveChangesAsync();

        try
        {
            var bytes = await pdf.GenerateMouPdfAsync(l.CustomerId, l.QuotationId);
            return File(bytes, "application/pdf", $"MOU_{l.CustomerId}.pdf");
        }
        catch (InvalidOperationException ex) { return NotFound(ex.Message); }
        catch (Exception) { return StatusCode(500, "Could not generate the document. Please contact Sahyadri Industrial Consultancy."); }
    }

    private static string NewCode()
    {
        const string chars = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return new string(Enumerable.Range(0, 8).Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());
    }
}