using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;

namespace ShaydreCrm.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class IndustryAreasController : ControllerBase
    {
        private readonly AppDbContext _context;

        public IndustryAreasController(AppDbContext context)
        {
            _context = context;
        }

        [HttpGet]
        public async Task<IActionResult> GetIndustryAreas([FromQuery] string? districtName = null)
        {
            var query = _context.IndustryAreas.Where(a => a.IsActive);

            if (!string.IsNullOrWhiteSpace(districtName))
            {
                var districtId = await _context.districts
                    .Where(d => d.Name == districtName)
                    .Select(d => d.Id)
                    .FirstOrDefaultAsync();

                if (districtId == 0)
                    return Ok(Array.Empty<object>());

                query = query.Where(a => a.DistrictId == districtId);
            }

            var list = await query.OrderBy(a => a.Name).ToListAsync();
            return Ok(list);
        }
    }
}
