using System.Globalization;
using System.Text;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ShaydreCrm.Api.Models;

namespace ShaydreCrm.Api.Services
{
    public class CustomerPdfService
    {
     
        // =====================================================
        //  FIXED VALUES - change here when plot / rates change
        // =====================================================
        const string Rs = "Rs. ";   // use "₹" only if your server font supports it
        const string FirstPartyName = "SAHYADRI WORKFORCE PRIVATE LIMITED";
        const string FirstPartyAddress = "Flat No. 06, Mitika Apartment, Tapkir Chowk, Kalewadi, Pune – 412017, Maharashtra";
        const string FirstPartySignatory = "Mr. Anees S. Malwankar";
        const string FirstPartyDesignation = "DIRECTOR";
        const string ExecutionPlace = "Chakan-Talegaon Road, Khalumbre, Pune, Maharashtra";

        const string IndustrialArea = "Talegaon Phase II MIDC";
        const string PlotNo = "F- Series";
        const string Process = "Direct Allotment";
        const decimal AreaSqm = 26250m;
        const decimal MidcRate = 6303m;
        const decimal FeeRate = 4697m;


        // Values pulled from the DB for this customer
        private sealed record PlotInfo(
            string IndustrialArea,
            string PlotNo,
            string Process,
            decimal AreaSqm,
            decimal MidcRate,
            decimal FeeRate);

        private static PlotInfo ToPlotInfo(Quotations q, string process)
        {
            var loc = q.Plot?.Location;

            var area = !string.IsNullOrWhiteSpace(loc?.IndustrialArea)
                ? loc!.IndustrialArea!
                : string.Join(" ", new[] { loc?.Name, loc?.Phase }.Where(x => !string.IsNullOrWhiteSpace(x)));

            var plotNo = string.Join(" ", new[] { q.Plot?.PlotNumber, q.Plot?.PlotSeries }
                .Where(x => !string.IsNullOrWhiteSpace(x)));

            return new PlotInfo(
                Or(area, "____________________"),
                Or(plotNo, "____________________"),
                process,
                q.AreaSqm > 0 ? q.AreaSqm : q.Plot?.AreaSqm ?? 0m,
                q.MidcRate > 0 ? q.MidcRate : q.Plot?.RatePerSqm ?? 0m,
                q.ConsultancyRate);
        }


        static readonly (string Stage, string Milestone, int Pct)[] Milestones =
        {
            ("1", "MOU Signing / Work Commencement", 5),
            ("2", "Application / Documentation / Processing Stage", 5),
            ("3", "LAC / Offer Stage", 50),
            ("4", "Allotment / Compliance Stage", 25),
            ("5", "Final Coordination / Possession Support", 15),
        };

