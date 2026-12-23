using System.Text.Json;

namespace ShaydreCrm.Api.Services;

public record GisArea(int IaCode, string IaName, string Office, string District);
public record GisPlot(
    int IaCode,
    string IaName,
    string PlotNumber,
    string? PropertyId,
    string District,
    int LandUse,
    double? Area,
    double? Rate,
    double? Latitude,
    double? Longitude);

// Reads vacant plots from MIDC's public GIS service (layer 5 = Plot Boundary) [0.1.30]
public class MidcGisService
{
    private const string Layer = "https://gis.midcindia.org/server/rest/services/CitizenPortal/MIDC_PUBLIC_MAIN_MAP_SERVICE/MapServer/5";
    private const string AreaLayer = "https://gis.midcindia.org/server/rest/services/CitizenPortal/MIDC_PUBLIC_MAIN_MAP_SERVICE/MapServer/6";
    private const int PageSize = 1000;

    // Layer 5 does not expose a land rate column, so leave empty [0.1.30]
    private const string RateField = "";

    // ALLOTED_STATUS_TYPE 1 = Vacant. Land use 1 Industrial, 2 Residential, 3 Commercial, 5 PAP Industrial, 16 PAP Commercial
    private const string Where =
        "ALLOTED_STATUS_TYPE=1 AND MIDC_LAND_USE IN (1,2,3,5,16) AND PLOT_NUMBER IS NOT NULL AND IA_CODE IS NOT NULL";

    private static readonly string Fields =
        "OBJECTID,IA_CODE,IA_NAME,PLOT_NUMBER,PROPERTY_ID,DTNCODE,MIDC_LAND_USE,MIDC_PLOT_AREA,LATITUDE,LONGITUDE"
        + (RateField.Length > 0 ? "," + RateField : "");

    private readonly HttpClient _http;
    public MidcGisService(HttpClient http) => _http = http;

    public async Task<List<GisPlot>> GetVacantPlotsAsync(Action<string>? progress = null)
    {
        var districts = await GetDomainAsync(Layer, "DTNCODE");
        var list = new List<GisPlot>();

        for (int offset = 0, page = 0; page < 200; page++)
        {
            progress?.Invoke($"Reading GIS vacant plots... {list.Count} so far");
            string url = $"{Layer}/query?where={Uri.EscapeDataString(Where)}&outFields={Uri.EscapeDataString(Fields)}" +
                         $"&returnGeometry=false&orderByFields=OBJECTID&resultOffset={offset}&resultRecordCount={PageSize}&f=json";

            string raw = await GetStringSafeAsync(url);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err)) throw new InvalidOperationException("GIS error: " + err.ToString());

            int count = 0;
            foreach (var f in root.GetProperty("features").EnumerateArray())
            {
                count++;
                var a = f.GetProperty("attributes");
                int ia = Int(a, "IA_CODE") ?? 0;
                string plot = (Str(a, "PLOT_NUMBER") ?? "").Trim();
                if (ia == 0 || plot.Length == 0) continue;

                int? dt = Int(a, "DTNCODE");
                double? rate = RateField.Length > 0 ? Dbl(a, RateField) : null;
                double? lat = Dbl(a, "LATITUDE");
                double? lng = Dbl(a, "LONGITUDE");

                list.Add(new GisPlot(
                    ia,
                    (Str(a, "IA_NAME") ?? "").Trim(),
                    plot,
                    Str(a, "PROPERTY_ID")?.Trim(),
                    dt is int d && districts.TryGetValue(d, out var dn) ? dn : "",
                    Int(a, "MIDC_LAND_USE") ?? 0,
                    Dbl(a, "MIDC_PLOT_AREA"),
                    rate,
                    lat,
                    lng));
            }

            bool more = root.TryGetProperty("exceededTransferLimit", out var ex) && ex.ValueKind == JsonValueKind.True;
            if (!more || count == 0) break;
            offset += count;
            await Task.Delay(300);
        }
        return list;
    }

    // One row per industrial area with its regional office and district (layer 6, about 300 rows) [0.1.31]
    public async Task<List<GisArea>> GetAreasAsync()
    {
        var offices = await GetDomainAsync(AreaLayer, "ROCODE");
        var districts = await GetDomainAsync(AreaLayer, "DTNCODE");
        string url = $"{AreaLayer}/query?where={Uri.EscapeDataString("IA_CODE IS NOT NULL")}" +
                     $"&outFields={Uri.EscapeDataString("IA_CODE,IA_NAME,ROCODE,DTNCODE")}&returnGeometry=false&resultRecordCount=2000&f=json";

        string raw = await GetStringSafeAsync(url);
        using var doc = JsonDocument.Parse(raw);
        var list = new List<GisArea>();
        if (!doc.RootElement.TryGetProperty("features", out var features)) return list;

        foreach (var f in features.EnumerateArray())
        {
            var a = f.GetProperty("attributes");
            if (Int(a, "IA_CODE") is not int ia) continue;
            string office = Int(a, "ROCODE") is int r && offices.TryGetValue(r, out var o) ? o : "";
            // "Regional Office, Panvel" -> "RO Panvel", like the land bank [0.1.31]
            if (office.StartsWith("Regional Office,", StringComparison.OrdinalIgnoreCase))
                office = "RO " + office.Substring(16).Trim();
            string district = Int(a, "DTNCODE") is int d && districts.TryGetValue(d, out var dn) ? dn : "";
            list.Add(new GisArea(ia, (Str(a, "IA_NAME") ?? "").Trim(), office, district));
        }
        return list;
    }

    // code -> name, from a layer's own field definition
    private async Task<Dictionary<int, string>> GetDomainAsync(string layer, string field)
    {
        var map = new Dictionary<int, string>();
        string raw = await GetStringSafeAsync(layer + "?f=json");
        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("fields", out var fields)) return map;

        foreach (var f in fields.EnumerateArray())
        {
            if (Str(f, "name") != field || !f.TryGetProperty("domain", out var dom) || dom.ValueKind != JsonValueKind.Object) continue;
            foreach (var cv in dom.GetProperty("codedValues").EnumerateArray())
                if (Int(cv, "code") is int code && Str(cv, "name") is string name) map[code] = name.Trim();
        }
        return map;
    }

    private async Task<string> GetStringSafeAsync(string url)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        req.Headers.Accept.ParseAdd("application/json");
        using var res = await _http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        string text = await res.Content.ReadAsStringAsync();
        if (!text.TrimStart().StartsWith("{"))
            throw new InvalidOperationException($"MIDC GIS returned non-JSON response from {url}: {text[..Math.Min(200, text.Length)]}");
        return text;
    }

    private static string? Str(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static double? Dbl(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
