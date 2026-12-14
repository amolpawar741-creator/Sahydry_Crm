using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using ShaydreCrm.Api.Models;

namespace ShaydreCrm.Api.Services;

// Reads one district at a time so only a small part of the site is in memory.
public class MidcLandBankScraperService
{
    private const string BaseUrl = "https://land.midcindia.org/LandBank/IndexforAllRecords";
    private readonly HttpClient _http;

    public MidcLandBankScraperService(HttpClient http) => _http = http;

    // Reads only the start of the page (up to the district dropdown), not all of it
    public async Task<List<(int Id, string Name)>> GetDistrictsAsync()
    {
        using var res = await _http.GetAsync(
            $"{BaseUrl}?DeskID=0&DistrictID=0&PollutionLevel=0&isCETP=False&pageno=0&tab=0",
            HttpCompletionOption.ResponseHeadersRead);
        res.EnsureSuccessStatusCode();

        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync());
        var sb = new StringBuilder();
        var buffer = new char[8192];
        string block = "";
        int n;
        while ((n = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
        {
            sb.Append(buffer, 0, n);
            var text = sb.ToString();
            int start = text.IndexOf("ddlDist", StringComparison.OrdinalIgnoreCase);
            if (start < 0) continue;
            int end = text.IndexOf("</select>", start, StringComparison.OrdinalIgnoreCase);
            if (end < 0) continue;
            block = text.Substring(start, end - start);
            break;
        }

        var list = new List<(int, string)>();
        foreach (Match m in Regex.Matches(block, @"<option[^>]*value=[""']?(\d+)[""']?[^>]*>\s*([^<]*)", RegexOptions.IgnoreCase))
        {
            int id = int.Parse(m.Groups[1].Value);
            string name = CleanText(m.Groups[2].Value);
            if (id > 0 && name.Length > 0) list.Add((id, name));
        }
        return list;
    }

    public async Task<List<MidcPlotRecords>> FetchDistrictPlotsAsync(int districtId, string districtName, int pageNo = 0)
    {
        var results = new List<MidcPlotRecords>();
        string url = $"{BaseUrl}PartialView?pageno={pageNo}&tab=0&DeskID=0&DistrictID={districtId}" +
            "&IndustrialAreaID=&minsize=&maxsize=&maxprice=&minprice=&isCETP=False&PollutionLevel=0&PropertyTypeCode=";

        var doc = new HtmlDocument();
        doc.LoadHtml(await _http.GetStringAsync(url));

        var summaryRows = doc.DocumentNode.SelectNodes("//tr[contains(@class,'gradeA')]");
        if (summaryRows == null) return results;

        var done = new HashSet<string>();
        foreach (var row in summaryRows)
        {
            string id = row.GetAttributeValue("id", "");
            var cells = row.SelectNodes("td");
            if (id.Length == 0 || cells == null || cells.Count < 3 || !done.Add(id)) continue;

            string office = CleanText(cells[1].InnerText);
            string area = CleanText(cells[2].InnerText);

            var table = doc.DocumentNode.SelectSingleNode($"//table[@id='VehiDeta_{id}']");
            var plotRows = table?.SelectNodes(".//tr[td]");
            if (plotRows == null) continue;

            foreach (var p in plotRows)
            {
                var pc = p.SelectNodes("td");
                if (pc.Count < 6) continue;

                var (iaCode, propertyId, gisUrl) = ExtractGisValues(p);
                var plotNode = pc[0].SelectSingleNode(".//div[@class='pd-id']") ?? pc[0];

                results.Add(new MidcPlotRecords
                {
                    RegionalOffice = office,
                    District = districtName,
                    IndustrialArea = area,
                    PlotNumber = CleanText(plotNode.InnerText),
                    IaCode = iaCode.Length > 0 ? iaCode : id,
                    PropertyId = propertyId,
                    GisUrl = gisUrl,
                    LastSyncedAt = DateTime.UtcNow
                });
            }
        }
        return results;
    }

    private static (string IaCode, string PropertyId, string GisUrl) ExtractGisValues(HtmlNode row)
    {
        string iaCode = "", propertyId = "", gisUrl = "";
        foreach (var node in row.DescendantsAndSelf())
            foreach (var attr in node.Attributes)
            {
                string value = HtmlEntity.DeEntitize(attr.Value);
                var ia = Regex.Match(value, @"[?&]IACode=([^&'""\s)]+)", RegexOptions.IgnoreCase);
                var prop = Regex.Match(value, @"[?&]PropertyId=([^&'""\s)]+)", RegexOptions.IgnoreCase);
                if (ia.Success) iaCode = Uri.UnescapeDataString(ia.Groups[1].Value);
                if (prop.Success) propertyId = Uri.UnescapeDataString(prop.Groups[1].Value);
                if (ia.Success || prop.Success) gisUrl = value;
            }
        return (iaCode, propertyId, gisUrl);
    }

    private static string CleanText(string? text) =>
        Regex.Replace(HtmlEntity.DeEntitize(text ?? ""), @"\s+", " ").Trim();
}