using System.ComponentModel.DataAnnotations;

namespace ShaydreCrm.Api.Models
{
    public class MouLink
    {
        public int Id { get; set; }
        [MaxLength(12)] public string Code { get; set; } = "";
        public int CustomerId { get; set; }
        public int? QuotationId { get; set; }
        public DateTime ExpiresAt { get; set; }
        public int DownloadCount { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
