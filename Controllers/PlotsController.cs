using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;
namespace ShaydreCrm.Api.Controllers;

[ApiController, Authorize, Route("api")]
public class PlotsController(AppDbContext db) : ControllerBase
{
    private const string NoDistrict = "District not set";

    private async Task<List<(string District, string Area)>> DistrictAreasAsync()
    {
        var pairs = await db.MidcPlotRecords.AsNoTracking()
            .Where(r => r.IndustrialArea != null && r.IndustrialArea != "")
            .Select(r => new { r.District, r.IndustrialArea }).Distinct().ToListAsync();

        var master = await (from a in db.IndustryAreas
                            join d in db.districts on a.DistrictId equals d.Id
                            select new { Area = a.Name, District = d.Name }).ToListAsync();
        var lookup = master.GroupBy(x => x.Area.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().District, StringComparer.OrdinalIgnoreCase);

        var fromRecords = pairs.Select(p => (
            !string.IsNullOrWhiteSpace(p.District) ? p.District.Trim()
                : lookup.GetValueOrDefault(p.IndustrialArea.Trim(), NoDistrict),
            p.IndustrialArea.Trim()));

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
    public async Task<IActionResult> MidcAreas([FromQuery] string? district)
    {
        if (string.IsNullOrWhiteSpace(district)) return Ok(Array.Empty<string>());
        return Ok(Distinct((await DistrictAreasAsync())
            .Where(x => string.Equals(x.District, district.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Area)));
    }

    // Every item is a real MidcPlotRecords row, so the Id can be saved on the customer / quotation.
    [HttpGet("plot-options/plots")]
    public async Task<IActionResult> MidcPlots([FromQuery] string? area)
    {
        area = area?.Trim();
        if (string.IsNullOrEmpty(area)) return Ok(Array.Empty<object>());

        var rows = await db.MidcPlotRecords.AsNoTracking()
            .Where(r => r.IndustrialArea == area && r.PlotNumber != "")
            .Select(r => new { r.Id, r.PlotNumber, r.GisUrl, r.AreaSqm, r.RatePerSqm })
            .ToListAsync();

        // one entry per plot number: keep the row with the most data (area, rate, GIS link)
        var result = rows
            .GroupBy(r => r.PlotNumber.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g
                .OrderByDescending(x => (x.AreaSqm > 0 ? 1 : 0) + (x.RatePerSqm > 0 ? 1 : 0) + (!string.IsNullOrEmpty(x.GisUrl) ? 1 : 0))
                .ThenBy(x => x.Id)
                .First())
            .OrderBy(x => x.PlotNumber, StringComparer.OrdinalIgnoreCase)
            .Select(x => new
            {
                x.Id,
                PlotNumber = x.PlotNumber.Trim(),
                GisUrl = string.IsNullOrEmpty(x.GisUrl) ? null : x.GisUrl,
                AreaSqm = x.AreaSqm > 0 ? x.AreaSqm : null,
                RatePerSqm = x.RatePerSqm > 0 ? x.RatePerSqm : null
            })
            .ToList();

        return Ok(result);
    }

    // Area and rate are not provided by the MIDC sync, so staff can enter them here once.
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

    // ---------- MIDC Locations ---------- (unchanged except the marked lines in AddLocation)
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

        // NEW: a manually typed plot also gets a MidcPlotRecords row so it can be selected on forms
        if (!string.IsNullOrWhiteSpace(l.Phase) &&
            !await db.MidcPlotRecords.AnyAsync(r => r.IndustrialArea == l.IndustrialArea && r.PlotNumber == l.Phase))
        {
            db.MidcPlotRecords.Add(new MidcPlotRecord
            {
                RegionalOffice = l.RegionalOffice ?? "",
                District = l.District ?? "",
                IndustrialArea = l.IndustrialArea!,
                PlotNumber = l.Phase!,
                LastSyncedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync();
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
    // UpdateLocation, SyncDistrictAndAreaAsync and the whole "Plots" section stay exactly as they are.
}