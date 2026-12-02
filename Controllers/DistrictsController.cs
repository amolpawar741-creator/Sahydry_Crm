using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;

namespace ShaydreCrm.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")] // <-- Add /[controller] here
    public class DistrictsController : ControllerBase
    {
        private readonly AppDbContext _context;

        public DistrictsController(AppDbContext context)
        {
            _context = context;
        }

        [HttpGet]
        public async Task<IActionResult> GetDistricts()
        {
            var list = await _context.districts
                .Where(d => d.IsActive)
                .OrderBy(d => d.Name)
                .ToListAsync();

            return Ok(list);
        }
    }
}
