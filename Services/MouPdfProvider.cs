using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;

namespace ShaydreCrm.Api.Services;

// Builds the MOU PDF with the same rules as WhatsAppController.DownloadCustomerMou.
// No agent check here: the endpoint that calls this must verify access to the customer.
public class MouPdfProvider(AppDbContext db, CustomerPdfService pdfService) : IMouPdfProvider
{
    public async Task<byte[]> GenerateMouPdfAsync(int customerId, int? quotationId)
    {
        // customer + the plot saved on it (MidcPlotRecords row)
        var customer = await db.Customers.AsNoTracking()
            .Include(c => c.MidcPlotRecord)
            .FirstOrDefaultAsync(c => c.Id == customerId)
            ?? throw new InvalidOperationException("Customer not found.");

        // quotations carry their plot as a MidcPlotRecord (new) or a Plots row (old)
        var query = db.Quotations.AsNoTracking()
            .Include(x => x.MidcPlotRecord)
            .Include(x => x.Plot).ThenInclude(p => p!.Location)
            .Where(x => x.CustomerId == customerId);

        if (quotationId.HasValue)
            query = query.Where(x => x.Id == quotationId.Value);

        var quotation = await query
            .OrderByDescending(x => x.QuotationDate)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("No quotation saved for this customer yet.");

        if (quotation.MidcPlotRecord == null && customer.MidcPlotRecord == null && quotation.Plot == null)
            throw new InvalidOperationException("No plot is saved for this customer. Select the plot on the customer first.");

        return pdfService.Build(customer, quotation, "Direct Allotment");
    }
}