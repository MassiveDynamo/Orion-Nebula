using Data;
using Data.Journal;
using Data.Models;
using Microsoft.EntityFrameworkCore;
using Serilog;
using System.Diagnostics;

namespace EDLogs
{
    public class Importer
    {
        private readonly string _logPath;
        private AppSettings.Settings _appSettings;
        private readonly ILogger _logger;
        private readonly OrionDbContext _dbContext;
        private readonly JournalBulkStore _bulkStore;

        public Importer(ILogger logger, AppSettings.Settings appSettings, OrionDbContext dbContext, JournalBulkStore bulkStore, string? logPath = null)
        {
            _logPath = logPath ?? Environment.GetEnvironmentVariable("USERPROFILE") + @"\Saved Games\Frontier Developments\Elite Dangerous";
            _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            _bulkStore = bulkStore ?? throw new ArgumentNullException(nameof(bulkStore));
        }

        public void ImportOrionNebulaSystems()
        {
            var sw = Stopwatch.StartNew();
            try
            {
                // Get the solution root folder
                var solutionRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
                var nebulaDirectory = Path.Combine(solutionRoot, "Data", "Spansh");
                var systems = GetOrionNebulaSystems(nebulaDirectory);

                // 1) get existing names from DB (no tracking)
                var existingNames = new HashSet<string>(
                    _dbContext.EDSystemName
                        .AsNoTracking()
                        .Select(e => e.Name)
                        .ToList(),
                    StringComparer.OrdinalIgnoreCase // adjust comparer to DB collation if needed
                );

                _logger.Information("Found {ExistingCount} existing Orion Nebula systems in the database.", existingNames.Count);

                // 2) also exclude entities already tracked in this DbContext (if DbContext is long-lived)
                var trackedNames = new HashSet<string>(
                    _dbContext.ChangeTracker
                        .Entries<EDSystemName>()
                        .Select(e => e.Entity.Name),
                    StringComparer.OrdinalIgnoreCase
                );

                // 3) dedupe input and filter
                var newSystems = systems
                    .GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .Where(s => !existingNames.Contains(s.Name) && !trackedNames.Contains(s.Name))
                    .ToArray();

                // 4) add only missing systems
                if (newSystems.Length > 0)
                {
                    _dbContext.EDSystemName.AddRange(newSystems);
                    _dbContext.SaveChanges();
                }

                _logger.Information("Imported {SystemCount} Orion Nebula systems.", newSystems.Length);
            }
            catch (Exception ex)
            {
                _logger.Error("Error importing Orion Nebula systems: {ErrorMessage}", ex.Message);
            }
            finally
            {
                sw.Stop();
                _logger.Information("Orion Nebula import process completed in {ElapsedTime} ms.", sw.ElapsedMilliseconds);
            }
        }

        public List<StarSystem> ImportSystems(string systemsToImport)
        {
            var sw = Stopwatch.StartNew();
            _logger.Information("Import Orion Nebula systems from the .csv file {OrionNebulaImportFile}", systemsToImport);
            if(!File.Exists(systemsToImport))
            {
                _logger.Error("Orion Nebula import file does not exist: {OrionNebulaImportFile}. Please check the file path.", systemsToImport);
                return new List<StarSystem>();
            }

            // Get row count from the StarSystem table to avoid re-importing existing systems
            var existingSystemCount = _dbContext.StarSystem.Count();
            if(existingSystemCount > 0)
            {
                _logger.Information("StarSystem table already contains {ExistingSystemCount} systems. Skipping import.", existingSystemCount);
                return new List<StarSystem>();
            }

            var systems = new List<StarSystem>();
            var lines = File.ReadAllLines(systemsToImport);
            for (int i = 1; i < lines.Length; i++)
            {
                var columns = lines[i].Split(';');
                if (columns.Length >= 7)
                {
                    var id = columns[0].Trim();
                    var systemName = columns[1].Trim();
                    systemName = systemName.Trim('"'); // Remove quotes if present  
                    var parsedX = double.TryParse(columns[2], out double x);
                    var parsedY = double.TryParse(columns[3], out double y);
                    var parsedZ = double.TryParse(columns[4], out double z);
                    var parsedPopulation = int.TryParse(columns[5], out int population);
                    var parsedBodyCount = int.TryParse(columns[6], out int bodyCount);
                    var parsedDate = DateTime.TryParse(columns[7], out DateTime date);
                    systems.Add(new StarSystem
                    {
                        Id = long.TryParse(id, out long parsedId) ? parsedId : 0,
                        Name = systemName,
                        X = x,
                        Y = y,
                        Z = z,
                        Population = population,
                        BodyCount = bodyCount,
                        Date = date

                    });
                }
            }

            _dbContext.StarSystem.AddRange(systems);
            _dbContext.SaveChanges();

            sw.Stop();
            _logger.Information("Orion Nebula import process completed in {ElapsedTime} ms.", sw.ElapsedMilliseconds);
            return systems;
        }

