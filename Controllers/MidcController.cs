using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;
using ShaydreCrm.Api.Services;

namespace ShaydreCrm.Api.Controllers
{
    [Authorize]
    [Route("api/[controller]")]
    [ApiController]
    public class MidcController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IServiceScopeFactory _scopeFactory;

        public MidcController(AppDbContext context, IServiceScopeFactory scopeFactory)
        {
            _context = context;
            _scopeFactory = scopeFactory;
        }

        public class SyncStatus
        {
            public bool Running { get; set; }
            public bool Failed { get; set; }
            public DateTime? StartedAt { get; set; }
            public DateTime? FinishedAt { get; set; }
            public int Inserted { get; set; }
            public int Updated { get; set; }
            public int PagesRead { get; set; }
            public string Message { get; set; } = "Not run yet.";
        }

        private static readonly object Gate = new();
        private static SyncStatus _status = new();

        private static string Key(string? area, string? plot) =>
            $"{(area ?? "").Trim()}|{(plot ?? "").Trim()}".ToLowerInvariant();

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

        // POST: api/midc/sync -> starts the pull in the background (a full sync takes minutes)
        [HttpPost("sync")]
        public IActionResult StartSync()
        {
            SyncStatus status;
            lock (Gate)
            {
                if (_status.Running) return Conflict(new { message = "A sync is already running." });
                status = _status = new SyncStatus { Running = true, StartedAt = DateTime.UtcNow, Message = "Starting..." };
            }
            _ = Task.Run(() => RunSyncAsync(status));
            return Accepted(status);
        }

        // POST: api/midc/sync-gis -> adds vacant plots from the GIS portal that the land bank does not list
        // and fills in area / rate / GIS link / latitude / longitude on plots that are missing them
        [HttpPost("sync-gis")]
        public IActionResult StartGisSync()
        {
            SyncStatus status;
            lock (Gate)
            {
                if (_status.Running) return Conflict(new { message = "A sync is already running." });
                status = _status = new SyncStatus { Running = true, StartedAt = DateTime.UtcNow, Message = "Starting GIS sync..." };
            }
            _ = Task.Run(() => RunGisSyncAsync(status));
            return Accepted(status);
        }

        private async Task RunGisSyncAsync(SyncStatus status)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var gis = scope.ServiceProvider.GetRequiredService<MidcGisService>();
                db.ChangeTracker.AutoDetectChangesEnabled = false;

                status.Message = "Reading industrial areas...";
                var areaInfo = (await gis.GetAreasAsync()).GroupBy(a => a.IaCode).ToDictionary(g => g.Key, g => g.First());

                // plots already saved: key -> which details the row already has
                status.Message = "Checking saved plots...";
                var saved = (await db.MidcPlotRecords.AsNoTracking()
                        .Select(x => new { x.IaCode, x.PlotNumber, x.PropertyId, x.GisUrl, x.AreaSqm, x.RatePerSqm, x.Latitude, x.Longitude })
                        .ToListAsync())
                    .GroupBy(x => $"{x.IaCode}|{(x.PlotNumber ?? "").Trim().ToLowerInvariant()}")
                    .ToDictionary(g => g.Key, g => (
                        HasLink: g.Any(x => !string.IsNullOrEmpty(x.PropertyId) && !string.IsNullOrEmpty(x.GisUrl) && x.GisUrl.Contains("/MIDCGISPortal/", StringComparison.OrdinalIgnoreCase)),
                        HasArea: g.Any(x => x.AreaSqm != null),
                        HasRate: g.Any(x => x.RatePerSqm != null),
                        HasCoords: g.Any(x => x.Latitude != null && x.Longitude != null)));

                var plots = await gis.GetVacantPlotsAsync(m => status.Message = m);

                // only plots that are new, or that still lack a valid GIS link / area / rate / coordinates, are processed
                var todo = plots.Where(p =>
                {
                    if (!saved.TryGetValue($"{p.IaCode}|{p.PlotNumber.ToLowerInvariant()}", out var s)) return true;
                    return (!s.HasLink && !string.IsNullOrEmpty(p.PropertyId))
                        || (!s.HasArea && p.Area > 0)
                        || (!s.HasRate && p.Rate > 0)
                        || (!s.HasCoords && p.Latitude != null && p.Longitude != null);
                }).ToList();
                int skipped = plots.Count - todo.Count;
                var groups = todo.GroupBy(p => p.IaCode).ToList();
                bool hasBlankCode = await db.MidcPlotRecords.AnyAsync(x => x.IaCode == null || x.IaCode == "");

