using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;
using ShaydreCrm.Api.Services;
namespace ShaydreCrm.Api.Controllers;

[ApiController, Route("api/auth")]
public class AuthController(AppDbContext db, TokenService tokens) : ControllerBase
{
    private static bool IsAgent(LoginNames u) => string.Equals(u.Role, "Agent", StringComparison.OrdinalIgnoreCase);

    // ---------- Admin tab ----------
    [HttpPost("login"), AllowAnonymous]
    public async Task<IActionResult> Login(LoginRequest r)
    {
        var u = await db.LoginNames.FirstOrDefaultAsync(x => x.Username == r.Username && x.IsActive);
        if (u is null || !BCrypt.Net.BCrypt.Verify(r.Password, u.PasswordHash))
            return Unauthorized(new { message = "Invalid username or password" });

        // role check: agents must use the Agent tab
        if (IsAgent(u))
            return StatusCode(403, new { message = "This is an agent account. Please use the Agent tab to sign in." });

        db.AuditLogs.Add(new AuditLog { UserName = u.Username, Action = "Login" });
        await db.SaveChangesAsync();
        return Ok(BuildResponse(u));
    }

    // ---------- Agent tab ----------
    [HttpPost("agent-login"), AllowAnonymous]
    public async Task<IActionResult> AgentLogin(LoginRequest r)
    {
        var key = (r.Username ?? "").Trim();

        // agent can sign in with Agent code or mobile number
        var agent = await db.Agents.AsNoTracking()
            .FirstOrDefaultAsync(a => a.IsActive && (a.AgentCode == key || a.Mobile == key));

        var u = agent is null ? null
            : await db.LoginNames.FirstOrDefaultAsync(x => x.AgentId == agent.Id && x.IsActive);

        if (u is null || !IsAgent(u) || !BCrypt.Net.BCrypt.Verify(r.Password, u.PasswordHash))
            return Unauthorized(new { message = "Invalid agent code / mobile or password" });

        db.AuditLogs.Add(new AuditLog { UserName = u.Username, Action = "AgentLogin", Entity = "Agent", EntityId = agent!.Id });
        await db.SaveChangesAsync();
        return Ok(BuildResponse(u));
    }

    // Adds role + agentId next to the token so Angular knows who signed in.
    // ASSUMES tokens.Create(u) returns an object with Token, FullName, ExpiresAt (as the Angular side reads them).
    private object BuildResponse(LoginNames u)
    {
        var t = tokens.Create(u);
        return new
        {
            token = t.Token,
            fullName = t.FullName,
            expiresAt = t.ExpiresAt,
            role = IsAgent(u) ? "Agent" : "Admin",
            agentId = u.AgentId
        };
    }
}