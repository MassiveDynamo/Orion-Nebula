using System.ComponentModel.DataAnnotations;

namespace Data.Models
{
    public class ImportedJournalFile
    {
        [Key]
        [MaxLength(450)]
        public string Path { get; set; } = string.Empty;

        public long FileLength { get; set; }

        public DateTime LastWriteTimeUtc { get; set; }

        public DateTime ImportedAtUtc { get; set; }
    }
}
