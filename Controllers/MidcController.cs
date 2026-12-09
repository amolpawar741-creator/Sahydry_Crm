using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Services;

namespace ShaydreCrm.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class MidcController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly MidcLandBankScraperService _scraperService;

        public MidcController(AppDbContext context, MidcLandBankScraperService scraperService)
        {
            _context = context;
            _scraperService = scraperService;
        }

        // POST: api/midc/sync -> Triggers Maharashtra data pull into SQL Server
        [HttpPost("sync")]
        public async Task<IActionResult> SyncMaharashtraPlots()
        {
            int pageNo = 0;
            int totalInserted = 0;

            while (true)
            {
                var scrapedRows = await _scraperService.FetchAndParsePlotsAsync(pageNo);
                if (scrapedRows.Count == 0) break;

                foreach (var item in scrapedRows)
                {
                    bool exists = await _context.MidcPlotRecords.AnyAsync(x =>
                        x.IndustrialArea == item.IndustrialArea &&
                        x.PlotNumber == item.PlotNumber);

                    if (!exists)
                    {
                        _context.MidcPlotRecords.Add(item);
                        totalInserted++;
                    }
                }

                await _context.SaveChangesAsync();
                pageNo++;
                await Task.Delay(500);
            }

            return Ok(new { Message = "Sync complete", NewRecordsAdded = totalInserted });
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
