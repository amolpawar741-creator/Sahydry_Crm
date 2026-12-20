using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;
namespace ShaydreCrm.Api.Controllers;

// Same JSON as an Agent, plus an optional password for the agent's login
public class AgentCreateRequest : Agent
{
    public string? Password { get; set; }          // empty -> a temporary password is generated
}

// Same JSON as an Agent, plus login details (returned once on create)
public class AgentCreateResponse : Agent
{
    public string? Username { get; set; }
    public string? TemporaryPassword { get; set; } // only set when the API generated the password
}

[ApiController, Authorize(Roles = "Admin"), Route("api/agents")]
public class AgentsController(AppDbContext db) : ControllerBase
{
    // A username is "taken" only by a login that belongs to a live agent or to a non-agent user (e.g. Admin).
    // Logins of deleted agents do not block the number: they are renamed out of the way (see ReleaseUsernameAsync).
    private Task<bool> UsernameTaken(string username, int? exceptLoginId = null) =>
        db.LoginNames.AnyAsync(l => l.Username == username
                                    && (exceptLoginId == null || l.Id != exceptLoginId)
                                    && (l.AgentId == null || !l.Agent!.IsDeleted));

    // Frees the username held by logins of deleted agents, so the number can be used again.
    // The old login row is kept (renamed + disabled), so history is not lost. Saves immediately.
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

    // Creates the Agent AND its login (LoginNames row) in one transaction
    [HttpPost]
    public async Task<IActionResult> Create(AgentCreateRequest req)
    {
        var mobile = req.Mobile?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(mobile))
            return BadRequest(new { message = "Name and mobile are required." });

        // only a live login blocks the number; a deleted RO's old login does not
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
            CommissionTerms = req.CommissionTerms
        };

        await using var tx = await db.Database.BeginTransactionAsync();

        await ReleaseUsernameAsync(mobile);                // frees the number if a deleted RO still holds it

        db.Agents.Add(a);
        await db.SaveChangesAsync();                       // gives a.Id (and AgentCode)

        db.LoginNames.Add(new LoginNames
        {
            Username = mobile,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),   // same hashing as AuthController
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

        // keep the login in sync: name, username (= mobile), active flag
        var login = await db.LoginNames.FirstOrDefaultAsync(l => l.AgentId == id);
        if (login != null)
        {
            if (login.Username != mobile)
            {
                if (await UsernameTaken(mobile, login.Id))
                    return Conflict(new { message = "Another login already uses this mobile number." });
                await ReleaseUsernameAsync(mobile);        // a deleted RO's old login may still hold it
                login.Username = mobile;
            }
            login.FullName = a.Name;
            login.IsActive = a.IsActive;
        }

        e.Name = a.Name; e.Mobile = mobile; e.Email = a.Email; e.Address = a.Address; e.Region = a.Region;
        e.JoinDate = a.JoinDate;
        e.CommissionTerms = a.CommissionTerms; e.IsActive = a.IsActive;
        await db.SaveChangesAsync(); return NoContent();
    }

    // Soft-deletes the RO (IsDeleted = true, IsActive = false), disables their login
    // and releases the mobile number (the login username) so the number can be registered again.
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
            // rename the username so the mobile number is free for a new RO (the row is kept for history)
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

    // ---- login management ----

    // Login status of all active (non-deleted) agents in ONE call (used by the Agents page)
    [HttpGet("logins")]
    public async Task<IActionResult> Logins() =>
        Ok(await db.LoginNames.AsNoTracking()
            .Where(l => l.AgentId != null && !l.Agent!.IsDeleted)
            .Select(l => new { agentId = l.AgentId, username = l.Username, isActive = l.IsActive })
            .ToListAsync());

    // Does this agent have a login?
    [HttpGet("{id:int}/login")]
    public async Task<IActionResult> LoginInfo(int id)
    {
        var l = await db.LoginNames.AsNoTracking().FirstOrDefaultAsync(x => x.AgentId == id);
        return Ok(new { hasLogin = l != null, username = l?.Username, isActive = l?.IsActive ?? false });
    }

    // For agents that were created BEFORE this feature (no login yet)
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

        await ReleaseUsernameAsync(a.Mobile);              // a deleted RO's old login may still hold the number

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

    // Admin sets / resets an agent's password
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
    public static async Task<List<AgentPerformanceRow>> Build(AppDbContext db, DateTime? from = null, DateTime? to = null)
    {
        var cust = db.Customers.AsQueryable();
        var fu = db.FollowUps.AsQueryable();
        if (from.HasValue) { cust = cust.Where(c => c.EnquiryDate >= from); fu = fu.Where(f => f.FollowUpDate >= from); }
        if (to.HasValue) { cust = cust.Where(c => c.EnquiryDate <= to); fu = fu.Where(f => f.FollowUpDate <= to); }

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
        var rev = await db.Payments.Join(db.Quotations, p => p.QuotationId, q => q.Id, (p, q) => new { p.Amount, q.CustomerId })
            .Join(db.Customers, x => x.CustomerId, c => c.Id, (x, c) => new { x.Amount, c.AgentId })
            .Where(x => x.AgentId != null).GroupBy(x => x.AgentId!.Value)
            .Select(g => new { Id = g.Key, Sum = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Id);

        var agents = await db.Agents.Where(a => !a.IsDeleted).ToListAsync();
        return agents.Select(a => new AgentPerformanceRow(a.Id, a.AgentCode, a.Name,
            c1.GetValueOrDefault(a.Id)?.Total ?? 0, c1.GetValueOrDefault(a.Id)?.Active ?? 0, c1.GetValueOrDefault(a.Id)?.Done ?? 0,
            f1.GetValueOrDefault(a.Id)?.Calls ?? 0, f1.GetValueOrDefault(a.Id)?.Meet ?? 0, f1.GetValueOrDefault(a.Id)?.Site ?? 0,
            rev.GetValueOrDefault(a.Id)?.Sum ?? 0)).OrderByDescending(r => r.TotalEnquiries).ToList();
    }
}