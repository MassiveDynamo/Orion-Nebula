using Data;
using Data.Models;
using Microsoft.EntityFrameworkCore;
using Serilog;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Voyager
{
    public class ReportGenerator
    {
        public static int CountBeltClusters(string? bodiesJson)
        {
            if (string.IsNullOrWhiteSpace(bodiesJson))
            {
                return 0;
            }

            try
            {
                using var document = JsonDocument.Parse(bodiesJson);
                return CountBeltClusters(document.RootElement);
            }
            catch (JsonException)
            {
                return 0;
            }
        }

        private static int CountBeltClusters(JsonElement root)
        {
            if (root.ValueKind == JsonValueKind.Array)
            {
                var count = 0;
                foreach (var item in root.EnumerateArray())
                {
                    if (IsBeltClusterBody(item))
                    {
                        count++;
                    }
                }

                return count;
            }

            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var propertyName in new[] { "Bodies", "bodies" })
                {
                    if (root.TryGetProperty(propertyName, out var bodies))
                    {
                        return CountBeltClusters(bodies);
                    }
                }
            }

            return 0;
        }

        private static bool IsBeltClusterBody(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var propertyName in new[] { "bodyType", "BodyType", "type", "Type" })
            {
                if (item.TryGetProperty(propertyName, out var value))
                {
                    var bodyType = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
                    if (string.Equals(bodyType, "BeltCluster", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(bodyType, "belt", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public static int CountAsteroidClusterExits(IQueryable<SupercruiseExit> exits)
        {
            return exits.Count(exit => exit.BodyType == "AsteroidCluster");
        }

        public static int CountNotableStellarPhenomenaSystems(IQueryable<FSSSignalDiscovered> signals)
        {
            return signals
                .Where(signal => signal.SignalName == "$Fixed_Event_Life_Cloud;"
                    || signal.SignalName_Localised != null
                        && signal.SignalName_Localised.ToLower() == "notable stellar phenomena")
                .Where(signal => signal.SystemAddress.HasValue)
                .Select(signal => signal.SystemAddress)
                .Distinct()
                .Count();
        }

        public static string BuildNotableStellarPhenomenaRows(
            IQueryable<FSSSignalDiscovered> signals,
            IQueryable<FSDJump> jumps,
            IQueryable<EDSystemName> orionSystems)
        {
            var signalAddresses = signals
                .Where(signal => signal.SignalName == "$Fixed_Event_Life_Cloud;"
                    || signal.SignalName_Localised != null
                        && signal.SignalName_Localised.ToLower() == "notable stellar phenomena")
                .Where(signal => signal.SystemAddress.HasValue)
                .Select(signal => signal.SystemAddress!.Value)
                .Distinct();

            var systems = jumps
                .Where(jump => jump.SystemAddress.HasValue
                    && signalAddresses.Contains(jump.SystemAddress.Value)
                    && orionSystems.Any(system => system.Name == jump.StarSystem))
                .Select(jump => new { jump.StarSystem, jump.SystemAddress })
                .ToList()
                .GroupBy(jump => jump.SystemAddress)
                .Select(group => group.First())
                .OrderBy(system => system.StarSystem, StringComparer.OrdinalIgnoreCase);

            return string.Join("", systems.Select(system =>
            {
                var name = WebUtility.HtmlEncode(system.StarSystem);
                var systemId = system.SystemAddress!.Value;
                return $"<tr><td><a href=\"https://www.spansh.co.uk/system/{systemId}\">{name}</a></td></tr>";
            }));
        }

        /// <summary>
        /// Creates a report based on the EDSystemName (Orion Nebula systems) and the FSDJump data in the OrionDbContext. The report is saved to the specified data folder.
        /// </summary>
        /// <param name="dbContext"></param>
        /// <param name="dataFolder"></param>
        internal static void GenerateReport(ILogger logger, OrionDbContext dbContext, string dataFolder)
        {
            var orionSystemCount = dbContext.StarSystem.Count();
            logger.Information("Found {Count} Orion Nebula systems in the database.", orionSystemCount);

            // Select the FSDJump records that match the Orion Nebula systems using a join
            var query = dbContext.FSDJump
                .Where(jump => dbContext.EDSystemName.Any(system => system.Name == jump.StarSystem))
                .GroupBy(jump => jump.StarSystem)
                .Select(group => new
                {
                    StarSystem = group.Key,
                    JumpCount = group.Count(),
                    LatestDate = group.Max(jump => jump.Timestamp),
                    EarliestDate = group.Min(jump => jump.Timestamp)
                })
                .ToList();

            logger.Information("Found {Count} FSD jumps for Orion Nebula systems.", query.Sum(x => x.JumpCount));
            var results = query.ToList();

            var latestFssScans = dbContext.FSSAllBodiesFound
                .Where(scan => dbContext.EDSystemName.Any(system => system.Name == scan.SystemName))
                .GroupBy(scan => scan.SystemName)
                .Select(group => group.OrderByDescending(scan => scan.Timestamp).First())
                .ToList();

            var asteroidClusterExits = dbContext.SupercruiseExit.Where(exit =>
                dbContext.EDSystemName.Any(system => system.Name == exit.StarSystem));
            var totalAsteroidClusterExits = CountAsteroidClusterExits(asteroidClusterExits);
            var notablePhenomenaSignals = dbContext.FSSSignalDiscovered.Where(signal =>
                dbContext.FSDJump.Any(jump => jump.SystemAddress == signal.SystemAddress
                    && dbContext.EDSystemName.Any(system => system.Name == jump.StarSystem)));
            var totalNotableStellarPhenomena = CountNotableStellarPhenomenaSystems(notablePhenomenaSignals);
            var notableStellarPhenomenaRows = BuildNotableStellarPhenomenaRows(
                dbContext.FSSSignalDiscovered,
                dbContext.FSDJump,
                dbContext.EDSystemName);

            // compute overall stats
            var totalSystems = orionSystemCount;
            var totalBeltClusters = latestFssScans.Sum(scan => CountBeltClusters(scan.Bodies));
            var visitedSystems = results.Count;
            var totalJumps = results.Sum(r => r.JumpCount);
            var earliestJump = results.Count > 0 ? results.Min(r => r.EarliestDate) : (DateTime?)null;
            var latestJump = results.Count > 0 ? results.Max(r => r.LatestDate) : (DateTime?)null;
            var percentComplete = totalSystems > 0 ? (double)visitedSystems / totalSystems * 100.0 : 0.0;
            var oldestJump = results.OrderBy(r => r.EarliestDate).Take(5).Select(r => $"<tr><td>{r.StarSystem}</td><td>{r.JumpCount}</td><td>{r.EarliestDate:yyyy-MM-dd HH:mm:ss}</td><td>{r.LatestDate:yyyy-MM-dd HH:mm:ss}</td></tr>");

            // Load the template and replace the placeholders with the actual values from the query results.
            var sb = new StringBuilder();
            sb.Append(File.ReadAllText("Template.html"));
            sb.Replace("{{TOTAL_SYSTEMS}}", totalSystems.ToString());
            sb.Replace("{{TOTAL_BELT_CLUSTERS}}", totalBeltClusters.ToString());
            sb.Replace("{{TOTAL_ASTEROID_CLUSTER_EXITS}}", totalAsteroidClusterExits.ToString());
            sb.Replace("{{TOTAL_NOTABLE_STELLAR_PHENOMENA}}", totalNotableStellarPhenomena.ToString());
            sb.Replace("{{VISITED_SYSTEMS}}", visitedSystems.ToString());
            sb.Replace("{{TOTAL_JUMPS}}", totalJumps.ToString());
            sb.Replace("{{EARLIEST_JUMP}}", earliestJump?.ToString("yyyy-MM-dd HH:mm:ss") ?? "");
            sb.Replace("{{LATEST_JUMP}}", latestJump?.ToString("yyyy-MM-dd HH:mm:ss") ?? "");
            sb.Replace("{{PERCENT_COMPLETE}}", percentComplete.ToString("F2") + "%");
            sb.Replace("{{PERCENT_VALUE}}", percentComplete.ToString("F2"));
            sb.Replace("{{SYSTEM_ROWS}}", string.Join("", oldestJump));
            sb.Replace("{{GENERATED_AT}}", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));

            // write file
            var outPath = Path.Combine(dataFolder, "index.html");
            File.WriteAllText(outPath, sb.ToString(), Encoding.UTF8);
            logger.Information("Wrote report to {ReportPath}", outPath);

            var nspReport = new StringBuilder(File.ReadAllText("NspTemplate.html"));
            nspReport.Replace("{{NSP_SYSTEM_ROWS}}", notableStellarPhenomenaRows);
            nspReport.Replace("{{GENERATED_AT}}", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));
            var nspOutPath = Path.Combine(dataFolder, "nsp.html");
            File.WriteAllText(nspOutPath, nspReport.ToString(), Encoding.UTF8);
            logger.Information("Wrote NSP report to {ReportPath}", nspOutPath);
        }
    }
}
