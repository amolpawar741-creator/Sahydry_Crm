using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;
namespace ShaydreCrm.Api.Controllers;

[ApiController, Authorize, Route("api")]
public class PlotsController(AppDbContext db, ILogger<PlotsController> log) : ControllerBase
{
    private const string NoDistrict = "District not set";

    static List<(string District, string Area)>? _cache;
    static DateTime _cacheAt;
    static readonly SemaphoreSlim _cacheGate = new(1, 1);
    static bool CacheFresh => _cache != null && DateTime.UtcNow - _cacheAt < TimeSpan.FromMinutes(10);
    public static void ClearCache() => _cache = null;

    private async Task<List<(string District, string Area)>> DistrictAreasAsync()
    {
        if (CacheFresh) return _cache!;
        await _cacheGate.WaitAsync();
        try
        {
            if (CacheFresh) return _cache!;
            var data = await LoadDistrictAreasAsync();
            _cache = data; _cacheAt = DateTime.UtcNow;
            return data;
        }
        finally { _cacheGate.Release(); }
    }

    private async Task<List<(string District, string Area)>> LoadDistrictAreasAsync()
    {
        db.Database.SetCommandTimeout(TimeSpan.FromSeconds(120));
        var pairs = await db.MidcPlotRecords.AsNoTracking()
            .Where(r => r.IndustrialArea != null && r.IndustrialArea != "")
            .Select(r => new { District = r.District ?? "", IndustrialArea = r.IndustrialArea ?? "" })
            .Distinct().ToListAsync();

        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var master = await (from a in db.IndustryAreas
                                join d in db.districts on a.DistrictId equals d.Id
                                select new { Area = a.Name, District = d.Name }).AsNoTracking().ToListAsync();
            foreach (var m in master.Where(x => !string.IsNullOrWhiteSpace(x.Area) && !string.IsNullOrWhiteSpace(x.District)))
                lookup.TryAdd(m.Area.Trim(), m.District.Trim());
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "District / IndustryArea master lookup failed; using MidcPlotRecords and MidcLocations only.");
        }

        var fromRecords = pairs.Select(p => (
            !string.IsNullOrWhiteSpace(p.District) ? p.District.Trim()
                : lookup.GetValueOrDefault(p.IndustrialArea.Trim(), NoDistrict),
            p.IndustrialArea.Trim()));

        var manual = (await db.MidcLocations.AsNoTracking()
            .Select(l => new { District = l.District ?? "", Area = l.IndustrialArea ?? l.Name ?? "" }).Distinct().ToListAsync())
            .Where(l => !string.IsNullOrWhiteSpace(l.District) && !string.IsNullOrWhiteSpace(l.Area))
            .Select(l => (l.District.Trim(), l.Area.Trim()));

        return fromRecords.Concat(manual).ToList();
    }

    private static List<string> Distinct(IEnumerable<string> names) =>
        names.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

    [HttpGet("plot-options/districts")]
    public async Task<IActionResult> MidcDistricts() =>
        Ok(Distinct((await DistrictAreasAsync()).Select(x => x.District)));

    [HttpGet("plot-options/areas")]
    public async Task<IActionResult> MidcAreas([FromQuery] string? district)
    {
        if (string.IsNullOrWhiteSpace(district)) return Ok(Array.Empty<string>());
        return Ok(Distinct((await DistrictAreasAsync())
            .Where(x => string.Equals(x.District, district.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Area)));
    }

    // Builds https://midcindia.org... safely
    private static string BuildGisUrl(string? iaCode, string? propertyId)
    {
        if (string.IsNullOrWhiteSpace(iaCode) || string.IsNullOrWhiteSpace(propertyId))
            return "";

        var ub = new UriBuilder("https", "gis.midcindia.org")
        {
            Path = "/MIDCGISPortal/",
            Query = $"IACode={Uri.EscapeDataString(iaCode.Trim())}&PropertyId={Uri.EscapeDataString(propertyId.Trim())}"
        };
        return ub.Uri.ToString();
    }

    // Every item is a real MidcPlotRecords row, so the Id can be saved on the customer / quotation.
    [HttpGet("plot-options/plots")]
    public async Task<IActionResult> MidcPlots([FromQuery] string? area)
    {
        area = area?.Trim();
        if (string.IsNullOrEmpty(area)) return Ok(Array.Empty<object>());

        var rows = await db.MidcPlotRecords.AsNoTracking()
            .Where(r => r.IndustrialArea != null
                     && r.IndustrialArea.Trim() == area
                     && r.PlotNumber != null
                     && r.PlotNumber.Trim() != "")
            .Select(r => new
            {
                r.Id,
                PlotNumber = r.PlotNumber ?? "",
                IaCode = r.IaCode ?? "",
                PropertyId = r.PropertyId ?? "",
                GisUrl = r.GisUrl ?? "",
                r.AreaSqm,
                r.RatePerSqm,
                r.Latitude,
                r.Longitude
            })
            .ToListAsync();

        var result = rows
            .GroupBy(r => r.PlotNumber.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var best = g
                    .OrderByDescending(x => (x.AreaSqm > 0 ? 1 : 0) + (x.RatePerSqm > 0 ? 1 : 0)
                                          + (!string.IsNullOrEmpty(x.GisUrl) || !string.IsNullOrEmpty(x.PropertyId) ? 1 : 0)
                                          + (x.Latitude != null && x.Longitude != null ? 1 : 0))
                    .ThenBy(x => x.Id)
                    .First();

                string validStoredGis = g.Select(x => x.GisUrl)
                    .FirstOrDefault(u => !string.IsNullOrEmpty(u) && u.Contains("/MIDCGISPortal/", StringComparison.OrdinalIgnoreCase))
                    ?? "";

                string gis = validStoredGis != ""
                    ? validStoredGis
                    : g.Select(x => BuildGisUrl(x.IaCode, x.PropertyId)).FirstOrDefault(u => u != "") ?? "";

                double? areaSqm = g.Select(x => x.AreaSqm).FirstOrDefault(v => v > 0);
                double? rate = g.Select(x => x.RatePerSqm).FirstOrDefault(v => v > 0);
                var coords = g.FirstOrDefault(x => x.Latitude != null && x.Longitude != null);

                return new
                {
                    best.Id,
                    PlotNumber = best.PlotNumber.Trim(),
                    GisUrl = gis == "" ? null : gis,
                    AreaSqm = areaSqm,
                    RatePerSqm = rate,
                    Latitude = coords?.Latitude,
                    Longitude = coords?.Longitude
                };
            })
            .OrderBy(x => x.PlotNumber, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Ok(result);
    }

    public record MidcRecordUpdate(double? AreaSqm, double? RatePerSqm);

    [HttpPut("plot-options/records/{id:int}")]
    public async Task<IActionResult> UpdateMidcRecord(int id, MidcRecordUpdate d)
    {
        var r = await db.MidcPlotRecords.FindAsync(id);
        if (r is null) return NotFound();
        if (d.AreaSqm < 0 || d.RatePerSqm < 0) return BadRequest(new { message = "Values must be positive." });
        r.AreaSqm = d.AreaSqm; r.RatePerSqm = d.RatePerSqm;
        await db.SaveChangesAsync();
        return Ok(new { r.Id, r.PlotNumber, r.AreaSqm, r.RatePerSqm });
    }

    [HttpGet("plot-options/diagnose"), Authorize(Roles = "Admin")]
    public async Task<IActionResult> Diagnose()
    {
        var steps = new List<object>();
        async Task Step(string name, Func<Task<object?>> run)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { var r = await run(); steps.Add(new { name, ok = true, ms = sw.ElapsedMilliseconds, result = r }); }
            catch (Exception ex) { steps.Add(new { name, ok = false, ms = sw.ElapsedMilliseconds, error = (ex.InnerException ?? ex).Message }); }
        }

        db.Database.SetCommandTimeout(TimeSpan.FromSeconds(60));
        await Step("database connection", async () => await db.Database.CanConnectAsync());
        await Step("Agents count", async () => await db.Agents.CountAsync());
        await Step("MidcLocations count", async () => await db.MidcLocations.CountAsync());
        await Step("MidcPlotRecords count", async () => await db.MidcPlotRecords.CountAsync());
        await Step("MidcPlotRecords distinct district+area",
            async () => await db.MidcPlotRecords.Select(r => new { r.District, r.IndustrialArea }).Distinct().CountAsync());
        await Step("districts table", async () => await db.districts.CountAsync());
        await Step("IndustryAreas table", async () => await db.IndustryAreas.CountAsync());
        return Ok(steps);
    }

    // ---------- MIDC Locations ----------
    [HttpGet("locations")]
    public async Task<List<MidcLocation>> Locations(string? district) =>
        await db.MidcLocations.AsNoTracking()
            .Where(l => district == null || l.District == district)
            .OrderBy(l => l.Name).ToListAsync();

    [HttpPost("locations")]
    public async Task<IActionResult> AddLocation(MidcLocation l)
    {
        l.Id = 0;
        l.Name = l.Name?.Trim() ?? "";
        l.District = l.District?.Trim() ?? "";
        l.Phase = l.Phase?.Trim();
        if (string.IsNullOrWhiteSpace(l.Name))
            return BadRequest(new { message = "Location name is required." });

        l.State = "Maharashtra";
        l.IndustrialArea = string.IsNullOrWhiteSpace(l.IndustrialArea) ? l.Name : l.IndustrialArea.Trim();
        var office = await db.MidcPlotRecords.AsNoTracking()
            .Where(r => r.IndustrialArea == l.IndustrialArea && r.RegionalOffice != null && r.RegionalOffice != "")
            .Select(r => r.RegionalOffice)
            .FirstOrDefaultAsync();
        l.RegionalOffice = office ?? l.RegionalOffice;

        var name = l.Name.ToLower();
        var district = (l.District ?? "").ToLower();
        var phase = (l.Phase ?? "").ToLower();
        var existing = await db.MidcLocations.FirstOrDefaultAsync(x =>
            x.Name.ToLower() == name &&
            (x.District ?? "").ToLower() == district &&
            (x.Phase ?? "").ToLower() == phase);

        if (existing != null)
        {
            existing.State ??= l.State;
            existing.IndustrialArea ??= l.IndustrialArea;
            existing.RegionalOffice ??= l.RegionalOffice;
            await db.SaveChangesAsync();
            return Ok(existing);
        }

        db.MidcLocations.Add(l);
        await SyncDistrictAndAreaAsync(l);

        if (!string.IsNullOrWhiteSpace(l.Phase) &&
            !await db.MidcPlotRecords.AnyAsync(r => r.IndustrialArea == l.IndustrialArea && r.PlotNumber == l.Phase))
        {
            db.MidcPlotRecords.Add(new MidcPlotRecords
            {
                RegionalOffice = l.RegionalOffice ?? "",
                District = l.District ?? "",
                IndustrialArea = l.IndustrialArea!,
                PlotNumber = l.Phase!,
                LastSyncedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync();
        ClearCache();
        return Ok(l);
    }

    [HttpPut("locations/{id:int}")]
    public async Task<IActionResult> UpdateLocation(int id, MidcLocation l)
    {
        var e = await db.MidcLocations.FindAsync(id);
        if (e is null) return NotFound();
        e.Name = l.Name?.Trim() ?? e.Name;
        e.District = l.District?.Trim() ?? e.District;
        await SyncDistrictAndAreaAsync(e);
        await db.SaveChangesAsync();
        ClearCache();
        return NoContent();
    }

    private async Task SyncDistrictAndAreaAsync(MidcLocation l)
    {
        if (string.IsNullOrWhiteSpace(l.District) || l.District == NoDistrict) return;
        var districtName = l.District.Trim();
        var district = await db.districts.FirstOrDefaultAsync(d => d.Name.ToLower() == districtName.ToLower());
        if (district == null)
        {
            district = new Districts { Name = districtName, StateName = "Maharashtra", IsActive = true };
            db.districts.Add(district);
            await db.SaveChangesAsync();
        }

        if (string.IsNullOrWhiteSpace(l.Name)) return;
        var areaName = l.Name.Trim();
        if (!await db.IndustryAreas.AnyAsync(a => a.DistrictId == district.Id && a.Name.ToLower() == areaName.ToLower()))
            db.IndustryAreas.Add(new IndustryArea { Name = areaName, DistrictId = district.Id, IsActive = true });
    }

    // ---------- Plots ----------
    [HttpGet("plots")]
    public async Task<IActionResult> Plots(string? district, string? search, PlotStatus? status, int? locationId,
        string? category, decimal? minArea, decimal? maxArea)
    {
        var q = db.Plots.AsNoTracking().AsQueryable();
        if (locationId.HasValue) q = q.Where(p => p.LocationId == locationId.Value);
        if (status.HasValue) q = q.Where(p => p.Status == status.Value);
        if (!string.IsNullOrWhiteSpace(category)) q = q.Where(p => p.Category == category);
        if (minArea.HasValue) q = q.Where(p => p.AreaSqm >= minArea.Value);
        if (maxArea.HasValue) q = q.Where(p => p.AreaSqm <= maxArea.Value);
        if (!string.IsNullOrWhiteSpace(district)) q = q.Where(p => p.Location!.District == district);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(p => p.PlotNumber.Contains(s) || p.Location!.Name.Contains(s));
        }

        var rows = await q.OrderByDescending(p => p.Id).Take(500)
            .Select(p => new
            {
                p.Id,
                p.LocationId,
                Location = p.Location != null ? p.Location.Name : null,
                District = p.Location != null ? p.Location.District : null,
                Phase = p.Location != null ? p.Location.Phase : null,
                p.PlotNumber,
                p.PlotSeries,
                p.Category,
                p.AreaSqm,
                p.RatePerSqm,
                TotalValue = p.AreaSqm * p.RatePerSqm,
                p.Status,
                p.IsOfficiallyVerified,
                p.LayoutUrl,
                p.Remarks,
                p.LastUpdated
            })
            .ToListAsync();

        return Ok(rows.Select(r => new
        {
            r.Id,
            r.LocationId,
            r.Location,
            r.District,
            r.Phase,
            r.PlotNumber,
            r.PlotSeries,
            r.Category,
            r.AreaSqm,
            r.RatePerSqm,
            r.TotalValue,
            Status = r.Status.ToString(),
            r.IsOfficiallyVerified,
            r.LayoutUrl,
            r.Remarks,
            r.LastUpdated
        }));
    }

    [HttpGet("plots/{id:int}")]
    public async Task<IActionResult> GetPlot(int id)
    {
        var p = await db.Plots.AsNoTracking().Include(x => x.Location).FirstOrDefaultAsync(x => x.Id == id);
        return p is null ? NotFound() : Ok(p);
    }

    [HttpPost("plots")]
    public async Task<IActionResult> AddPlot(Plot p)
    {
        p.Id = 0; p.Location = null;
        p.PlotNumber = p.PlotNumber?.Trim() ?? "";
        if (p.PlotNumber == "") return BadRequest(new { message = "Plot number is required." });
        if (p.AreaSqm < 0 || p.RatePerSqm < 0) return BadRequest(new { message = "Area and rate cannot be negative." });
        if (!await db.MidcLocations.AnyAsync(l => l.Id == p.LocationId))
            return BadRequest(new { message = "The selected MIDC location was not found." });
        if (await db.Plots.AnyAsync(x => x.LocationId == p.LocationId && x.PlotNumber == p.PlotNumber))
            return Conflict(new { message = "This plot is already added for the selected location." });

        if (string.IsNullOrWhiteSpace(p.Category)) p.Category = "Industrial";
        p.LastUpdated = DateTime.UtcNow;
        db.Plots.Add(p);
        await db.SaveChangesAsync();
        return Ok(p);
    }

    [HttpPut("plots/{id:int}")]
    public async Task<IActionResult> UpdatePlot(int id, Plot p)
    {
        var e = await db.Plots.FindAsync(id);
        if (e is null) return NotFound();
        if (p.AreaSqm < 0 || p.RatePerSqm < 0) return BadRequest(new { message = "Area and rate cannot be negative." });

        if (!string.IsNullOrWhiteSpace(p.PlotNumber)) e.PlotNumber = p.PlotNumber.Trim();
        if (p.LocationId > 0 && await db.MidcLocations.AnyAsync(l => l.Id == p.LocationId)) e.LocationId = p.LocationId;
        e.PlotSeries = p.PlotSeries;
        e.AreaSqm = p.AreaSqm;
        e.RatePerSqm = p.RatePerSqm;
        if (!string.IsNullOrWhiteSpace(p.Category)) e.Category = p.Category;
        e.Status = p.Status;
        e.IsOfficiallyVerified = p.IsOfficiallyVerified;
        e.LayoutUrl = p.LayoutUrl;
        e.Remarks = p.Remarks;
        e.LastUpdated = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpDelete("plots/{id:int}"), Authorize(Roles = "Admin")]
    public async Task<IActionResult> DeletePlot(int id)
    {
        var e = await db.Plots.FindAsync(id);
        if (e is null) return NotFound();
        db.Plots.Remove(e);
        await db.SaveChangesAsync();
        return NoContent();
    }
}
