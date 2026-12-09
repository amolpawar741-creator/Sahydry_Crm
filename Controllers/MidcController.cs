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
        // and fills in area / rate / GIS link on plots that are missing them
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
                        .Select(x => new { x.IaCode, x.PlotNumber, x.PropertyId, x.AreaSqm, x.RatePerSqm }).ToListAsync())
                    .GroupBy(x => $"{x.IaCode}|{(x.PlotNumber ?? "").Trim().ToLowerInvariant()}")
                    .ToDictionary(g => g.Key, g => (
                        HasLink: g.Any(x => !string.IsNullOrEmpty(x.PropertyId)),
                        HasArea: g.Any(x => x.AreaSqm != null),
                        HasRate: g.Any(x => x.RatePerSqm != null)));

                var plots = await gis.GetVacantPlotsAsync(m => status.Message = m);

                // only plots that are new, or that still lack a GIS link / area / rate, are processed
                var todo = plots.Where(p =>
                {
                    if (!saved.TryGetValue($"{p.IaCode}|{p.PlotNumber.ToLowerInvariant()}", out var s)) return true;
                    return (!s.HasLink && !string.IsNullOrEmpty(p.PropertyId))
                        || (!s.HasArea && p.Area > 0)
                        || (!s.HasRate && p.Rate > 0);
                }).ToList();
                int skipped = plots.Count - todo.Count;
                var groups = todo.GroupBy(p => p.IaCode).ToList();

                foreach (var g in groups)
                {
                    string code = g.Key.ToString();
                    status.Message = $"Saving {g.First().IaName} ({status.PagesRead + 1} of {groups.Count})...";
                    areaInfo.TryGetValue(g.Key, out var info);

                    var existing = await db.MidcPlotRecords.Where(x => x.IaCode == code).ToListAsync();
                    var byPlot = existing.GroupBy(x => (x.PlotNumber ?? "").Trim().ToLowerInvariant())
                        .ToDictionary(k => k.Key, k => k.First());

                    // keep the land bank's spelling when we already have it
                    var known = existing.FirstOrDefault();
                    string area = known?.IndustrialArea ?? (info?.IaName is { Length: > 0 } n ? n : g.First().IaName);
                    string district = !string.IsNullOrEmpty(known?.District) ? known!.District
                        : !string.IsNullOrEmpty(info?.District) ? info!.District : g.First().District;
                    string office = existing.Select(x => x.RegionalOffice).FirstOrDefault(o => !string.IsNullOrEmpty(o)) ?? info?.Office ?? "";

                    var added = new HashSet<string>();
                    foreach (var p in g)
                    {
                        string key = p.PlotNumber.ToLowerInvariant();
                        if (added.Contains(key)) continue;
                        string gisUrl = string.IsNullOrEmpty(p.PropertyId) ? ""
                            : $"https://gis.midcindia.org/MIDCGISPortal/?IACode={p.IaCode}&PropertyId={Uri.EscapeDataString(p.PropertyId)}";

                        if (byPlot.TryGetValue(key, out var e))
                        {
                            bool changed = false;
                            if (string.IsNullOrEmpty(e.PropertyId) && !string.IsNullOrEmpty(p.PropertyId))
                            {
                                e.PropertyId = p.PropertyId; e.GisUrl = gisUrl; changed = true;
                            }
                            if (e.AreaSqm == null && p.Area > 0) { e.AreaSqm = p.Area; changed = true; }
                            if (e.RatePerSqm == null && p.Rate > 0) { e.RatePerSqm = p.Rate; changed = true; }

                            if (changed)
                            {
                                e.LastSyncedAt = DateTime.UtcNow;
                                db.Entry(e).State = EntityState.Modified;
                                status.Updated++;
                            }
                            continue;
                        }

                        added.Add(key);
                        db.MidcPlotRecords.Add(new MidcPlotRecord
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
                foreach (var a in areaInfo.Values)
                {
                    string code = a.IaCode.ToString();
                    if (a.Office.Length > 0)
                        await db.MidcPlotRecords.Where(x => x.IaCode == code && (x.RegionalOffice == null || x.RegionalOffice == ""))
                            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RegionalOffice, a.Office));
                    if (a.District.Length > 0)
                        await db.MidcPlotRecords.Where(x => x.IaCode == code && (x.District == null || x.District == ""))
                            .ExecuteUpdateAsync(s => s.SetProperty(x => x.District, a.District));
                }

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

                        bool changed = e.IaCode != item.IaCode || e.PropertyId != item.PropertyId || e.GisUrl != item.GisUrl
                                    || e.RegionalOffice != item.RegionalOffice || e.District != item.District;
                        e.IaCode = item.IaCode; e.PropertyId = item.PropertyId; e.GisUrl = item.GisUrl;
                        e.RegionalOffice = item.RegionalOffice; e.District = item.District;
                        e.LastSyncedAt = DateTime.UtcNow;
                        if (changed) { status.Updated++; db.Entry(e).State = EntityState.Modified; }
                    }

                    await db.SaveChangesAsync();
                    db.ChangeTracker.Clear();       // release this district's rows
                    status.PagesRead++;             // counts districts done
                    await Task.Delay(500);
                }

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
            // grouped by area code (a short key) so the query stays light on the shared database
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