                foreach (var g in groups)
                {
                    string code = g.Key.ToString();
                    status.Message = $"Saving {g.First().IaName} ({status.PagesRead + 1} of {groups.Count})...";
                    areaInfo.TryGetValue(g.Key, out var info);
                    string guessArea = info?.IaName is { Length: > 0 } nm ? nm : g.First().IaName;

                    var existing = await (hasBlankCode
                        ? db.MidcPlotRecords.Where(x => x.IaCode == code || ((x.IaCode == null || x.IaCode == "") && x.IndustrialArea == guessArea))
                        : db.MidcPlotRecords.Where(x => x.IaCode == code)).ToListAsync();
                    var byPlot = existing.GroupBy(x => (x.PlotNumber ?? "").Trim().ToLowerInvariant())
                        .ToDictionary(k => k.Key, k => k.First());

                    var known = existing.FirstOrDefault();
                    string area = known?.IndustrialArea ?? guessArea;
                    string district = !string.IsNullOrEmpty(known?.District) ? known!.District
                        : !string.IsNullOrEmpty(info?.District) ? info!.District : g.First().District;
                    string office = existing.Select(x => x.RegionalOffice).FirstOrDefault(o => !string.IsNullOrEmpty(o)) ?? info?.Office ?? "";

                    var added = new HashSet<string>();
                    foreach (var p in g)
                    {
                        string key = p.PlotNumber.ToLowerInvariant();
                        if (added.Contains(key)) continue;
                        string gisUrl = BuildGisUrl(code, p.PropertyId);

                        if (byPlot.TryGetValue(key, out var e))
                        {
                            bool changed = false;
                            if (string.IsNullOrEmpty(e.IaCode)) { e.IaCode = code; changed = true; }
                            if (string.IsNullOrEmpty(e.PropertyId) && !string.IsNullOrEmpty(p.PropertyId))
                            {
                                e.PropertyId = p.PropertyId;
                                e.GisUrl = gisUrl;
                                changed = true;
                            }
                            else if (!string.IsNullOrEmpty(e.PropertyId) &&
                                     (string.IsNullOrEmpty(e.GisUrl) || !e.GisUrl.Contains("/MIDCGISPortal/", StringComparison.OrdinalIgnoreCase)))
                            {
                                e.GisUrl = BuildGisUrl(code, e.PropertyId);
                                changed = true;
                            }
                            if (e.AreaSqm == null && p.Area > 0) { e.AreaSqm = p.Area; changed = true; }
                            if (e.RatePerSqm == null && p.Rate > 0) { e.RatePerSqm = p.Rate; changed = true; }
                            if (e.Latitude == null && p.Latitude != null) { e.Latitude = p.Latitude; changed = true; }
                            if (e.Longitude == null && p.Longitude != null) { e.Longitude = p.Longitude; changed = true; }

                            if (changed)
                            {
                                e.LastSyncedAt = DateTime.UtcNow;
                                db.Entry(e).State = EntityState.Modified;
                                status.Updated++;
                            }
                            continue;
                        }

                        added.Add(key);
                        db.MidcPlotRecords.Add(new MidcPlotRecords
                        {
                            RegionalOffice = office,
                            District = district,
                            IndustrialArea = area,
                            PlotNumber = p.PlotNumber,
                            IaCode = code,
                            PropertyId = p.PropertyId ?? "",
                            GisUrl = gisUrl,
                            AreaSqm = p.Area > 0 ? p.Area : null,
                            RatePerSqm = p.Rate > 0 ? p.Rate : null,
                            Latitude = p.Latitude,
                            Longitude = p.Longitude,
                            LastSyncedAt = DateTime.UtcNow
                        });
                        status.Inserted++;
                    }

                    await db.SaveChangesAsync();
                    db.ChangeTracker.Clear();
                    status.PagesRead++;
                }

