using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;

namespace ShaydreCrm.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/plot-export")]
public class PlotExportController(AppDbContext db) : ControllerBase
{
    // 1. Distinct Districts
    [HttpGet("districts")]
    public async Task<IActionResult> GetDistricts()
    {
        var districts = await db.MidcPlotRecords
            .AsNoTracking()
            .Where(p => !string.IsNullOrWhiteSpace(p.District))
            .Select(p => p.District.Trim())
            .Distinct()
            .OrderBy(d => d)
            .ToListAsync();

        return Ok(districts);
    }

    // 2. Industrial Areas in selected District
    [HttpGet("areas")]
    public async Task<IActionResult> GetAreas([FromQuery] string district)
    {
        if (string.IsNullOrWhiteSpace(district))
            return Ok(Array.Empty<string>());

        var areas = await db.MidcPlotRecords
            .AsNoTracking()
            .Where(p => p.District == district && !string.IsNullOrWhiteSpace(p.IndustrialArea))
            .Select(p => p.IndustrialArea.Trim())
            .Distinct()
            .OrderBy(a => a)
            .ToListAsync();

        return Ok(areas);
    }

    // 3. All Plots (Plot Name/No, Area, Rate) for selected District + Industrial Area
    [HttpGet("plots")]
    public async Task<IActionResult> GetPlots([FromQuery] string district, [FromQuery] string area)
    {
        if (string.IsNullOrWhiteSpace(district) || string.IsNullOrWhiteSpace(area))
            return BadRequest(new { message = "District and Industrial Area are required." });

        var plots = await db.MidcPlotRecords
            .AsNoTracking()
            .Where(p => p.District == district && p.IndustrialArea == area)
            .OrderBy(p => p.PlotNumber)
            .Select(p => new
            {
                id = p.Id,
                regionalOffice = p.RegionalOffice,
                district = p.District,
                industrialArea = p.IndustrialArea,
                plotName = p.PlotNumber,
                iaCode = p.IaCode,
                propertyId = p.PropertyId,
                areaSqm = p.AreaSqm ?? 0d,
                ratePerSqm = p.RatePerSqm ?? 0d,
                totalValue = (p.AreaSqm ?? 0d) * (p.RatePerSqm ?? 0d)
            })
            .ToListAsync();

        return Ok(plots);
    }

    // 4. Genuine .xlsx Excel File Download
    [HttpGet("excel")]
    public async Task<IActionResult> DownloadExcel([FromQuery] string district, [FromQuery] string area)
    {
        if (string.IsNullOrWhiteSpace(district) || string.IsNullOrWhiteSpace(area))
            return BadRequest(new { message = "District and Industrial Area are required." });

        var plots = await db.MidcPlotRecords
            .AsNoTracking()
            .Where(p => p.District == district && p.IndustrialArea == area)
            .OrderBy(p => p.PlotNumber)
            .Select(p => new
            {
                p.RegionalOffice,
                p.District,
                p.IndustrialArea,
                p.PlotNumber,
                p.IaCode,
                p.PropertyId,
                AreaSqm = p.AreaSqm ?? 0d,
                RatePerSqm = p.RatePerSqm ?? 0d,
                TotalValue = (p.AreaSqm ?? 0d) * (p.RatePerSqm ?? 0d)
            })
            .ToListAsync();

        var bytes = BuildXlsx(plots.Select((p, idx) => new object[]
        {
            idx + 1,
            p.RegionalOffice,
            p.District,
            p.IndustrialArea,
            p.PlotNumber,
            p.IaCode,
            p.PropertyId,
            Math.Round(p.AreaSqm, 2),
            Math.Round(p.RatePerSqm, 2),
            Math.Round(p.TotalValue, 2)
        }));

        var safeName = string.Concat($"{district}_{area}_Plots".Select(ch =>
            char.IsLetterOrDigit(ch) || ch == '-' ? ch : '_')).Trim('_');

        return File(
            bytes,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"{safeName}.xlsx"
        );
    }

    private static byte[] BuildXlsx(IEnumerable<object[]> rows)
    {
        var headers = new[]
        {
            "Sr. No.", "Regional Office", "District", "Industrial Area",
            "Plot Name / Number", "IA Code", "Property ID",
            "Area (sq.m.)", "Rate per sq.m. (INR)", "Total Plot Value (INR)"
        };

        static string ColName(int index)
        {
            var name = "";
            while (index >= 0)
            {
                name = (char)('A' + (index % 26)) + name;
                index = (index / 26) - 1;
            }
            return name;
        }

        static string CellXml(int rowNum, int colIdx, object? val, bool isHeader = false)
        {
            var cellRef = $"{ColName(colIdx)}{rowNum}";
            var styleAttr = isHeader ? " s=\"1\"" : "";
            if (val is int or long or double or decimal or float)
            {
                var num = Convert.ToString(val, CultureInfo.InvariantCulture);
                return $"<c r=\"{cellRef}\"{styleAttr}><v>{num}</v></c>";
            }
            var text = SecurityElement.Escape(val?.ToString() ?? "") ?? "";
            return $"<c r=\"{cellRef}\" t=\"inlineStr\"{styleAttr}><is><t>{text}</t></is></c>";
        }

        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        sb.Append("""<worksheet xmlns="http://openxmlformats.org"><sheetData>""");

        // Header Row (Row 1)
        sb.Append("<row r=\"1\">");
        for (int c = 0; c < headers.Length; c++)
            sb.Append(CellXml(1, c, headers[c], isHeader: true));
        sb.Append("</row>");

        // Data Rows
        int r = 2;
        foreach (var row in rows)
        {
            sb.Append($"<row r=\"{r}\">");
            for (int c = 0; c < row.Length; c++)
                sb.Append(CellXml(r, c, row[c]));
            sb.Append("</row>");
            r++;
        }

        sb.Append("</sheetData></worksheet>");

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void AddEntry(string path, string content)
            {
                var entry = zip.CreateEntry(path);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }

            AddEntry("[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://openxmlformats.org"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>""");
            AddEntry("_rels/.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://openxmlformats.org"><Relationship Id="rId1" Type="http://openxmlformats.org" Target="xl/workbook.xml"/></Relationships>""");
            AddEntry("xl/workbook.xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://openxmlformats.org" xmlns:r="http://openxmlformats.org"><sheets><sheet name="MIDC Plots" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            AddEntry("xl/_rels/workbook.xml.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://openxmlformats.org"><Relationship Id="rId1" Type="http://openxmlformats.org" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://openxmlformats.org" Target="styles.xml"/></Relationships>""");
            AddEntry("xl/styles.xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="http://openxmlformats.org"><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/></cellXfs></styleSheet>""");
            AddEntry("xl/worksheets/sheet1.xml", sb.ToString());
        }

        return ms.ToArray();
    }
}
