using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;
namespace ShaydreCrm.Api.Controllers;

[ApiController, Authorize, Route("api/quotations")]
public class QuotationsController(AppDbContext db) : ControllerBase
{
    public record ScheduleRow(string Milestone, decimal Percent);
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    static readonly List<ScheduleRow> DefaultSchedule = new()
    {
        new("MOU Signing / Work Commencement", 5), new("Application / Documentation / Processing Stage", 5),
        new("LAC / Offer Stage", 50), new("Allotment / Compliance Stage", 25), new("Final Coordination / Possession Support", 15)
    };

    [HttpGet]
    public async Task<IActionResult> List(int? customerId)
    {
        var rows = await db.Quotations.AsNoTracking().Include(q => q.Customer).Include(q => q.Payments)
            .Where(q => customerId == null || q.CustomerId == customerId).OrderByDescending(q => q.Id).Take(300).ToListAsync();
        return Ok(rows.Select(q => {
            var paid = q.Payments.Sum(p => p.Amount) + 0m;
            return new
            {
                q.Id,
                q.QuotationNo,
                q.QuotationDate,
                Customer = q.Customer!.CompanyName,
                q.CustomerId,
                q.AreaSqm,
                q.PlotValue,
                q.ConsultancyFee,
                q.GstAmount,
                q.GrandTotal,
                q.AdvanceAmount,
                Paid = paid,
                Payments = q.Payments.OrderBy(p => p.PaymentDate).ThenBy(p => p.Id)
                    .Select(p => new { p.Id, p.PaymentDate, p.Amount, p.Mode, p.Reference }).ToList(),
                Outstanding = q.GrandTotal - q.AdvanceAmount - paid,
                PaymentStatus = q.GrandTotal - q.AdvanceAmount - paid <= 0 ? "Paid" : paid + q.AdvanceAmount > 0 ? "Partial" : "Unpaid"
            };
        }));
    }

    [HttpPost]
    public async Task<IActionResult> Create(QuotationCreate d)
    {
        if (d.AreaSqm <= 0 || d.ConsultancyRate < 0 || d.MidcRate < 0) return BadRequest(new { message = "Area and rates must be positive." });
        var grand = d.AreaSqm * d.ConsultancyRate * (1 + d.GstPercent / 100);
        if (d.AdvanceAmount > grand) return BadRequest(new { message = "Advance cannot exceed the total payable." });
        if (!await db.Customers.AnyAsync(c => c.Id == d.CustomerId)) return NotFound();

        // the quotation plot is a MidcPlotRecords row, and it must be the one saved on the customer
        if (d.MidcPlotRecordId != null &&
            !await db.Customers.AnyAsync(c => c.Id == d.CustomerId && c.MidcPlotRecordId == d.MidcPlotRecordId))
            return BadRequest(new { message = "This plot is not linked to the selected customer." });

        // use the plot sent from the screen, otherwise the one saved on the customer
        int? plotRecordId = d.MidcPlotRecordId ??
            await db.Customers.Where(c => c.Id == d.CustomerId).Select(c => c.MidcPlotRecordId).FirstOrDefaultAsync();

        // payment schedule typed in on the screen: [{ milestone, percent }], must total 100%
        string? schedule = null;
        if (!string.IsNullOrWhiteSpace(d.PaymentSchedule))
        {
            List<ScheduleRow>? rows;
            try { rows = JsonSerializer.Deserialize<List<ScheduleRow>>(d.PaymentSchedule, Json); } catch { rows = null; }
            if (rows is null || rows.Count == 0 || rows.Any(r => string.IsNullOrWhiteSpace(r.Milestone) || r.Percent < 0))
                return BadRequest(new { message = "The payment schedule is not valid." });
            if (Math.Abs(rows.Sum(r => r.Percent) - 100m) > 0.01m)
                return BadRequest(new { message = "The payment schedule must add up to 100%." });
            schedule = JsonSerializer.Serialize(rows);
        }

        var q = new Quotations
        {
            CustomerId = d.CustomerId,
            MidcPlotRecordId = plotRecordId,
            AreaSqm = d.AreaSqm,
            MidcRate = d.MidcRate,
            ConsultancyRate = d.ConsultancyRate,
            GstPercent = d.GstPercent,
            AdvanceAmount = d.AdvanceAmount,
            PaymentTerms = d.PaymentTerms,
            ValidUntil = d.ValidUntil,
            Remarks = d.Remarks,
            PaymentSchedule = schedule
        };
        db.Quotations.Add(q);
        var cust = await db.Customers.FindAsync(d.CustomerId);
        if (cust!.Stage < PipelineStage.QuotationSubmitted) cust.Stage = PipelineStage.QuotationSubmitted;
        await db.SaveChangesAsync();
        await db.Entry(q).ReloadAsync();                       // read DB-computed columns
        return Ok(q);
    }