        private EDSystemName[] GetOrionNebulaSystems(string nebulaDirectory)
        {
            _logger.Information("Import Orion Nebula systems from the .csv files in the Spansh directory");
            if(!Directory.Exists(nebulaDirectory))
            {
                _logger.Error("Spansh directory does not exist: {NebulaDirectory}. Please check the directory path.", nebulaDirectory);
                return Array.Empty<EDSystemName>();
            }

            var systems = new List<EDSystemName>();
            var csvFiles = Directory.GetFiles(nebulaDirectory, "*.csv", SearchOption.AllDirectories);
            foreach (var csvFile in csvFiles)
            {
                // First line of the csv file is the header, so skip it
                var lines = File.ReadAllLines(csvFile);
                for (int i = 1; i < lines.Length; i++)
                {
                    var columns = lines[i].Split(',');
                    if (columns.Length >= 2)
                    {
                        var systemName = columns[0].Trim();
                        systemName = systemName.Trim('"'); // Remove quotes if present  
                        systems.Add(new EDSystemName
                        {
                            Name = systemName
                        });
                    }
                }
            }

            return systems.ToArray();
        }

        public async Task ImportLogsAsync()
        {
            var sw = Stopwatch.StartNew();
            if (!Directory.Exists(_logPath))
            {
                _logger.Error("Log directory does not exist.");
                return;
            }

            var logFiles = Directory.GetFiles(_logPath, "*.log", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            var importedFiles = await _dbContext.ImportedJournalFiles.ToListAsync();
            var importsByPath = importedFiles.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
            var pendingImportCount = 0;
            var importedCount = 0;
            var skippedCount = 0;
            _logger.Information("Found {LogCount} journal log files; {PreviouslyImportedCount} have import records.", logFiles.Length, importedFiles.Count);

            foreach (var logFile in logFiles)
            {
                try
                {
                    var fullPath = Path.GetFullPath(logFile);
                    var fileInfo = new FileInfo(fullPath);
                    var fileLength = fileInfo.Length;
                    var lastWriteTimeUtc = fileInfo.LastWriteTimeUtc;
                    if (importsByPath.TryGetValue(fullPath, out var importedFile)
                        && importedFile.FileLength == fileLength
                        && importedFile.LastWriteTimeUtc == lastWriteTimeUtc)
                    {
                        skippedCount++;
                        continue;
                    }

                    var cts = new CancellationTokenSource();
                    Func<List<object>, Task> storeBatchAsync = batch => _bulkStore.StoreBatchAsync(batch, cts.Token);

                    // Expose worker and batch tuning via app settings if present
                    int workerCount = 0;
                    int batchSize = 0;
                    try
                    {
                        if (!string.IsNullOrEmpty(_appSettings?.BulkWorkerCount))
                            int.TryParse(_appSettings.BulkWorkerCount, out workerCount);
                        if (!string.IsNullOrEmpty(_appSettings?.BulkBatchSize))
                            int.TryParse(_appSettings.BulkBatchSize, out batchSize);
                    }
                    catch { }

                    var wc = workerCount > 0 ? workerCount : 4;
                    var bs = batchSize > 0 ? batchSize : 1000;
                    await JournalProcessor.ProcessFileAsync(fullPath, storeBatchAsync, null, wc, bs);

                    if (importedFile == null)
                    {
                        importedFile = new ImportedJournalFile { Path = fullPath };
                        _dbContext.ImportedJournalFiles.Add(importedFile);
                        importsByPath.Add(fullPath, importedFile);
                    }

                    importedFile.FileLength = fileLength;
                    importedFile.LastWriteTimeUtc = lastWriteTimeUtc;
                    importedFile.ImportedAtUtc = DateTime.UtcNow;
                    importedCount++;
                    pendingImportCount++;
                    if (pendingImportCount >= 100)
                    {
                        await _dbContext.SaveChangesAsync();
                        pendingImportCount = 0;
                    }

                    _logger.Information("Imported log file: {LogFile}", fullPath);
                }
                catch (Exception ex)
                {
                    _logger.Error("Error importing log file {LogFile}: {ErrorMessage}", logFile, ex.Message);
                }
            }

            if (pendingImportCount > 0)
            {
                await _dbContext.SaveChangesAsync();
            }

            sw.Stop();
            _logger.Information("Journal import completed in {ElapsedTime} ms. Imported {ImportedCount} files; skipped {SkippedCount} unchanged files.", sw.ElapsedMilliseconds, importedCount, skippedCount);
        }
    }
}