using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
namespace ShaydreCrm.Api.Services;

// Builds the MOU PDF exactly like WhatsAppController.DownloadCustomerMou does
public class MouPdfProvider(AppDbContext db, CustomerPdfService pdfService) : IMouPdfProvider
{
    public async Task<byte[]> GenerateMouPdfAsync(int customerId, int? quotationId)
    {
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId)
            ?? throw new InvalidOperationException("Customer not found.");

        var q = db.Quotations.AsNoTracking()
            .Include(x => x.Plot).ThenInclude(p => p!.Location)
            .Where(x => x.CustomerId == customerId);
        if (quotationId.HasValue) q = q.Where(x => x.Id == quotationId.Value);

        var quotation = await q.OrderByDescending(x => x.QuotationDate).ThenByDescending(x => x.Id).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("No quotation saved for this customer yet.");

        if (quotation.Plot == null)
            throw new InvalidOperationException("The quotation has no plot selected.");

        return pdfService.Build(customer, quotation, "Direct Allotment");
    }
}