    [HttpPost("{id:int}/payments")]
    public async Task<IActionResult> AddPayment(int id, PaymentCreate d)
    {
        var q = await db.Quotations.Include(x => x.Payments).FirstOrDefaultAsync(x => x.Id == id);
        if (q is null) return NotFound();
        var outstanding = q.GrandTotal - q.AdvanceAmount - q.Payments.Sum(p => p.Amount);
        if (d.Amount <= 0 || d.Amount > outstanding) return BadRequest(new { message = $"Amount must be between 0 and {outstanding:N2}." });
        db.Payments.Add(new Payment { QuotationId = id, PaymentDate = d.PaymentDate, Amount = d.Amount, Mode = d.Mode, Reference = d.Reference });
        await db.SaveChangesAsync(); return Ok();
    }

    // The plot saved on the selected customer (a MidcPlotRecords row), with its area and rate
    [HttpGet("customer-plots/{customerId:int}")]
    public async Task<IActionResult> CustomerPlots(int customerId)
    {
        var recordId = await db.Customers.Where(c => c.Id == customerId)
            .Select(c => c.MidcPlotRecordId).FirstOrDefaultAsync();
        if (recordId is null) return Ok(Array.Empty<object>());

        return Ok(await db.MidcPlotRecords.AsNoTracking().Where(r => r.Id == recordId)
            .Select(r => new { r.Id, Location = r.IndustrialArea, r.PlotNumber, r.AreaSqm, r.RatePerSqm })
            .ToListAsync());
    }

    // Everything the customer screen saved, so the quotation form can prefill from it
    [HttpGet("customer-defaults/{customerId:int}")]
    public async Task<IActionResult> CustomerDefaults(int customerId)
    {
        var isAgent = User.IsInRole("Agent");
        var agentId = int.TryParse(User.FindFirst("agentId")?.Value, out var a) ? a : -1;

        var c = await db.Customers.AsNoTracking().Include(x => x.MidcPlotRecord)
            .FirstOrDefaultAsync(x => x.Id == customerId && (!isAgent || x.AgentId == agentId));
        if (c is null) return NotFound();

        var rec = c.MidcPlotRecord;
        return Ok(new
        {
            c.Id,
            c.CompanyName,
            c.ContactPerson,
            c.Mobile,
            c.Email,
            c.Address,
            c.District,
            // values typed on the customer screen win; the plot record is only a fallback
            AreaSqm = c.AreaSqm > 0 ? c.AreaSqm : (decimal)(rec?.AreaSqm ?? 0),
            MidcRate = c.MidcRate > 0 ? c.MidcRate : (decimal)(rec?.RatePerSqm ?? 0),
            c.ConsultancyRate,
            c.PaymentSchedule,
            Plot = rec == null ? null : new { rec.Id, Location = rec.IndustrialArea, rec.PlotNumber, rec.AreaSqm, rec.RatePerSqm }
        });
    }

    // ---------- PDF: follows the "Commercial Offer / Quotation" format ----------
    static readonly CultureInfo In = new("en-IN");
    static string Inr(decimal v) => "₹" + v.ToString("#,##0.##", In) + "/-";

