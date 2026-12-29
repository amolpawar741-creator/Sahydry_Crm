using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;

namespace ShaydreCrm.Api.Controllers;

public class AgentProfileUpdateRequest
{
    public string Name { get; set; } = "";
    public string Mobile { get; set; } = "";
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? PhotoUrl { get; set; }
    public string? NewPassword { get; set; }
}

[ApiController, Authorize, Route("api/agent-profile")]
public class AgentProfileController(AppDbContext db, IWebHostEnvironment env) : ControllerBase
{
    private int MyAgentId
    {
        get
        {
            var claim = User.Claims.FirstOrDefault(c =>
                string.Equals(c.Type, "agentId", StringComparison.OrdinalIgnoreCase));
            return int.TryParse(claim?.Value, out var id) ? id : -1;
        }
    }

    [HttpGet]
    public async Task<IActionResult> GetMyProfile()
    {
        if (!User.IsInRole("Agent") || MyAgentId <= 0)
            return Forbid();

        var a = await db.Agents.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == MyAgentId && !x.IsDeleted && x.IsActive);
        if (a is null)
            return NotFound(new { message = $"Agent profile not found for ID {MyAgentId}." });

        return Ok(new
        {
            a.Id,
            a.AgentCode,
            a.Name,
            a.Mobile,
            a.Email,
            a.Address,
            a.Region,
            a.JoinDate,
            a.PhotoUrl
        });
    }

    [HttpPut]
    public async Task<IActionResult> UpdateMyProfile(AgentProfileUpdateRequest req)
    {
        if (!User.IsInRole("Agent") || MyAgentId <= 0)
            return Forbid();

        try
        {
            var a = await db.Agents.FirstOrDefaultAsync(x => x.Id == MyAgentId && !x.IsDeleted && x.IsActive);
            if (a is null)
                return NotFound(new { message = "Agent profile not found." });

            var name = req.Name?.Trim() ?? "";
            var mobile = req.Mobile?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(mobile))
                return BadRequest(new { message = "Name and mobile number are required." });

            var login = await db.LoginNames.FirstOrDefaultAsync(l => l.AgentId == a.Id);
            if (login != null)
            {
                if (login.Username != mobile)
                {
                    if (await db.LoginNames.AnyAsync(l => l.Id != login.Id && l.Username == mobile && (l.AgentId == null || !l.Agent!.IsDeleted)))
                        return Conflict(new { message = "Another login already uses this mobile number." });
                    login.Username = mobile;
                }

                if (!string.IsNullOrWhiteSpace(req.NewPassword))
                {
                    if (req.NewPassword.Length < 6)
                        return BadRequest(new { message = "Password must be at least 6 characters." });
                    login.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);
                }

                login.FullName = name;
            }

            // If a new base64 photo was picked, save it to wwwroot/uploads/agents/ so DB stays small
            string? finalPhotoUrl = req.PhotoUrl;
            if (!string.IsNullOrWhiteSpace(req.PhotoUrl) && req.PhotoUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var commaIdx = req.PhotoUrl.IndexOf(',');
                if (commaIdx > 0)
                {
                    var base64Data = req.PhotoUrl[(commaIdx + 1)..];
                    var bytes = Convert.FromBase64String(base64Data);

                    var webRoot = env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
                    var folder = Path.Combine(webRoot, "uploads", "agents");
                    Directory.CreateDirectory(folder);

                    if (!string.IsNullOrWhiteSpace(a.PhotoUrl) && a.PhotoUrl.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase))
                    {
                        var oldPath = Path.Combine(webRoot, a.PhotoUrl.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                        if (System.IO.File.Exists(oldPath))
                            System.IO.File.Delete(oldPath);
                    }

                    var fileName = $"ro_{a.Id}_{DateTime.UtcNow:yyyyMMddHHmmss}.jpg";
                    await System.IO.File.WriteAllBytesAsync(Path.Combine(folder, fileName), bytes);
                    finalPhotoUrl = $"/uploads/agents/{fileName}";
                }
            }
            else if (string.IsNullOrWhiteSpace(req.PhotoUrl))
            {
                finalPhotoUrl = null;
            }

            a.Name = name;
            a.Mobile = mobile;
            a.Email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim();
            a.Address = string.IsNullOrWhiteSpace(req.Address) ? null : req.Address.Trim();
            a.PhotoUrl = finalPhotoUrl;

            db.AuditLogs.Add(new AuditLog
            {
                UserName = User.Identity?.Name,
                Action = "Update",
                Entity = "AgentProfile",
                EntityId = a.Id,
                Details = a.Name
            });

            await db.SaveChangesAsync();

            return Ok(new
            {
                a.Id,
                a.AgentCode,
                a.Name,
                a.Mobile,
                a.Email,
                a.Address,
                a.Region,
                a.JoinDate,
                a.PhotoUrl
            });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { message = ex.InnerException?.Message ?? ex.Message });
        }
    }
}
