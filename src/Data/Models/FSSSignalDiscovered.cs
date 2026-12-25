using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace Data.Models
{
    [Index(nameof(SystemAddress))]
    public class FSSSignalDiscovered
    {
        [Key]
        public long Id { get; set; }

        public DateTime Timestamp { get; set; }

        [MaxLength(200)]
        public string Event { get; set; } = string.Empty;

        public long? SystemAddress { get; set; }

        [MaxLength(200)]
        public string? SignalName { get; set; }

        [MaxLength(200)]
        public string? SignalName_Localised { get; set; }

        [MaxLength(100)]
        public string? SignalType { get; set; }
    }
}