    // first non-blank value, otherwise "-" (needed because "" does not fall through ??)
    static string Pick(params string?[] v) => v.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "-";

    static string Words(long n)
    {
        if (n == 0) return "Zero";
        string[] one = { "", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve", "Thirteen",
            "Fourteen", "Fifteen", "Sixteen", "Seventeen", "Eighteen", "Nineteen" };
        string[] ten = { "", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety" };
        string Below100(long x) => x < 20 ? one[x] : ten[x / 10] + (x % 10 > 0 ? "-" + one[x % 10] : "");
        string Below1000(long x) => (x >= 100 ? one[x / 100] + " Hundred" + (x % 100 > 0 ? " " : "") : "") + (x % 100 > 0 ? Below100(x % 100) : "");
        var parts = new List<string>();
        foreach (var (div, name) in new[] { (10000000L, "Crore"), (100000L, "Lakh"), (1000L, "Thousand") })
        {
            if (n >= div) { parts.Add(Below1000(n / div) + " " + name); n %= div; }
        }
        if (n > 0) parts.Add(Below1000(n));
        return string.Join(" ", parts);
    }

    static readonly string[] Scope = {
        "Preliminary discussion and coordination regarding the identified MIDC plot.",
        "Guidance regarding the MIDC / MILAAP application process.",
        "Documentation checklist and assistance in compiling application documents.",
        "Application and procedural coordination within the agreed scope.",
        "Guidance for project profile / DPR-related documentation, wherever required.",
        "Follow-up and coordination regarding LAC / offer / allotment stages.",
        "Assistance in understanding MIDC communications and procedural requirements.",
        "Reasonable coordination support up to the agreed stage of the MIDC process." };
    static readonly string[] Responsibilities = {
        "Provide correct and genuine KYC, company and project documents.", "Meet applicable MIDC eligibility conditions.",
        "Make all MIDC and Government payments within the prescribed time.", "Sign and submit documents wherever required.",
        "Respond promptly to MIDC queries and requirements.", "Bear Government, statutory, legal, registration and third-party charges." };
    static readonly string[] Terms = {
        "The MIDC Plot Value and Consultancy & Facilitation Fee are separate commercial components.",
        "The Consultancy Fee is payable to Sahyadri Workforce Private Limited for professional consultancy, coordination and facilitation services.",
        "The MIDC Plot Value is not a payment to Sahyadri Workforce Private Limited.",
        "The final MIDC amount shall be governed by the official demand / offer / allotment issued by MIDC.",
        "Any increase in MIDC demand, Government charges or statutory charges shall be borne by the Customer.",
        "Milestone consultancy payments shall become due upon completion of the respective agreed stage.",
        "Timelines are indicative and depend on MIDC, LAC, Government authorities, document submission and Customer compliance.",
        "The Customer shall be responsible for the correctness and genuineness of all documents and information submitted to MIDC.",
        "The Customer shall not represent Sahyadri Workforce Private Limited as an officer, employee or authorised representative of MIDC.",
        "If the Customer proceeds directly or through any third party with the identified plot/opportunity introduced or facilitated by Sahyadri, the agreed consultancy fee shall remain payable as per the MOU.",
        "Any specialised legal, architectural, technical, survey, financial or other professional work outside this scope shall be charged separately if required.",
        "Any change in MIDC policy, Government rules, rates or procedures shall apply to the Customer.",
        "Any refund of amounts paid to MIDC shall be governed by applicable MIDC rules. Consultancy fees shall be governed by the MOU.",
        "This quotation shall be read together with the detailed MOU executed between the parties." };
    static readonly string[] Exclusions = {
        "MIDC land premium / plot cost and any official MIDC demand.",
        "Government taxes, statutory charges, stamp duty and registration charges.",
        "Lease, infrastructure and development charges raised by MIDC.",
        "Legal, architect, surveyor, technical or other third-party professional fees.",
        "Penalty or interest arising due to Customer delay/default.",
        "Any additional Government / MIDC demand or cost arising from change in policy or requirement." };

    [HttpGet("{id:int}/pdf")]
    public async Task<IActionResult> Pdf(int id)
    {
        var q = await db.Quotations.AsNoTracking()
            .Include(x => x.Customer).ThenInclude(c => c!.MidcPlotRecord)   // fallback: the plot saved on the customer
            .Include(x => x.MidcPlotRecord)
            .Include(x => x.Plot).ThenInclude(p => p!.Location)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (q is null) return NotFound();

        // amounts follow the screen: fee = area x consultancy rate, plot value = area x MIDC rate
        decimal fee = q.AreaSqm * q.ConsultancyRate, plotValue = q.AreaSqm * q.MidcRate;
        decimal gst = q.GstPercent > 0 ? fee * q.GstPercent / 100 : 0m;
        decimal total = plotValue + fee + gst;

        // the quotation's own plot first, then the customer's saved plot, then the old Plots table
        var rec = q.MidcPlotRecord ?? q.Customer?.MidcPlotRecord;
        string location = Pick(rec?.IndustrialArea, q.Plot?.Location?.Name, q.Customer?.MidcPlotRecord?.District);
        string plotNo = Pick(rec?.PlotNumber, q.Plot?.PlotNumber);

        int validDays = q.ValidUntil is DateTime vu ? Math.Max(0, (vu.Date - q.QuotationDate.Date).Days) : 15;

        List<ScheduleRow> schedule;
        try { schedule = (string.IsNullOrWhiteSpace(q.PaymentSchedule) ? null : JsonSerializer.Deserialize<List<ScheduleRow>>(q.PaymentSchedule, Json)) ?? DefaultSchedule; }
        catch { schedule = DefaultSchedule; }

        void Header(IContainer c) => c.Column(h =>
        {
            h.Item().Text("SAHYADRI WORKFORCE PRIVATE LIMITED").Bold().FontSize(15).FontColor(Colors.Blue.Darken3);
            h.Item().Text("Flat No. 06, Mitika Apartment, Tapkir Chowk, Kalewadi, Pune – 411017").FontSize(9);
            h.Item().Text("Email: anees@sahyadriworkforce.com | Contact: 9067107666").FontSize(9);
            h.Item().PaddingTop(4).Text("COMMERCIAL OFFER / QUOTATION").Bold().FontSize(12);
        });
        IContainer Box(IContainer c) => c.Border(0.5f).BorderColor(Colors.Grey.Medium).Padding(4);
        void Title(ColumnDescriptor c, string t) => c.Item().PaddingTop(6).Text(t).Bold().FontSize(11).FontColor(Colors.Blue.Darken3);
        void Bullets(ColumnDescriptor c, string[] items, bool numbered = false)
        {
            for (int i = 0; i < items.Length; i++) c.Item().Text((numbered ? $"{i + 1}. " : "• ") + items[i]);
        }
        void Table(ColumnDescriptor c, string[] heads, float[] widths, IEnumerable<string[]> rows, bool boldLast = false)
        {
            var list = rows.ToList();
            c.Item().Table(t =>
            {
                t.ColumnsDefinition(cd => { foreach (var w in widths) cd.RelativeColumn(w); });
                foreach (var h in heads) t.Cell().Element(Box).Background(Colors.Grey.Lighten3).Text(x => x.Span(h).Bold());
                for (int r = 0; r < list.Count; r++)
                    for (int k = 0; k < list[r].Length; k++)
                    {
                        string text = list[r][k];                       // copies, so the lambda keeps this cell's values
                        bool bold = boldLast && r == list.Count - 1;
                        t.Cell().Element(Box).Text(x => { var span = x.Span(text); if (bold) span.Bold(); });
                    }
            });
        }

        var bytes = Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4); page.Margin(36); page.DefaultTextStyle(t => t.FontSize(10));
            page.Header().Element(Header);
            page.Content().PaddingVertical(10).Column(c =>
            {
                c.Spacing(5);
                Table(c, new[] { "Quotation No.", "Date", "Validity", "Process" }, new[] { 3f, 1.3f, 1f, 1.5f },
                    new[] { new[] { q.QuotationNo ?? "-", $"{q.QuotationDate:dd/MM/yyyy}", $"{validDays} Days", "MIDC / MILAAP" } });
                c.Item().PaddingTop(4).Text($"To: Customer / Company Name: {q.Customer!.CompanyName}").Bold();
                c.Item().Text($"Address: {q.Customer.Address}");
                c.Item().Text($"Subject: Commercial Offer for MIDC Industrial Plot Consultancy & Facilitation – {location}, Plot {plotNo}.");

                Title(c, "1. OFFER DETAILS");
                c.Item().Text($"Sahyadri Workforce Private Limited is pleased to submit this commercial offer for consultancy, coordination and facilitation services relating to the proposed MIDC industrial plot at {location}.");
                Table(c, new[] { "Particulars", "Details" }, new[] { 2f, 3f }, new[] {
                    new[] { "MIDC Location", location }, new[] { "Plot No.", plotNo },
                    new[] { "Plot Area", $"{q.AreaSqm.ToString("#,##0.##", In)} Sq. Mtrs." },
                    new[] { "MIDC Rate / Present Value", $"₹{q.MidcRate.ToString("#,##0.##", In)} Per Sq. Mtr." },
                    new[] { "MIDC Plot Value", Inr(plotValue) },
                    new[] { "Consultancy & Facilitation Fee", $"₹{q.ConsultancyRate.ToString("#,##0.##", In)} per Sq. Mtr." },
                    new[] { "Total Consultancy Fee", Inr(fee) } });

                Title(c, "2. TOTAL COMMERCIAL");
                var calcRows = new List<string[]> {
                    new[] { "MIDC Plot Value", $"{q.AreaSqm:#,##0.##} × ₹{q.MidcRate:#,##0.##}", Inr(plotValue) },
                    new[] { "Consultancy & Facilitation Fee", $"{q.AreaSqm:#,##0.##} × ₹{q.ConsultancyRate:#,##0.##}", Inr(fee) } };
                if (gst > 0) calcRows.Add(new[] { $"GST @ {q.GstPercent}% on consultancy fee", "", Inr(gst) });
                calcRows.Add(new[] { "TOTAL COMMERCIAL VALUE", "", Inr(total) });
                Table(c, new[] { "Component", "Calculation", "Amount" }, new[] { 3f, 3f, 2f }, calcRows, boldLast: true);
                c.Item().Text($"Total Commercial Value: ₹{total.ToString("#,##0.##", In)} (Rupees {Words((long)Math.Round(total))} Only).").Bold();
                c.Item().Text("Important: The MIDC Plot Value is subject to the final official demand / offer / allotment communication issued by MIDC. Any difference in official MIDC demand shall be payable by the Customer.");
                c.Item().Text($"Contact Person: {q.Customer.ContactPerson}. Mobile: {q.Customer.Mobile}" + (string.IsNullOrWhiteSpace(q.Customer.Email) ? "" : $" Email: {q.Customer.Email}"));

                Title(c, "3. CONSULTANCY FEE PAYMENT SCHEDULE");
                var sched = schedule.Select((s, i) => new[] { $"{i + 1}", s.Milestone, $"{s.Percent:0.##}%", Inr(Math.Round(fee * s.Percent / 100, 2)) }).ToList();
                sched.Add(new[] { "", "TOTAL", $"{schedule.Sum(s => s.Percent):0.##}%", Inr(Math.Round(fee * schedule.Sum(s => s.Percent) / 100, 2)) });
                Table(c, new[] { "Stage", "Milestone", "%", "Amount" }, new[] { 0.8f, 4f, 1f, 2.2f }, sched, boldLast: true);
                if (q.AdvanceAmount > 0) c.Item().Text($"Advance received: {Inr(q.AdvanceAmount)}");
                if (!string.IsNullOrWhiteSpace(q.PaymentTerms)) c.Item().Text($"Payment terms: {q.PaymentTerms}");

                Title(c, "4. SCOPE OF CONSULTANCY SERVICES"); Bullets(c, Scope);
                Title(c, "5. CUSTOMER RESPONSIBILITIES"); Bullets(c, Responsibilities);
                Title(c, "6. MIDC / GOVERNMENT PAYMENTS");
                c.Item().Text("All payments payable to MIDC or any Government / statutory authority shall be paid by the Customer separately through the official MIDC / MILAAP system or other prescribed payment method. Such payments may include land premium, application/processing charges, EMD/security deposit, lease-related charges, development/infrastructure charges, stamp duty, registration charges and any additional official demand, wherever applicable.");
                Title(c, "7. COMMERCIAL TERMS & CONDITIONS"); Bullets(c, Terms, numbered: true);
                Title(c, "8. EXCLUSIONS"); Bullets(c, Exclusions);
                Title(c, "9. VALIDITY OF OFFER");
                c.Item().Text($"This quotation is valid for {validDays} days from the date of issue, unless extended by Sahyadri Workforce Private Limited in writing. Commercial terms may be revised after expiry of the validity period.");
                Title(c, "10. IMPORTANT DISCLAIMER");
                c.Item().Text("Sahyadri Workforce Private Limited is acting as a consultant and facilitator. This quotation does not constitute sale, transfer or ownership of MIDC land by Sahyadri Workforce Private Limited. Final decisions relating to eligibility, allotment, rate, approval, LAC, offer letter, allotment and possession remain with the competent MIDC authority.");
                Title(c, "11. GOVERNING LAW & DISPUTE RESOLUTION");
                c.Item().Text("This quotation and the subsequent MOU shall be governed by applicable laws of India and Maharashtra. Any dispute shall first be attempted to be resolved mutually. If not resolved, the dispute resolution mechanism agreed in the MOU shall apply.");
                if (!string.IsNullOrWhiteSpace(q.Remarks)) c.Item().Text($"Remarks: {q.Remarks}");

                Title(c, "12. CUSTOMER ACCEPTANCE");
                c.Item().Text("We have read and understood the above commercial offer, including the MIDC plot value, consultancy fee, payment schedule and terms & conditions, and hereby accept the same.");
                Table(c, new[] { "Customer / Company Name", "For SAHYADRI WORKFORCE PRIVATE LIMITED" }, new[] { 1f, 1f }, new[] {
                    new[] { q.Customer.CompanyName ?? "", "Authorised Signatory" },
                    new[] { "Signature:\n\n", "Signature:\n\n" },
                    new[] { $"Date: {q.QuotationDate:dd/MM/yyyy}\nCompany Seal", $"Date: {q.QuotationDate:dd/MM/yyyy}" } });
            });
            page.Footer().AlignCenter().Text(t => { t.Span("Page "); t.CurrentPageNumber(); t.Span(" of "); t.TotalPages(); });
        })).GeneratePdf();
        return File(bytes, "application/pdf", $"{(q.QuotationNo ?? "Quotation").Replace('/', '-')}.pdf");
    }
    // ---------- PDF: Expression of Intent letter to the Hon'ble Minister (Industries) ----------
    const string MinisterName = "Shri. Dr. Uday Samant sir";   // change here if the Minister changes

    [HttpGet("{id:int}/interest-letter")]
    public async Task<IActionResult> InterestLetter(int id, string? turnover, string? investment, int? employees, string? existingAddress)
    {
        var q = await db.Quotations.AsNoTracking()
            .Include(x => x.Customer).ThenInclude(c => c!.MidcPlotRecord)
            .Include(x => x.MidcPlotRecord)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (q is null) return NotFound();

        var rec = q.MidcPlotRecord ?? q.Customer?.MidcPlotRecord;
        const string line = "__________";
        static string Fill(string? s) => string.IsNullOrWhiteSpace(s) ? "__________" : s.Trim();

        string company = Pick(q.Customer?.CompanyName, q.Customer?.ContactPerson);
        string location = Pick(rec?.IndustrialArea, rec?.District);
        string plotNo = Pick(rec?.PlotNumber);
        string area = q.AreaSqm.ToString("#,##0.##", In); 
        string address = Fill(q.Customer?.Address);
        string existing = Fill(existingAddress);
        string emp = employees is > 0 ? employees.ToString()! : line;
        string date = DateTime.Today.ToString("dd/MM/yyyy");

        var bytes = Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4); page.Margin(50);
            page.DefaultTextStyle(t => t.FontSize(11).LineHeight(1.4f));

            page.Header().Column(h =>
            {
                h.Item().Text(company.ToUpperInvariant()).Bold().FontSize(18).FontColor(Colors.Orange.Darken3);
                h.Item().LineHorizontal(1.5f).LineColor(Colors.Blue.Darken2);
            });

            page.Content().PaddingVertical(14).Column(c =>
            {
                c.Spacing(10);
                c.Item().Row(r =>
                {
                    r.RelativeItem().Text("TO,");
                    r.ConstantItem(100).AlignRight().Text(date);
                });
                c.Item().Text(MinisterName + ",");
                c.Item().Text("Hon’ble Minister (Industries),");
                c.Item().Text("Govt. of Maharashtra, Mantralaya, Mumbai.");

                c.Item().Text(t =>
                {
                    t.Span("Subject: ").Bold();
                    t.Span($"Expression of Intent to Establish commercial Unit at Plot No. {plotNo} ({area} sq. mtrs.) under expansion purpose in {location} & Request for Execution of MoU.");
                });

                c.Item().Text("Respected Sir,");
                c.Item().Text($"We, {company}, wish to express our intent to establish our respective Unit at Plot {plotNo} ({area} sq. mtrs.), {location}. " +
                    $"As an established entity with an existing annual turnover of {Fill(turnover)}, this expansion is part of our commitment to Maharashtra’s vision of world-class employment generation. " +
                    $"Our company currently operates at its existing facility at {existing}. " +
                    $"The proposed demand for Plot {plotNo} ({area} sq. mtrs.) is strategically vital for our business expansion and connectivity.").Justify();

                c.Item().Text("Investment & Economic Impact:").Bold();
                c.Item().Text($"The Total Proposed Investment for this new unit amounts to ₹ {Fill(investment)}, with a projected employment generation of {emp} persons. " +
                    "This will also create significant indirect opportunities across allied services. In view of the strategic importance of this project & its alignment with the Government of Maharashtra’s agenda,").Justify();

                c.Item().Text("we humbly request your support for:");
                c.Item().Text("* Facilitation of necessary approvals & clearance under the single-window system.");
                c.Item().Text("* Execution of Memorandum of Understanding (MoU) between our organization and the Government of Maharashtra to formalize this initiative.");

                c.Item().PaddingTop(6).Text("Thanking you in advance");
                c.Item().Text("Yours Faithfully,");
                c.Item().Text($"For, {company}");
                c.Item().Height(60);
                c.Item().Text("Authorised Signatory").Bold();
                c.Item().Text("(Signature & Company Seal)").FontSize(9).FontColor(Colors.Grey.Darken1);
            });

            page.Footer().Column(f =>
            {
                f.Item().LineHorizontal(1.5f).LineColor(Colors.Orange.Darken2);
                f.Item().PaddingTop(3).AlignCenter().Text(
                    $"{company} | {address} | {(string.IsNullOrWhiteSpace(q.Customer?.Email) ? "" : q.Customer!.Email + " | ")}{q.Customer?.Mobile}")
                    .FontSize(8.5f);
            });
        })).GeneratePdf();

        return File(bytes, "application/pdf", $"Interest-Letter-{(q.QuotationNo ?? "Quotation").Replace('/', '-')}.pdf");
    }
}