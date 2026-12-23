using System.ComponentModel.DataAnnotations;

namespace ShaydreCrm.Api.Models
{
    public class MidcPlotRecords
    {
        [Key]
        public int Id { get; set; }

        [MaxLength(150)]
        public string RegionalOffice { get; set; } = string.Empty;

        [MaxLength(150)]
        public string District { get; set; } = string.Empty;

        [MaxLength(200)]
        public string IndustrialArea { get; set; } = string.Empty;

        [MaxLength(100)]
        public string PlotNumber { get; set; } = string.Empty;

        [MaxLength(50)]
        public string IaCode { get; set; } = string.Empty;

        [MaxLength(100)]
        public string PropertyId { get; set; } = string.Empty;

        [MaxLength(500)]
        public string GisUrl { get; set; } = string.Empty;

        public DateTime LastSyncedAt { get; set; } = DateTime.UtcNow;
        public double? AreaSqm { get; set; }
        public double? RatePerSqm { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }


    }
}
