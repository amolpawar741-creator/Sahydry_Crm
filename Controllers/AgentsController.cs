using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;

namespace ShaydreCrm.Api.Controllers;

public class AgentCreateRequest : Agent
{
    public string? Password { get; set; }
}

public class AgentCreateResponse : Agent
{
    public string? Username { get; set; }
    public string? TemporaryPassword { get; set; }
}

[ApiController, Authorize(Roles = "Admin"), Route("api/agents")]
public class AgentsController(AppDbContext db, IWebHostEnvironment env) : ControllerBase
{
    private Task<bool> UsernameTaken(string username, int? exceptLoginId = null) =>
        db.LoginNames.AnyAsync(l => l.Username == username
                                    && (exceptLoginId == null || l.Id != exceptLoginId)
                                    && (l.AgentId == null || !l.Agent!.IsDeleted));

    private async Task ReleaseUsernameAsync(string username)
    {
        var stale = await db.LoginNames
            .Where(l => l.Username == username && l.AgentId != null && l.Agent!.IsDeleted)
            .ToListAsync();
        if (stale.Count == 0) return;

        foreach (var l in stale)
        {
            l.Username = $"{l.Username}~deleted{l.AgentId}";
            l.IsActive = false;
        }
        await db.SaveChangesAsync();
    }

    [HttpGet]
    public async Task<List<Agent>> List(bool activeOnly = false) =>
        await db.Agents
            .Where(a => !a.IsDeleted && (!activeOnly || a.IsActive))
            .OrderBy(a => a.Name)
            .ToListAsync();

    [HttpGet("{id:int}")]
    public async Task<ActionResult<Agent>> Get(int id) =>
        await db.Agents.FirstOrDefaultAsync(a => a.Id == id && !a.IsDeleted) is { } a ? a : NotFound();

    [HttpPost]
    public async Task<IActionResult> Create(AgentCreateRequest req)
    {
        var mobile = req.Mobile?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(mobile))
            return BadRequest(new { message = "Name and mobile are required." });

        if (await UsernameTaken(mobile))
            return Conflict(new { message = "A login with this mobile number already exists." });

        var generated = string.IsNullOrWhiteSpace(req.Password);
        var password = generated ? GenerateTempPassword() : req.Password!;
        if (password.Length < 6)
            return BadRequest(new { message = "Password must be at least 6 characters." });

        var a = new Agent
        {
            Name = req.Name,
            Mobile = mobile,
            Email = req.Email,
            Address = req.Address,
            Region = req.Region,
            JoinDate = req.JoinDate,
            IsActive = req.IsActive,
            IsDeleted = false,
            CommissionTerms = req.CommissionTerms,
            PhotoUrl = req.PhotoUrl
        };

        await using var tx = await db.Database.BeginTransactionAsync();

        await ReleaseUsernameAsync(mobile);

        db.Agents.Add(a);
        await db.SaveChangesAsync();