                // fill blank regional office / district on saved rows (does nothing when none are blank)
                status.Message = "Filling regional offices...";
                bool blankOffice = await db.MidcPlotRecords.AnyAsync(x => x.RegionalOffice == null || x.RegionalOffice == "");
                bool blankDistrict = await db.MidcPlotRecords.AnyAsync(x => x.District == null || x.District == "");
                foreach (var a in areaInfo.Values)
                {
                    if (!blankOffice && !blankDistrict) break;
                    string code = a.IaCode.ToString();
                    if (blankOffice && a.Office.Length > 0)
                        await db.MidcPlotRecords.Where(x => x.IaCode == code && (x.RegionalOffice == null || x.RegionalOffice == ""))
                            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RegionalOffice, a.Office));
                    if (blankDistrict && a.District.Length > 0)
                        await db.MidcPlotRecords.Where(x => x.IaCode == code && (x.District == null || x.District == ""))
                            .ExecuteUpdateAsync(s => s.SetProperty(x => x.District, a.District));
                }

                PlotsController.ClearCache();
                status.Message = $"GIS sync complete: {plots.Count} vacant plots read, {skipped} already up to date, {status.Inserted} added, {status.Updated} updated.";
            }
            catch (Exception ex)
            {
                status.Failed = true;
                status.Message = "GIS sync failed: " + (ex.InnerException?.Message ?? ex.Message);
            }
            finally
            {
                status.Running = false;
                status.FinishedAt = DateTime.UtcNow;
            }
        }

        // GET: api/midc/sync/status
        [HttpGet("sync/status")]
        public IActionResult GetSyncStatus() => Ok(_status);

        // One district at a time: read it, save it, free the memory, then go on to the next
        private async Task RunSyncAsync(SyncStatus status)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var scraper = scope.ServiceProvider.GetRequiredService<MidcLandBankScraperService>();
                db.ChangeTracker.AutoDetectChangesEnabled = false;

                status.Message = "Reading district list...";
                var districts = await scraper.GetDistrictsAsync();
                if (districts.Count == 0) throw new InvalidOperationException("Could not read the district list from the MIDC site.");

                foreach (var (districtId, districtName) in districts)
                {
                    status.Message = $"Reading {districtName} ({status.PagesRead + 1} of {districts.Count})...";
                    var rows = await scraper.FetchDistrictPlotsAsync(districtId, districtName);

                    var seen = new HashSet<string>();
                    var fresh = rows.Where(r => seen.Add(Key(r.IndustrialArea, r.PlotNumber))).ToList();

                    var areas = fresh.Select(r => r.IndustrialArea).Distinct().ToList();
                    var existing = (await db.MidcPlotRecords.Where(x => areas.Contains(x.IndustrialArea)).ToListAsync())
                        .GroupBy(x => Key(x.IndustrialArea, x.PlotNumber))
                        .ToDictionary(g => g.Key, g => g.First());

                    foreach (var item in fresh)
                    {
                        if (!existing.TryGetValue(Key(item.IndustrialArea, item.PlotNumber), out var e))
                        {
                            db.MidcPlotRecords.Add(item);
                            status.Inserted++;
                            continue;
                        }

                        bool changed =
                               (!string.IsNullOrEmpty(item.IaCode) && e.IaCode != item.IaCode)
                            || (!string.IsNullOrEmpty(item.PropertyId) && e.PropertyId != item.PropertyId)
                            || (!string.IsNullOrEmpty(item.GisUrl) && e.GisUrl != item.GisUrl)
                            || (!string.IsNullOrEmpty(item.RegionalOffice) && e.RegionalOffice != item.RegionalOffice)
                            || (!string.IsNullOrEmpty(item.District) && e.District != item.District);

                        if (!string.IsNullOrEmpty(item.IaCode)) e.IaCode = item.IaCode;
                        if (!string.IsNullOrEmpty(item.PropertyId)) e.PropertyId = item.PropertyId;
                        if (!string.IsNullOrEmpty(item.GisUrl)) e.GisUrl = item.GisUrl;
                        if (!string.IsNullOrEmpty(item.RegionalOffice)) e.RegionalOffice = item.RegionalOffice;
                        if (!string.IsNullOrEmpty(item.District)) e.District = item.District;
                        e.LastSyncedAt = DateTime.UtcNow;
                        if (changed) { status.Updated++; db.Entry(e).State = EntityState.Modified; }
                    }

                    await db.SaveChangesAsync();
                    db.ChangeTracker.Clear();
                    status.PagesRead++;
                    await Task.Delay(500);
                }

                PlotsController.ClearCache();
                status.Message = "Sync complete.";
            }
            catch (Exception ex)
            {
                status.Failed = true;
                status.Message = "Sync failed: " + (ex.InnerException?.Message ?? ex.Message);
            }
            finally
            {
                status.Running = false;
                status.FinishedAt = DateTime.UtcNow;
            }
        }

        // GET: api/midc/summary -> counts and one row per industrial area, for the sync screen
        [HttpGet("summary")]
        public async Task<IActionResult> GetSummary()
        {
            var areas = await _context.MidcPlotRecords.AsNoTracking()
                .GroupBy(x => x.IaCode)
                .Select(g => new
                {
                    RegionalOffice = g.Max(x => x.RegionalOffice),
                    District = g.Max(x => x.District),
                    IndustrialArea = g.Max(x => x.IndustrialArea),
                    Plots = g.Count(),
                    WithGis = g.Sum(x => x.PropertyId != null && x.PropertyId != "" ? 1 : 0)
                })
                .ToListAsync();

            var lastSyncedAt = await _context.MidcPlotRecords.MaxAsync(x => (DateTime?)x.LastSyncedAt);
            return Ok(new
            {
                total = areas.Sum(a => a.Plots),
                withGis = areas.Sum(a => a.WithGis),
                lastSyncedAt,
                areas = areas.OrderBy(a => a.IndustrialArea)
            });
        }

        // GET: api/midc/areas -> Returns Regional Offices & Industrial Areas for Angular
        [HttpGet("areas")]
        public async Task<IActionResult> GetIndustrialAreas()
        {
            var areas = await _context.MidcPlotRecords
                .Select(x => new { x.RegionalOffice, x.District, x.IndustrialArea, x.IaCode })
                .Distinct()
                .OrderBy(x => x.IndustrialArea)
                .ToListAsync();

            return Ok(areas);
        }

        // GET: api/midc/plots?iaCode=4400 -> Returns plots & GIS links for a selected area
        [HttpGet("plots")]
        public async Task<IActionResult> GetPlotsByArea([FromQuery] string iaCode)
        {
            var plots = await _context.MidcPlotRecords
                .Where(x => x.IaCode == iaCode)
                .ToListAsync();

            return Ok(plots);
        }
    }
}
