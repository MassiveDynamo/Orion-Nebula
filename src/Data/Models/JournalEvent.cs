using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Data.Models
{
    [Index(nameof(PayloadHash))]
    public class JournalEvent
    {
        [Key]
        public long Id { get; set; }

        public DateTime? Timestamp { get; set; }

        [MaxLength(200)]
        public string Event { get; set; } = string.Empty;

        public string Payload { get; set; } = string.Empty;

        [MaxLength(64)]
        public string PayloadHash { get; set; } = string.Empty;

        public static JournalEvent FromJson(string json, string eventName)
        {
            return FromUtf8Json(Encoding.UTF8.GetBytes(json), eventName, json);
        }

        public static JournalEvent FromUtf8Json(ReadOnlySpan<byte> utf8Json, string eventName, string json)
        {
            DateTime? timestamp = null;
            var reader = new Utf8JsonReader(utf8Json);
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1 || !IsTimestampProperty(ref reader))
                {
                    continue;
                }

                if (reader.Read()
                    && reader.TokenType == JsonTokenType.String
                    && reader.TryGetDateTime(out var parsedTimestamp))
                {
                    timestamp = parsedTimestamp;
                    break;
                }
            }

            var payloadHash = Convert.ToHexString(SHA256.HashData(utf8Json));
            return new JournalEvent
            {
                Timestamp = timestamp,
                Event = eventName,
                Payload = json,
                PayloadHash = payloadHash
            };
        }

        private static bool IsTimestampProperty(ref Utf8JsonReader reader)
        {
            if (reader.ValueIsEscaped)
            {
                return string.Equals(reader.GetString(), "timestamp", StringComparison.OrdinalIgnoreCase);
            }

            var name = reader.ValueSpan;
            if (name.Length != 9)
            {
                return false;
            }

            ReadOnlySpan<byte> timestamp = "timestamp"u8;
            for (var i = 0; i < name.Length; i++)
            {
                var value = name[i];
                if (value is >= (byte)'A' and <= (byte)'Z')
                {
                    value = (byte)(value + ('a' - 'A'));
                }

                if (value != timestamp[i])
                {
                    return false;
                }
            }

            return true;
        }
    }
}
