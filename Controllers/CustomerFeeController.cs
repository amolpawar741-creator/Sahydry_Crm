using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;

namespace ShaydreCrm.Api.Controllers;

public record FeeStage(string Milestone, decimal Percent);
public record FeeScheduleDto(decimal AreaSqm, decimal MidcRate, decimal ConsultancyRate, string? PaymentSchedule);
public record ManualPlotDto(string? District, string IndustrialArea, string PlotNumber, decimal AreaSqm, decimal RatePerSqm);

[ApiController, Authorize]
public class CustomerFeeController(AppDbContext db) : ControllerBase
{
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    // an agent only sees their own customers
    private Task<Customer?> FindCustomerAsync(int id)
    {
        var isAgent = User.IsInRole("Agent");
        var agentId = int.TryParse(User.FindFirst("agentId")?.Value, out var a) ? a : -1;
        return db.Customers.FirstOrDefaultAsync(c => c.Id == id && (!isAgent || c.AgentId == agentId));
    }

    [HttpGet("api/customers/{id:int}/fee-schedule")]
    public async Task<IActionResult> Get(int id)
    {
        var c = await FindCustomerAsync(id);
        if (c is null) return NotFound();
        return Ok(new { c.AreaSqm, c.MidcRate, c.ConsultancyRate, c.PaymentSchedule });
    }

    [HttpPut("api/customers/{id:int}/fee-schedule")]
    public async Task<IActionResult> Save(int id, FeeScheduleDto d)
    {
        var c = await FindCustomerAsync(id);
        if (c is null) return NotFound();
        if (d.AreaSqm < 0 || d.MidcRate < 0 || d.ConsultancyRate < 0)
            return BadRequest(new { message = "Area and rates cannot be negative." });

        List<FeeStage>? rows;
        try { rows = JsonSerializer.Deserialize<List<FeeStage>>(d.PaymentSchedule ?? "[]", Json); }
        catch (JsonException) { rows = null; }
        if (rows is null || rows.Count == 0 || rows.Any(r => string.IsNullOrWhiteSpace(r.Milestone) || r.Percent < 0)
            || Math.Abs(rows.Sum(r => r.Percent) - 100m) > 0.01m)
            return BadRequest(new { message = "The payment schedule must have named stages adding up to 100%." });

        c.AreaSqm = d.AreaSqm;
        c.MidcRate = d.MidcRate;
        c.ConsultancyRate = d.ConsultancyRate;
        c.PlotValue = d.AreaSqm * d.MidcRate;
        c.ConsultancyFee = d.AreaSqm * d.ConsultancyRate;
        c.PaymentSchedule = JsonSerializer.Serialize(rows);
        await db.SaveChangesAsync();
        return Ok();
    }

    // plot typed by hand: saved in MidcPlotRecords so quotation and MOU work as usual
    [HttpPost("api/plot-options/manual-plot")]
    public async Task<IActionResult> AddPlot(ManualPlotDto d)
    {
        var area = d.IndustrialArea?.Trim();
        var number = d.PlotNumber?.Trim();
        if (string.IsNullOrEmpty(area) || string.IsNullOrEmpty(number))
            return BadRequest(new { message = "Industrial area and plot number are required." });

        var rec = await db.MidcPlotRecords.FirstOrDefaultAsync(r => r.IndustrialArea == area && r.PlotNumber == number);
        if (rec is null)
        {
            // copy office and area code from another plot of the same area
            var sibling = await db.MidcPlotRecords.AsNoTracking().FirstOrDefaultAsync(r => r.IndustrialArea == area);
            if (sibling is null) return BadRequest(new { message = "Unknown industrial area." });

            rec = new MidcPlotRecords
            {
                RegionalOffice = sibling.RegionalOffice,
                District = sibling.District,
                IndustrialArea = area,
                IaCode = sibling.IaCode,
                PlotNumber = number,
                PropertyId = "M" + Guid.NewGuid().ToString("N")[..14],   // marks a manual entry
                GisUrl = "",
                LastSyncedAt = DateTime.UtcNow,
                AreaSqm = d.AreaSqm > 0 ? (double)d.AreaSqm : null,
                RatePerSqm = (double)d.RatePerSqm
            };
            db.MidcPlotRecords.Add(rec);
            await db.SaveChangesAsync();
        }
        return Ok(new { rec.Id, rec.PlotNumber, rec.AreaSqm, rec.RatePerSqm });
    }
}