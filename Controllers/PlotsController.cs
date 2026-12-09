using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;
namespace ShaydreCrm.Api.Controllers;

[ApiController, Authorize, Route("api")]
public class PlotsController(AppDbContext db) : ControllerBase
{
    // ---------- Cascading dropdowns (from MidcPlotRecords) ----------
    private const string NoDistrict = "District not set";

    // MIDC records first, then manually entered locations. The first spelling of a name wins.
    private async Task<List<(string District, string Area)>> DistrictAreasAsync()
    {
        var pairs = await db.MidcPlotRecords.AsNoTracking()
            .Where(r => r.IndustrialArea != null && r.IndustrialArea != "")
            .Select(r => new { r.District, r.IndustrialArea }).Distinct().ToListAsync();

        // Uses the record's District; if blank, looks it up from your IndustryAreas master
        var master = await (from a in db.IndustryAreas
                            join d in db.districts on a.DistrictId equals d.Id
                            select new { Area = a.Name, District = d.Name }).ToListAsync();
        var lookup = master.GroupBy(x => x.Area.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().District, StringComparer.OrdinalIgnoreCase);

        var fromRecords = pairs.Select(p => (
            !string.IsNullOrWhiteSpace(p.District) ? p.District
                : lookup.GetValueOrDefault(p.IndustrialArea.Trim(), NoDistrict),
            p.IndustrialArea));

        var manual = (await db.MidcLocations.AsNoTracking()
            .Select(l => new { l.District, Area = l.IndustrialArea ?? l.Name }).Distinct().ToListAsync())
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
    public async Task<IActionResult> MidcAreas(string district) =>
        Ok(Distinct((await DistrictAreasAsync())
            .Where(x => string.Equals(x.District, district, StringComparison.OrdinalIgnoreCase)).Select(x => x.Area)));

    [HttpGet("plot-options/plots")]
    public async Task<IActionResult> MidcPlots(string area)
    {
        var rows = await db.MidcPlotRecords.AsNoTracking().Where(r => r.IndustrialArea == area)
            .Select(r => new { r.PlotNumber, r.GisUrl, r.AreaSqm, r.RatePerSqm }).ToListAsync();

        // plots typed in manually earlier (the Phase column holds the plot number)
        var manual = await db.MidcLocations.AsNoTracking()
            .Where(l => (l.IndustrialArea ?? l.Name) == area && l.Phase != null && l.Phase != "")
            .Select(l => new
            {
                PlotNumber = l.Phase!,
                GisUrl = (string?)null,
                AreaSqm = (double?)null,
                RatePerSqm = (double?)null
            }).ToListAsync();

        // one entry per plot, preferring the row that has a GIS link, area and rate
        return Ok(rows
            .Select(r => new { r.PlotNumber, GisUrl = (string?)r.GisUrl, r.AreaSqm, r.RatePerSqm })
            .Concat(manual)
            .GroupBy(r => r.PlotNumber, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                PlotNumber = g.First().PlotNumber,
                GisUrl = g.Select(x => x.GisUrl).FirstOrDefault(u => !string.IsNullOrEmpty(u)),
                AreaSqm = g.Select(x => x.AreaSqm).FirstOrDefault(v => v > 0),
                RatePerSqm = g.Select(x => x.RatePerSqm).FirstOrDefault(v => v > 0)
            })
            .OrderBy(x => x.PlotNumber, StringComparer.OrdinalIgnoreCase));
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
        l.District = l.District?.Trim();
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

        // One row per district + industrial area + plot (Phase column holds the plot number)
        var name = l.Name.ToLower();
        var district = (l.District ?? "").ToLower();
        var phase = (l.Phase ?? "").ToLower();
        var existing = await db.MidcLocations.FirstOrDefaultAsync(x =>
            x.Name.ToLower() == name &&
            (x.District ?? "").ToLower() == district &&
            (x.Phase ?? "").ToLower() == phase);

        if (existing != null)
        {
            // fill columns that older rows left NULL
            existing.State ??= l.State;
            existing.IndustrialArea ??= l.IndustrialArea;
            existing.RegionalOffice ??= l.RegionalOffice;
            await db.SaveChangesAsync();
            return Ok(existing);
        }

        db.MidcLocations.Add(l);
        await SyncDistrictAndAreaAsync(l);
        await db.SaveChangesAsync();
        return Ok(l);
    }

