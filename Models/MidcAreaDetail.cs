using System.ComponentModel.DataAnnotations.Schema;

namespace ShaydreCrm.Api.Models
{
    [Table("RegionalOffices")]
    public class RegionalOffice
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;
    }

    [Table("MidcAreaDetails")]
    public class MidcAreaDetail
    {
        public int Id { get; set; }
        public int RegionalOfficeId { get; set; }
        public RegionalOffice? RegionalOffice { get; set; }
        public string AreaName { get; set; } = string.Empty;
        public string DistrictName { get; set; } = string.Empty;
        public string IndustryCategory { get; set; } = string.Empty;
        public decimal? TotalHectares { get; set; }
        public string? OverviewText { get; set; }
        public string? WaterInfra { get; set; }
        public string? RoadsInfra { get; set; }
        public string? ConnectivityInfra { get; set; }
        public string? ElectricityInfra { get; set; }
        public string? SupportFacilities { get; set; }
        public string? PdfFileName { get; set; }
        public bool IsActive { get; set; } = true;
    }
}
