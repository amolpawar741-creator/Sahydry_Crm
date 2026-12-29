namespace ShaydreCrm.Api.Models;

public class WebsiteLead
{
    public int Id { get; set; }
    public string? ExternalQueryId { get; set; } // Stores IndiaMART UNIQUE_QUERY_ID or TradeIndia lead_id
    public string FullName { get; set; } = "";
    public string Mobile { get; set; } = "";
    public string? Email { get; set; }
    public string? CompanyName { get; set; }
    public string? PreferredMidc { get; set; }
    public string? RequirementNote { get; set; }
    public string Source { get; set; } = "Website"; // Website, IndiaMART, TradeIndia
    public bool IsConverted { get; set; } = false;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