    [HttpPut("locations/{id:int}")]
    public async Task<IActionResult> UpdateLocation(int id, MidcLocation l)
    {
        var e = await db.MidcLocations.FindAsync(id);
        if (e is null) return NotFound();
        e.Name = l.Name?.Trim() ?? e.Name;
        e.District = l.District?.Trim();
        await SyncDistrictAndAreaAsync(e);
        await db.SaveChangesAsync();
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
    public async Task<IActionResult> Search(int? locationId, string? district, PlotStatus? status, string? category,
        decimal? minArea, decimal? maxArea, string? plotNumber)
    {
        var q = db.Plots.AsNoTracking().Include(p => p.Location).AsQueryable();
        if (locationId.HasValue) q = q.Where(p => p.LocationId == locationId);
        if (!string.IsNullOrEmpty(district)) q = q.Where(p => p.Location!.District == district);
        if (status.HasValue) q = q.Where(p => p.Status == status);
        if (!string.IsNullOrEmpty(category)) q = q.Where(p => p.Category == category);
        if (minArea.HasValue) q = q.Where(p => p.AreaSqm >= minArea);
        if (maxArea.HasValue) q = q.Where(p => p.AreaSqm <= maxArea);
        if (!string.IsNullOrEmpty(plotNumber)) q = q.Where(p => p.PlotNumber.Contains(plotNumber));

        var rows = await q.OrderBy(p => p.Location!.Name).ThenBy(p => p.PlotNumber).Take(500).ToListAsync();
        return Ok(rows.Select(ToDto));
    }

    [HttpGet("plots/{id:int}")]
    public async Task<IActionResult> GetPlot(int id)
    {
        var p = await db.Plots.AsNoTracking().Include(x => x.Location).FirstOrDefaultAsync(x => x.Id == id);
        return p is null ? NotFound() : Ok(ToDto(p));
    }

    private static object ToDto(Plot p) => new
    {
        p.Id,
        p.LocationId,
        Location = p.Location!.Name,
        p.Location.District,
        p.PlotNumber,
        p.PlotSeries,
        p.AreaSqm,
        p.Category,
        p.RatePerSqm,
        Status = p.Status.ToString(),
        p.IsOfficiallyVerified,
        p.Remarks,
        p.LayoutUrl,
        p.LastUpdated,
        TotalValue = p.AreaSqm * p.RatePerSqm
    };

    [HttpPost("plots")]
    public async Task<IActionResult> AddPlot(Plot p)
    {
        if (await db.Plots.AnyAsync(x => x.LocationId == p.LocationId && x.PlotNumber == p.PlotNumber))
            return Conflict(new { message = "Plot number already exists for this MIDC." });
        p.Id = 0; p.Location = null; p.LastUpdated = DateTime.UtcNow;
        db.Plots.Add(p);
        await db.SaveChangesAsync();
        return Ok(p);
    }

    [HttpPut("plots/{id:int}")]
    public async Task<IActionResult> UpdatePlot(int id, Plot p)
    {
        var e = await db.Plots.FindAsync(id);
        if (e is null) return NotFound();
        if (await db.Plots.AnyAsync(x => x.Id != id && x.LocationId == e.LocationId && x.PlotNumber == p.PlotNumber))
            return Conflict(new { message = "Plot number already exists for this MIDC." });

        e.PlotNumber = p.PlotNumber; e.PlotSeries = p.PlotSeries; e.AreaSqm = p.AreaSqm; e.Category = p.Category;
        e.RatePerSqm = p.RatePerSqm; e.Status = p.Status; e.IsOfficiallyVerified = p.IsOfficiallyVerified;
        e.Remarks = p.Remarks; e.LayoutUrl = p.LayoutUrl; e.LastUpdated = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpDelete("plots/{id:int}")]
    public async Task<IActionResult> DeletePlot(int id)
    {
        var e = await db.Plots.FindAsync(id);
        if (e is null) return NotFound();
        db.Plots.Remove(e);
        await db.SaveChangesAsync();
        return NoContent();
    }
}