        public byte[] Build(Customer c, Quotations q, string process = "Direct Allotment")
        {
          

            QuestPDF.Settings.License = LicenseType.Community;
            QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;

            var plot = ToPlotInfo(q, process);
            var AreaSqm = plot.AreaSqm;
            var MidcRate = plot.MidcRate;
            var FeeRate = plot.FeeRate;
            var IndustrialArea = plot.IndustrialArea;
            var PlotNo = plot.PlotNo;
            var Process = plot.Process;

            var midcValue = AreaSqm * MidcRate;
            var totalFee = AreaSqm * FeeRate;


            var clientName = Or(c.CompanyName, "____________________");
            var clientAddress = string.Join(", ",
                new[] { c.Address, c.City, c.District, c.State }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var signatory = Or(c.ContactPerson, "____________________");
            var designation = Or(c.Designation, "____________________");

            return Document.Create(doc => doc.Page(p =>
            {
                p.Size(PageSizes.A4);
                p.Margin(40);
                p.DefaultTextStyle(x => x.FontSize(10).LineHeight(1.3f));

                p.Header().PaddingBottom(8).Text("Sahyadri Workforce Pvt. Ltd. – MIDC Plot Consultancy MOU")
                    .FontSize(8).FontColor(Colors.Grey.Darken1);

                p.Footer().AlignCenter().Text(t =>
                {
                    t.DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken1));
                    t.Span("Page "); t.CurrentPageNumber(); t.Span(" of "); t.TotalPages();
                });

                p.Content().Column(col =>
                {
                    col.Spacing(6);

                    // ---------- Title ----------
                    col.Item().AlignCenter().Text(FirstPartyName).Bold().FontSize(14);
                    col.Item().AlignCenter().Text("MIDC INDUSTRIAL PLOT CONSULTANCY & FACILITATION").Bold().FontSize(12);
                    col.Item().AlignCenter().Text("MEMORANDUM OF UNDERSTANDING (MOU)").Bold().FontSize(12);

                    col.Item().PaddingTop(6).Text(
                        $"This Memorandum of Understanding (“MOU”) is made and executed on this {DayWithSuffix(DateTime.Now)} " +
                        $"at {ExecutionPlace}.");

                    // ---------- Parties ----------
                    col.Item().AlignCenter().Text("BETWEEN").Bold();
                    col.Item().Text(t =>
                    {
                        t.Span($"M/s. {FirstPartyName}").Bold();
                        t.Span($", having its office at {FirstPartyAddress}, hereinafter referred to as the ");
                        t.Span("“FIRST PARTY” / “CONSULTANT”").Bold();
                        t.Span(".");
                    });
                    col.Item().AlignCenter().Text("AND").Bold();
                    col.Item().Text(t =>
                    {
                        t.Span($"M/s. {clientName.ToUpper()}").Bold();
                        t.Span($", having its registered office/address at {Or(clientAddress, "____________________")}. " +
                               $"Mobile: {Or(c.Mobile, "-")}. Email: {Or(c.Email, "-")}, represented by ");
                        t.Span($"{signatory} ({designation})").Bold();
                        t.Span(", hereinafter referred to as the ");
                        t.Span("“SECOND PARTY” / “CLIENT / APPLICANT”").Bold();
                        t.Span(".");
                    });

                    // ---------- 1 ----------
                    Heading(col, "1. PURPOSE");
                    col.Item().Text(
                        "The Client appoints the Consultant to provide consultancy, documentation assistance, coordination " +
                        "and facilitation services for the proposed MIDC industrial plot described in Schedule A. The Consultant " +
                        "shall assist the Client through the applicable MIDC/MILAAP procedure, including Direct Allotment or " +
                        "e-Bidding, as applicable.");

                    // ---------- 2 ----------
                    Heading(col, "2. IMPORTANT MIDC DECLARATION");
                    Bullet(col, "The identified land is MIDC property. The Consultant is not the owner of the plot and is not MIDC.");
                    Bullet(col, "Final allotment, offer, payment demand, allotment order, possession and Agreement to Lease are subject to MIDC and its competent authorities.");
                    Bullet(col, "This MOU is a consultancy/facilitation arrangement and is not a sale, transfer or lease of MIDC land.");

                    // ---------- 3 ----------
                    Heading(col, "3. PROPOSED PLOT & COMMERCIAL VALUE");
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(x => { x.RelativeColumn(1); x.RelativeColumn(2); });
                        Row(t, "Particular", "Details", head: true);
                        Row(t, "MIDC Industrial Area", IndustrialArea);
                        Row(t, "Plot", $"{PlotNo} ({AreaSqm:0} Sq Mtr)");
                        Row(t, "Proposed Area", $"{AreaSqm:0} Sq. Mtr");
                        Row(t, "MIDC Rate / Value", $"{Inr(MidcRate)} per Sq. Mtr.");
                        Row(t, "Approx. MIDC Land Value", Inr(midcValue));
                        Row(t, "Consultancy Fee Rate", $"{Inr(FeeRate)} per Sq. Mtr. (as per present commercial understanding)");
                        Row(t, "MIDC Statutory Payments", "Extra / payable as demanded by MIDC");
                    });
                    col.Item().Text(
                        "Commercial clarification: The above MIDC value and consultancy fee are kept as per the figures in the " +
                        "Client’s existing draft MOU. The final amount payable to MIDC shall always be the amount shown in the " +
                        "official MIDC demand/offer/allotment documents. The consultancy fee is separate from MIDC land premium, " +
                        "EMD, taxes and other government/statutory charges.");

                    // ---------- 4 ----------
                    Heading(col, "4. SCOPE OF CONSULTANCY SERVICES");
                    Numbered(col, 1, "Assist in understanding the applicable MIDC/MILAAP land allotment process.");
                    Numbered(col, 2, "Assist in preparation and compilation of application and KYC documents.");
                    Numbered(col, 3, "Assist in project information/DPR coordination and submission requirements.");
                    Numbered(col, 4, "Assist in online application and procedural follow-up.");
                    Numbered(col, 5, "Coordinate with the Client regarding MIDC queries, communications and procedural requirements.");
                    Numbered(col, 6, "Assist with LAC/Offer Letter/Allotment stages wherever applicable.");
                    Numbered(col, 7, "Provide reasonable coordination support up to the agreed stage of allotment/possession.");

                    // ---------- 5 ----------
                    Heading(col, "5. CLIENT RESPONSIBILITIES");
                    Bullet(col, "Provide genuine, complete and timely documents and information.");
                    Bullet(col, "Meet all eligibility requirements prescribed by MIDC.");
                    Bullet(col, "Make all MIDC processing fees, EMD, occupancy premium, taxes and other statutory payments within time.");
                    Bullet(col, "Prepare and submit correct project/DPR information and respond to MIDC queries.");
                    Bullet(col, "The Client shall remain responsible for the truth and validity of all declarations and documents.");

                    // ---------- 6 ----------
                    Heading(col, "6. MIDC PAYMENTS");
                    col.Item().Text(
                        "All payments payable to MIDC, including processing fee, EMD, occupancy premium, taxes and other " +
                        "statutory charges, shall be borne by the Client. Wherever prescribed, such payments shall be made " +
                        "through the official MIDC/MILAAP system or other official payment method. The Consultant’s " +
                        "consultancy fee is separate.");

                    // ---------- 7 ----------
                    Heading(col, "7. CONSULTANCY FEE & PAYMENT SCHEDULE");
                    col.Item().Text(
                        $"The consultancy fee is {Inr(totalFee)} calculated at {Inr(FeeRate)} per Sq. Mtr. " +
                        $"{PlotNo.ToUpper()} {AreaSqm:0} SQ. MTR");
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(x =>
                        {
                            x.ConstantColumn(40); x.RelativeColumn(3); x.ConstantColumn(40); x.RelativeColumn(2);
                        });
                        Row4(t, "Stage", "Milestone", "%", "Amount", head: true);
                        foreach (var m in Milestones)
                            Row4(t, m.Stage, m.Milestone, $"{m.Pct}%", Inr(totalFee * m.Pct / 100m));
                        Row4(t, "", "TOTAL", "100%", Inr(totalFee), bold: true);
                    });
                    col.Item().Text("The above schedule totals 100%.");

                    // ---------- 7A ----------
                    Heading(col, "7A. SECURITY / PDC CHEQUE");
                    col.Item().Text(
                        "As part of the agreed commercial arrangement, the First Party / Consultant shall provide a Post-Dated " +
                        "Cheque (PDC) to the Second Party / Client as security/guarantee for the agreed consultancy arrangement. " +
                        "The PDC shall be held strictly as a security instrument and shall not be presented, deposited or " +
                        "otherwise encashed except as mutually agreed in writing by both Parties. Upon successful completion of " +
                        "the LAC stage and fulfilment of the applicable agreed milestone, the Second Party / Client shall return " +
                        "the said PDC to the First Party / Consultant.");

                    // ---------- 8 ----------
                    Heading(col, "8. NON-CIRCUMVENTION");
                    col.Item().Text(
                        "If the Consultant introduces or facilitates the identified plot/opportunity and the Client, its group " +
                        "company, nominee, director, partner or related entity subsequently obtains the same plot or " +
                        "substantially the same opportunity during the validity of this MOU or within 12 months thereafter, the " +
                        "agreed consultancy fee shall remain payable, subject to the agreed commercial terms.");

                    // ---------- 9 ----------
                    Heading(col, "9. CONFIDENTIALITY");
                    col.Item().Text(
                        "Both Parties shall keep confidential all documents, commercial terms, project information and other " +
                        "confidential information exchanged for this transaction, except where disclosure is required by law, " +
                        "MIDC, a government authority or professional adviser.");

                    // ---------- 10 ----------
                    Heading(col, "10. VALIDITY & TERMINATION");
                    col.Item().Text(
                        "This MOU shall remain valid until completion of the agreed consultancy scope or termination. Either " +
                        "Party may terminate by giving 15 days’ written notice. Termination shall not affect fees already earned " +
                        "or amounts already due for services performed. If termination occurs after the Consultant has " +
                        "substantially completed a milestone, the corresponding milestone fee shall remain payable.");

                    // ---------- 11 ----------
                    Heading(col, "11. REFUND");
                    col.Item().Text("Any refund of MIDC EMD or other statutory payment shall be governed solely by MIDC rules.");

                    // ---------- 12 ----------
                    Heading(col, "12. INDEMNITY");
                    col.Item().Text(
                        "The Client shall indemnify the Consultant against claims, penalties, losses or liabilities arising from " +
                        "false information, forged/invalid documents, Client default, non-payment of statutory dues or violation " +
                        "of MIDC requirements by the Client. This shall not apply to the Consultant’s own fraud or willful misconduct.");

                    // ---------- 13 ----------
                    Heading(col, "13. DISPUTE RESOLUTION & JURISDICTION");
                    col.Item().Text(
                        "The Parties shall first attempt amicable settlement. If unresolved, the dispute may be referred to " +
                        "arbitration under the Arbitration and Conciliation Act, 1996, as amended. The seat and venue of " +
                        "arbitration shall be Pune, Maharashtra. Subject to arbitration, courts having appropriate jurisdiction " +
                        "at Pune, Maharashtra shall have jurisdiction.");

                    // ---------- 14 ----------
                    Heading(col, "14. EXECUTION");
                    col.Item().Text(
                        "This MOU shall be executed on appropriate stamp/e-stamp paper as applicable. The Parties are advised to " +
                        "obtain independent legal and tax advice before signing, particularly where the transaction involves " +
                        "large-value consultancy consideration.");

                    // ---------- Schedule A ----------
                    col.Item().PageBreak();
                    col.Item().Text("SCHEDULE A – PLOT DETAILS").Bold().FontSize(12);
                    col.Item().Text($"Industrial Area: {IndustrialArea}");
                    col.Item().Text($"Plot No.: {PlotNo} ({AreaSqm:0} Sq Mtr)");
                    col.Item().Text($"MIDC Rate: {Inr(MidcRate)} per Sq. Mtr.");
                    col.Item().Text($"Approx. MIDC Value: {Inr(midcValue)}");
                    col.Item().Text($"Application Process: {Process}");

                    // ---------- Schedule B ----------
                    col.Item().PaddingTop(14).Text("SCHEDULE B – KYC CHECKLIST").Bold().FontSize(12);
                    foreach (var k in new[]
                    {
                        "PAN Card",
                        "GST Certificate, if applicable",
                        "Certificate of Incorporation / Partnership Deed / Constitution documents",
                        "Board Resolution / Authorization Letter",
                        "Aadhaar/ID of Authorised signatory",
                        "Project Report / DPR",
                        "Financial documents as applicable",
                        "Other MIDC-required documents."
                    })
                        col.Item().Row(r =>
                        {
                            r.ConstantItem(9).PaddingTop(2).Height(9).Width(9)
                                .Border(0.8f).BorderColor(Colors.Black);
                            r.ConstantItem(8);
                            r.RelativeItem().Text(k);
                        });

                    // ---------- Signatures ----------
                    col.Item().PaddingTop(16).ShowEntire().Column(s =>
                    {
                        s.Spacing(6);
                        s.Item().Text("SIGNATURES").Bold().FontSize(12);

                        s.Item().Text($"FOR FIRST PARTY – {FirstPartyName}").Bold();
                        s.Item().Text($"Signature: ____________________     Name: {FirstPartySignatory}");
                        s.Item().Text($"Designation: {FirstPartyDesignation}     Date: __________");
                        s.Item().Text("Company Seal:");

                        s.Item().PaddingTop(10).Text("FOR SECOND PARTY – CLIENT").Bold();
                        s.Item().Text($"Company: {clientName.ToUpper()}");
                        s.Item().Text("Authorised Signatory:");
                        s.Item().Text($"Name & Designation: {signatory} ({designation})");
                        s.Item().Text("Signature: ____________________     Date: __________");
                        s.Item().Text("Company Seal:");

                        s.Item().PaddingTop(10).Text("WITNESS 1: Name __________________ Address __________________ Signature ______________");
                        s.Item().PaddingTop(6).Text("WITNESS 2: Name __________________ Address __________________ Signature ______________");
                    });
                });
            })).GeneratePdf();
        }

        // =====================================================
        //  Helpers
        // =====================================================
        static string Or(string? v, string fallback) => string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();

        static void Heading(ColumnDescriptor col, string text) =>
            col.Item().PaddingTop(6).Text(text).Bold().FontSize(11);

        static void Bullet(ColumnDescriptor col, string text) =>
            col.Item().PaddingLeft(12).Text($"•  {text}");

        static void Numbered(ColumnDescriptor col, int n, string text) =>
            col.Item().PaddingLeft(12).Text($"{n}.  {text}");

        static IContainer Box(IContainer c, bool head) =>
            c.Border(0.5f).BorderColor(Colors.Grey.Medium)
             .Background(head ? Colors.Grey.Lighten3 : Colors.White).Padding(4);

        static void Row(TableDescriptor t, string a, string b, bool head = false)
        {
            t.Cell().Element(x => Box(x, head)).Text(a).SemiBold();
            var tx = t.Cell().Element(x => Box(x, head)).Text(b);
            if (head) tx.SemiBold();
        }

        static void Row4(TableDescriptor t, string a, string b, string c, string d, bool head = false, bool bold = false)
        {
            foreach (var v in new[] { a, b, c, d })
            {
                var tx = t.Cell().Element(x => Box(x, head)).Text(v);
                if (head || bold) tx.Bold();
            }
        }

        // 26th day of November 2026
        static string DayWithSuffix(DateTime d)
        {
            var n = d.Day;
            var suffix = (n % 100 is >= 11 and <= 13) ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
            return $"{n}{suffix} day of {d:MMMM yyyy}";
        }

        // Indian number format: Rs. 16,54,53,750/-
        static string Inr(decimal v)
        {
            var whole = (long)Math.Floor(v);
            var frac = v - whole;
            var s = whole.ToString(CultureInfo.InvariantCulture);

            if (s.Length > 3)
            {
                var last3 = s[^3..];
                var rest = s[..^3];
                var head = new StringBuilder();
                while (rest.Length > 2)
                {
                    head.Insert(0, "," + rest[^2..]);
                    rest = rest[..^2];
                }
                s = rest + head + "," + last3;
            }

            var fracText = frac > 0 ? frac.ToString("0.##", CultureInfo.InvariantCulture)[1..] : "";
            return $"{Rs}{s}{fracText}/-";
        }
    }
}