        db.LoginNames.Add(new LoginNames
        {
            Username = mobile,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),
            FullName = a.Name,
            Role = "Agent",
            IsActive = a.IsActive,
            AgentId = a.Id
        });
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        var res = new AgentCreateResponse
        {
            Id = a.Id,
            AgentCode = a.AgentCode,
            Name = a.Name,
            Mobile = a.Mobile,
            Email = a.Email,
            Address = a.Address,
            Region = a.Region,
            JoinDate = a.JoinDate,
            IsActive = a.IsActive,
            IsDeleted = a.IsDeleted,
            CommissionTerms = a.CommissionTerms,
            PhotoUrl = a.PhotoUrl,
            Username = mobile,
            TemporaryPassword = generated ? password : null
        };
        return CreatedAtAction(nameof(Get), new { id = a.Id }, res);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, Agent a)
    {
        var e = await db.Agents.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted);
        if (e is null) return NotFound();
        var mobile = a.Mobile?.Trim() ?? e.Mobile;

        var login = await db.LoginNames.FirstOrDefaultAsync(l => l.AgentId == id);
        if (login != null)
        {
            if (login.Username != mobile)
            {
                if (await UsernameTaken(mobile, login.Id))
                    return Conflict(new { message = "Another login already uses this mobile number." });
                await ReleaseUsernameAsync(mobile);
                login.Username = mobile;
            }
            login.FullName = a.Name;
            login.IsActive = a.IsActive;
        }

        e.Name = a.Name;
        e.Mobile = mobile;
        e.Email = a.Email;
        e.Address = a.Address;
        e.Region = a.Region;
        e.JoinDate = a.JoinDate;
        e.CommissionTerms = a.CommissionTerms;
        e.IsActive = a.IsActive;
        if (!string.IsNullOrWhiteSpace(a.PhotoUrl))
            e.PhotoUrl = a.PhotoUrl;

        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("{id:int}/photo")]
    [RequestSizeLimit(5 * 1024 * 1024)]
    public async Task<IActionResult> UploadPhoto(int id, [FromForm] IFormFile? file)
    {
        var agent = await db.Agents.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted);
        if (agent is null) return NotFound(new { message = "RO not found." });

        if (file is null || file.Length == 0)
            return BadRequest(new { message = "No image file received." });

        var allowed = new[] { ".jpg", ".jpeg", ".png", ".webp" };
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) ext = ".jpg";
        if (!allowed.Contains(ext))
            return BadRequest(new { message = "Only JPG, PNG, or WEBP images are allowed." });

        var webRoot = env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        var folder = Path.Combine(webRoot, "uploads", "agents");
        Directory.CreateDirectory(folder);

        if (!string.IsNullOrWhiteSpace(agent.PhotoUrl) && agent.PhotoUrl.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase))
        {
            var oldPath = Path.Combine(webRoot, agent.PhotoUrl.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
            if (System.IO.File.Exists(oldPath))
                System.IO.File.Delete(oldPath);
        }

        var fileName = $"ro_{id}_{DateTime.UtcNow:yyyyMMddHHmmss}{ext}";
        var fullPath = Path.Combine(folder, fileName);

        await using (var stream = new FileStream(fullPath, FileMode.Create))
        {
            await file.CopyToAsync(stream);
        }

        agent.PhotoUrl = $"/uploads/agents/{fileName}";
        await db.SaveChangesAsync();

        return Ok(new { photoUrl = agent.PhotoUrl });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var e = await db.Agents.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted);
        if (e is null) return NotFound();

        e.IsDeleted = true;
        e.IsActive = false;

        var login = await db.LoginNames.FirstOrDefaultAsync(l => l.AgentId == id);
        if (login != null)
        {
            login.IsActive = false;
            if (!login.Username.Contains("~deleted"))
                login.Username = $"{login.Username}~deleted{id}";
        }

        db.AuditLogs.Add(new AuditLog
        {
            UserName = User.Identity?.Name,
            Action = "Delete",
            Entity = "Agent",
            EntityId = id,
            Details = e.Name
        });

        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpGet("logins")]
    public async Task<IActionResult> Logins() =>
        Ok(await db.LoginNames.AsNoTracking()
            .Where(l => l.AgentId != null && !l.Agent!.IsDeleted)
            .Select(l => new { agentId = l.AgentId, username = l.Username, isActive = l.IsActive })
            .ToListAsync());

    [HttpGet("{id:int}/login")]
    public async Task<IActionResult> LoginInfo(int id)
    {
        var l = await db.LoginNames.AsNoTracking().FirstOrDefaultAsync(x => x.AgentId == id);
        return Ok(new { hasLogin = l != null, username = l?.Username, isActive = l?.IsActive ?? false });
    }

    [HttpPost("{id:int}/create-login")]
    public async Task<IActionResult> CreateLogin(int id, [FromBody] PasswordBody? body)
    {
        var a = await db.Agents.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted);
        if (a is null) return NotFound();
        if (await db.LoginNames.AnyAsync(l => l.AgentId == id))
            return Conflict(new { message = "This agent already has a login." });
        if (await UsernameTaken(a.Mobile))
            return Conflict(new { message = "A login with this mobile number already exists." });

        var generated = string.IsNullOrWhiteSpace(body?.Password);
        var password = generated ? GenerateTempPassword() : body!.Password!;
        if (password.Length < 6) return BadRequest(new { message = "Password must be at least 6 characters." });

        await ReleaseUsernameAsync(a.Mobile);

        db.LoginNames.Add(new LoginNames
        {
            Username = a.Mobile,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),
            FullName = a.Name,
            Role = "Agent",
            IsActive = a.IsActive,
            AgentId = a.Id
        });
        await db.SaveChangesAsync();
        return Ok(new { username = a.Mobile, temporaryPassword = generated ? password : null });
    }

    [HttpPost("{id:int}/reset-password")]
    public async Task<IActionResult> ResetPassword(int id, [FromBody] PasswordBody? body)
    {
        var login = await db.LoginNames.FirstOrDefaultAsync(l => l.AgentId == id && !l.Agent!.IsDeleted);
        if (login is null) return NotFound(new { message = "This agent has no login yet." });

        var generated = string.IsNullOrWhiteSpace(body?.Password);
        var password = generated ? GenerateTempPassword() : body!.Password!;
        if (password.Length < 6) return BadRequest(new { message = "Password must be at least 6 characters." });

        login.PasswordHash = BCrypt.Net.BCrypt.HashPassword(password);
        await db.SaveChangesAsync();
        return Ok(new { username = login.Username, temporaryPassword = generated ? password : null });
    }

    [HttpGet("performance")]
    public async Task<List<AgentPerformanceRow>> Performance(DateTime? from, DateTime? to) =>
        await AgentStats.Build(db, from, to);

    private static string GenerateTempPassword()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";
        return new string(Enumerable.Range(0, 8).Select(_ => chars[Random.Shared.Next(chars.Length)]).ToArray());
    }
}

