using System.ComponentModel.DataAnnotations.Schema;

namespace ShaydreCrm.Api.Models
{
    [Table("IndustryAreas")]
    public class IndustryArea
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int DistrictId { get; set; }
        public bool IsActive { get; set; } = true;
    }
}
