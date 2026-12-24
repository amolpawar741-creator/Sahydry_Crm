using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;

namespace ShaydreCrm.Api.Controllers
{
    [ApiController]
    [Route("api/midc-explorer")]
    [AllowAnonymous] // Public pre-login page
    public class MidcExplorerController : ControllerBase
    {
        private readonly AppDbContext _db;

        public MidcExplorerController(AppDbContext db)
        {
            _db = db;
        }

        // GET: api/midc-explorer/regional-offices
        [HttpGet("regional-offices")]
        public async Task<IActionResult> GetRegionalOffices()
        {
            var offices = await _db.RegionalOffices
                .Where(r => r.IsActive)
                .OrderBy(r => r.Name)
                .Select(r => new { r.Id, r.Name })
                .ToListAsync();

            return Ok(offices);
        }

        // GET: api/midc-explorer/areas?regionalOfficeId=1
        [HttpGet("areas")]
        public async Task<IActionResult> GetAreasByOffice([FromQuery] int regionalOfficeId)
        {
            var areas = await _db.MidcAreaDetails
                .Where(a => a.IsActive && a.RegionalOfficeId == regionalOfficeId)
                .OrderBy(a => a.AreaName)
                .Select(a => new { a.Id, a.AreaName, a.DistrictName })
                .ToListAsync();

            return Ok(areas);
        }

        // GET: api/midc-explorer/details/2
        [HttpGet("details/{id:int}")]
        public async Task<IActionResult> GetAreaDetails(int id)
        {
            var area = await _db.MidcAreaDetails
                .Include(a => a.RegionalOffice)
                .Where(a => a.IsActive && a.Id == id)
                .Select(a => new
                {
                    a.Id,
                    RegionalOfficeName = a.RegionalOffice != null ? a.RegionalOffice.Name : "",
                    a.AreaName,
                    a.DistrictName,
                    a.IndustryCategory,
                    a.TotalHectares,
                    a.OverviewText,
                    a.WaterInfra,
                    a.RoadsInfra,
                    a.ConnectivityInfra,
                    a.ElectricityInfra,
                    a.SupportFacilities,
                    a.PdfFileName
                })
                .FirstOrDefaultAsync();

            if (area == null)
                return NotFound(new { message = "Industrial area not found." });

            return Ok(area);
        }
    }
}