public class PasswordBody { public string? Password { get; set; } }

public static class AgentStats
{
    public static decimal ParseCommissionRate(string? terms)
    {
        if (string.IsNullOrWhiteSpace(terms)) return 0m;
        var match = Regex.Match(terms, @"\d+(\.\d+)?");
        return match.Success && decimal.TryParse(match.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var rate)
            ? rate
            : 0m;
    }

    public static async Task<List<AgentPerformanceRow>> Build(AppDbContext db, DateTime? from = null, DateTime? to = null)
    {
        var cust = db.Customers.Where(c => c.IsActive).AsQueryable();
        var fu = db.FollowUps.AsQueryable();
        var quot = db.Quotations.Where(q => !q.IsDeleted).AsQueryable();

        if (from.HasValue)
        {
            cust = cust.Where(c => c.EnquiryDate >= from);
            fu = fu.Where(f => f.FollowUpDate >= from);
            quot = quot.Where(q => q.QuotationDate >= from);
        }
        if (to.HasValue)
        {
            cust = cust.Where(c => c.EnquiryDate <= to);
            fu = fu.Where(f => f.FollowUpDate <= to);
            quot = quot.Where(q => q.QuotationDate <= to);
        }

        var c1 = await cust.Where(c => c.AgentId != null).GroupBy(c => c.AgentId!.Value).Select(g => new {
            Id = g.Key,
            Total = g.Count(),
            Active = g.Count(c => !c.IsLost && c.Stage < PipelineStage.Completed),
            Done = g.Count(c => !c.IsLost && c.Stage == PipelineStage.Completed)
        }).ToDictionaryAsync(x => x.Id);

        var f1 = await fu.Where(f => f.AgentId != null).GroupBy(f => f.AgentId!.Value).Select(g => new {
            Id = g.Key,
            Calls = g.Count(f => f.Type == FollowUpType.Call || f.Type == FollowUpType.WhatsApp || f.Type == FollowUpType.Email),
            Meet = g.Count(f => f.Type == FollowUpType.Meeting),
            Site = g.Count(f => f.Type == FollowUpType.SiteVisit)
        }).ToDictionaryAsync(x => x.Id);

        // Total Sq.M. from active Quotations for non-lost customers assigned to each RO
        var quotSqm = await quot
            .Join(db.Customers.Where(c => c.IsActive && !c.IsLost && c.AgentId != null),
                  q => q.CustomerId,
                  c => c.Id,
                  (q, c) => new { AgentId = c.AgentId!.Value, q.AreaSqm })
            .GroupBy(x => x.AgentId)
            .Select(g => new { Id = g.Key, TotalSqm = g.Sum(x => x.AreaSqm) })
            .ToDictionaryAsync(x => x.Id);

        // Fallback Sq.M. from Customers without a Quotation yet (if AreaSqm is set on Customer)
        var quotedCustomerIds = db.Quotations.Where(q => !q.IsDeleted).Select(q => q.CustomerId);
        var custFallbackSqm = await cust
            .Where(c => !c.IsLost && c.AgentId != null && c.AreaSqm > 0 && !quotedCustomerIds.Contains(c.Id))
            .GroupBy(c => c.AgentId!.Value)
            .Select(g => new { Id = g.Key, TotalSqm = g.Sum(c => c.AreaSqm) })
            .ToDictionaryAsync(x => x.Id);

        var agents = await db.Agents.Where(a => !a.IsDeleted).ToListAsync();

        return agents.Select(a =>
        {
            var ratePerSqm = ParseCommissionRate(a.CommissionTerms);
            var totalSqm = (quotSqm.GetValueOrDefault(a.Id)?.TotalSqm ?? 0m)
                         + (custFallbackSqm.GetValueOrDefault(a.Id)?.TotalSqm ?? 0m);
            var roRevenue = totalSqm * ratePerSqm;

            return new AgentPerformanceRow(
                a.Id,
                a.AgentCode,
                a.Name,
                c1.GetValueOrDefault(a.Id)?.Total ?? 0,
                c1.GetValueOrDefault(a.Id)?.Active ?? 0,
                c1.GetValueOrDefault(a.Id)?.Done ?? 0,
                f1.GetValueOrDefault(a.Id)?.Calls ?? 0,
                f1.GetValueOrDefault(a.Id)?.Meet ?? 0,
                f1.GetValueOrDefault(a.Id)?.Site ?? 0,
                roRevenue,
                a.PhotoUrl
            );
        })
        .OrderByDescending(r => r.TotalEnquiries)
        .ToList();
    }
}
