using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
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

        // GET: api/midc/sync/status
        [HttpGet("sync/status")]
        public IActionResult GetSyncStatus() => Ok(_status);

        private async Task RunSyncAsync(SyncStatus status)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var scraper = scope.ServiceProvider.GetRequiredService<MidcLandBankScraperService>();

                status.Message = "Loading existing records...";
                var existing = (await db.MidcPlotRecords.ToListAsync())
                    .GroupBy(x => Key(x.IndustrialArea, x.PlotNumber))
                    .ToDictionary(g => g.Key, g => g.First());

                var seen = new HashSet<string>();
                for (int page = 0; page < 50; page++)
                {
                    status.Message = $"Reading page {page + 1}...";
                    var rows = await scraper.FetchAndParsePlotsAsync(page);
                    status.PagesRead = page + 1;

                    // the site may send everything on page 0, so stop when a page adds nothing new
                    var fresh = rows.Where(r => seen.Add(Key(r.IndustrialArea, r.PlotNumber))).ToList();
                    if (fresh.Count == 0) break;

                    foreach (var item in fresh)
                    {
                        if (!existing.TryGetValue(Key(item.IndustrialArea, item.PlotNumber), out var e))
                        {
                            db.MidcPlotRecords.Add(item);
                            status.Inserted++;
                            continue;
                        }

                        bool changed = e.IaCode != item.IaCode || e.PropertyId != item.PropertyId
                                    || e.GisUrl != item.GisUrl || e.RegionalOffice != item.RegionalOffice
                                    || (!string.IsNullOrEmpty(item.District) && e.District != item.District);
                        e.IaCode = item.IaCode; e.PropertyId = item.PropertyId; e.GisUrl = item.GisUrl;
                        e.RegionalOffice = item.RegionalOffice;
                        if (!string.IsNullOrEmpty(item.District)) e.District = item.District; // keep old district if blank
                        e.LastSyncedAt = DateTime.UtcNow;
                        if (changed) status.Updated++;
                    }
                    await Task.Delay(500);
                }

                status.Message = "Saving to database...";
                await db.SaveChangesAsync();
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
                .GroupBy(x => new { x.RegionalOffice, x.District, x.IndustrialArea })
                .Select(g => new
                {
                    g.Key.RegionalOffice,
                    g.Key.District,
                    g.Key.IndustrialArea,
                    Plots = g.Count(),
                    WithGis = g.Sum(x => x.PropertyId != null && x.PropertyId != "" ? 1 : 0)
                })
                .OrderBy(x => x.IndustrialArea).ToListAsync();

            var lastSyncedAt = await _context.MidcPlotRecords.MaxAsync(x => (DateTime?)x.LastSyncedAt);
            return Ok(new { total = areas.Sum(a => a.Plots), withGis = areas.Sum(a => a.WithGis), lastSyncedAt, areas });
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