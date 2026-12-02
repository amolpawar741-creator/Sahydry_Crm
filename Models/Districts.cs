using System.ComponentModel.DataAnnotations.Schema;

namespace ShaydreCrm.Api.Models
{
    [Table("Districts")]
    public class Districts
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string StateName { get; set; } = "Maharashtra";
        public bool IsActive { get; set; } = true;
    }
}
