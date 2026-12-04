using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;

namespace ShaydreCrm.Api.Controllers
{
    // Routes:
    //   GET    api/IndustryAreas?districtName=
    //   GET    api/IndustryAreas/{id}
    //   POST   api/IndustryAreas
    //   PUT    api/IndustryAreas/{id}
    //   DELETE api/IndustryAreas/{id}   (soft delete -> IsActive = false)
    //   GET    api/IndustryAreas/districts   (active districts for dropdown)
    [ApiController, Authorize]
    [Route("api/[controller]")]
    public class IndustryAreasController(AppDbContext context) : ControllerBase
    {
        [HttpGet]
        public async Task<IActionResult> GetIndustryAreas([FromQuery] string? districtName = null)
        {
            var query = context.IndustryAreas.AsNoTracking().Where(a => a.IsActive);

            if (!string.IsNullOrWhiteSpace(districtName))
            {
                var name = districtName.Trim().ToLower();
                var districtId = await context.districts
                    .Where(d => d.Name.ToLower() == name)
                    .Select(d => d.Id)
                    .FirstOrDefaultAsync();

                if (districtId == 0)
                    return Ok(Array.Empty<object>());

                query = query.Where(a => a.DistrictId == districtId);
            }

            return Ok(await query.OrderBy(a => a.Name).ToListAsync());
        }

        [HttpGet("districts")]
        public async Task<IActionResult> GetDistricts() =>
            Ok(await context.districts.AsNoTracking().Where(d => d.IsActive).OrderBy(d => d.Name).ToListAsync());

        [HttpGet("{id:int}")]
        public async Task<IActionResult> Get(int id)
        {
            var a = await context.IndustryAreas.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            return a is null ? NotFound() : Ok(a);
        }

        [HttpPost]
        public async Task<IActionResult> Create(IndustryArea a)
        {
            a.Id = 0;
            a.Name = a.Name?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(a.Name))
                return BadRequest(new { message = "Name is required." });

            if (await context.IndustryAreas.AnyAsync(x => x.DistrictId == a.DistrictId && x.Name.ToLower() == a.Name.ToLower()))
                return Conflict(new { message = "Industry area already exists in this district." });

            a.IsActive = true;
            context.IndustryAreas.Add(a);
            await context.SaveChangesAsync();
            return CreatedAtAction(nameof(Get), new { id = a.Id }, a);
        }

        [HttpPut("{id:int}")]
        public async Task<IActionResult> Update(int id, IndustryArea a)
        {
            var e = await context.IndustryAreas.FindAsync(id);
            if (e is null) return NotFound();

            e.Name = a.Name?.Trim() ?? e.Name;
            e.DistrictId = a.DistrictId;
            e.IsActive = a.IsActive;
            await context.SaveChangesAsync();
            return NoContent();
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Delete(int id)
        {
            var e = await context.IndustryAreas.FindAsync(id);
            if (e is null) return NotFound();
            e.IsActive = false;
            await context.SaveChangesAsync();
            return NoContent();
        }
    }
}