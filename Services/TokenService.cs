using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using ShaydreCrm.Api.Models;
namespace ShaydreCrm.Api.Services;

public class TokenService(IConfiguration cfg)
{
    public LoginResponse Create(LoginNames u)
    {
        var expires = DateTime.UtcNow.AddMinutes(cfg.GetValue("Jwt:ExpiryMinutes", 30));
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(cfg["Jwt:Key"]!));

        // normalise casing so User.IsInRole("Agent") always matches
        var role = string.Equals(u.Role, "Agent", StringComparison.OrdinalIgnoreCase) ? "Agent" : u.Role;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, u.Id.ToString()),
            new(ClaimTypes.Name, u.Username),
            new(ClaimTypes.Role, role),
        };
        if (u.AgentId.HasValue)
            claims.Add(new Claim("agentId", u.AgentId.Value.ToString()));   // used to scope an agent's data

        var token = new JwtSecurityToken(cfg["Jwt:Issuer"], cfg["Jwt:Audience"], claims,
            expires: expires, signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new LoginResponse(new JwtSecurityTokenHandler().WriteToken(token), u.FullName, expires);
    }
}