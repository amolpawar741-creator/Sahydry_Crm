using HtmlAgilityPack;
using ShaydreCrm.Api.Models;
using System.Text.RegularExpressions;
using System.Web;

namespace ShaydreCrm.Api.Services
{
    public class MidcLandBankScraperService
    {
        private const string BaseUrl = "https://land.midcindia.org/LandBank/IndexforAllRecords";
        private readonly HttpClient _httpClient;

        public MidcLandBankScraperService(HttpClient httpClient) => _httpClient = httpClient;

        public async Task<List<MidcPlotRecord>> FetchAndParsePlotsAsync(int pageNo = 0)
        {
            var results = new List<MidcPlotRecord>();
            var doc = await LoadAsync(0, pageNo);
            var areas = ReadAreas(doc);
            var districts = await GetDistrictsByAreaAsync(doc, areas.Count, pageNo);

            // The page repeats each area's plot table, so each area is read only once
            foreach (var area in areas)
            {
                var table = doc.DocumentNode.SelectSingleNode($"//table[@id='VehiDeta_{area.Key}']");
                var rows = table?.SelectNodes(".//tr[td]");
                if (rows == null) continue;

                foreach (var row in rows)
                {
                    var cells = row.SelectNodes("td");
                    if (cells.Count < 6) continue; // "No Records!!!"

                    var (iaCode, propertyId, gisUrl) = ExtractGisValues(row);
                    var plotNode = cells[0].SelectSingleNode(".//div[@class='pd-id']") ?? cells[0];

                    results.Add(new MidcPlotRecord
                    {
                        RegionalOffice = area.Value.Office,
                        District = districts.GetValueOrDefault(area.Key, ""),
                        IndustrialArea = area.Value.Name,
                        PlotNumber = CleanText(plotNode.InnerText),
                        IaCode = iaCode.Length > 0 ? iaCode : area.Key,
                        PropertyId = propertyId,
                        GisUrl = gisUrl,
                        LastSyncedAt = DateTime.UtcNow
                    });
                }
            }

            return results;
        }

        private async Task<HtmlDocument> LoadAsync(int districtId, int pageNo)
        {
            // The site's own district filter uses the "PartialView" address
            string path = districtId == 0 ? BaseUrl : BaseUrl + "PartialView";
            string url = $"{path}?pageno={pageNo}&tab=0&DeskID=0&DistrictID={districtId}" +
                "&IndustrialAreaID=&minsize=&maxsize=&maxprice=&minprice=" +
                "&isCETP=False&PollutionLevel=0&PropertyTypeCode=";
            var doc = new HtmlDocument();
            doc.LoadHtml(await _httpClient.GetStringAsync(url));
            return doc;
        }

        // Summary rows: the row id is the area id; cells are icon, office, area, ...
        private static Dictionary<string, (string Office, string Name)> ReadAreas(HtmlDocument doc)
        {
            var areas = new Dictionary<string, (string Office, string Name)>();
            var rows = doc.DocumentNode.SelectNodes("//tr[contains(@class,'gradeA')]");
            if (rows == null) return areas;

            foreach (var row in rows)
            {
                var cells = row.SelectNodes("td");
                string id = row.GetAttributeValue("id", "");
                if (cells == null || cells.Count < 3 || id.Length == 0) continue;
                areas[id] = (CleanText(cells[1].InnerText), CleanText(cells[2].InnerText));
            }
            return areas;
        }

        // District is not in the rows, so request the list once per district
        private async Task<Dictionary<string, string>> GetDistrictsByAreaAsync(HtmlDocument doc, int totalAreas, int pageNo)
        {
            var map = new Dictionary<string, string>();
            var options = doc.DocumentNode.SelectNodes("//select[@id='ddlDist']//option");
            if (options == null) return map;

            foreach (var option in options)
            {
                if (!int.TryParse(option.GetAttributeValue("value", ""), out int districtId)) continue;

                // Some parser setups leave the text beside the option, not inside it
                string name = CleanText(option.InnerText.Length > 0 ? option.InnerText : option.NextSibling?.InnerText);
                var areas = ReadAreas(await LoadAsync(districtId, pageNo));

                Console.WriteLine($"District {districtId} {name}: {areas.Count} of {totalAreas} areas");

                if (areas.Count == totalAreas)
                {
                    Console.WriteLine("District filter was ignored; District left empty.");
                    return new Dictionary<string, string>();
                }

                foreach (var id in areas.Keys) map[id] = name;
                await Task.Delay(1000); // go easy on the server
            }
            return map;
        }

        private static (string IaCode, string PropertyId, string GisUrl) ExtractGisValues(HtmlNode row)
        {
            string iaCode = "", propertyId = "", gisUrl = "";

            foreach (var attr in row.DescendantsAndSelf().SelectMany(n => n.Attributes))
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

        private static string CleanText(string text) =>
            Regex.Replace(HtmlEntity.DeEntitize(text ?? ""), @"\s+", " ").Trim();
    }
}
