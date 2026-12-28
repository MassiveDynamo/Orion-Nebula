using Data;
using Data.Journal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Serilog;

/// <summary>
/// Reads the ED logs from the Orion Nebula and imports them into a SQL Server database, then generates a report of visited systems vs total systems.
/// </summary>
namespace Voyager
{
    public class Program
    {
        public static int Main(string[] args)
        {
            var configuration = new ConfigurationBuilder()
                    .SetBasePath(Directory.GetCurrentDirectory())
                    .AddJsonFile("appsettings.json")
                    .AddCommandLine(args)
                    .Build();

            var services = new ServiceCollection();
            ConfigureServices(services, configuration);

            // Bind options using a lambda so the Configure overload that accepts Action<T> is used.
            services.Configure<AppSettings.Settings>(opts => configuration.Bind(opts));
            services.AddSingleton(sp => sp.GetRequiredService<IOptions<AppSettings.Settings>>().Value);

            // Build provider after all registrations
            var serviceProvider = services.BuildServiceProvider();
            var logger = serviceProvider.GetRequiredService<ILogger>();
            var appSettings = serviceProvider.GetRequiredService<AppSettings.Settings>();
            var dbContext = serviceProvider.GetRequiredService<OrionDbContext>();
            var report = serviceProvider.GetRequiredService<ReportGenerator>();
            if (dbContext == null)
            {
                logger.Error("DbContext is null");
                return 1;
            }

            try
            {
                if (dbContext.Database.CanConnect())
                {
                    logger.Information("DbContext is connected");
                }
                else
                {
                    logger.Error("DbContext is not connected");
                    // return 1;
                }
            }
            catch (Exception ex)
            {
                logger.Error("DbContext is not connected: {ex}", ex);
                return 1;
            }

            logger.Information("DataFolder:{DataFolder}", appSettings.DataFolder);
            logger.Information("DbConnection:{dbConnection}", appSettings.DbConnection);
            logger.Information("ShowProgress:{ShowProgress}", appSettings.ShowProgress);
            logger.Information("ReloadLogFiles:{ReloadLogFiles}", appSettings.ReloadLogFiles);

            try
            {
                // If invoked with 'replay' command, run replay CLI and exit
                if (args.Length > 0 && args[0].Equals("replay", StringComparison.OrdinalIgnoreCase))
                {
                    var exitCode = Tools.ReplayCli.RunAsync(args.Length > 1 ? args[1..] : Array.Empty<string>(), serviceProvider).GetAwaiter().GetResult();
                    return exitCode;
                }

                var bulkStore = serviceProvider.GetRequiredService<Data.Journal.JournalBulkStore>();
                var importer = new EDLogs.Importer(logger, appSettings, dbContext, bulkStore);

                if (appSettings.ReloadLogFiles)
                {
                    logger.Information("ReloadLogFiles is true");
                    logger.Information("Deleting all imported log file data from the database");

                    dbContext.FSDJump.RemoveRange(dbContext.FSDJump);
                    dbContext.FSSAllBodiesFound.RemoveRange(dbContext.FSSAllBodiesFound);
                    dbContext.FSSSignalDiscovered.RemoveRange(dbContext.FSSSignalDiscovered);
                    dbContext.SupercruiseExit.RemoveRange(dbContext.SupercruiseExit);
                    dbContext.ProspectedAsteroid.RemoveRange(dbContext.ProspectedAsteroid);
                    dbContext.MiningRefined.RemoveRange(dbContext.MiningRefined);
                    dbContext.JournalEvents.RemoveRange(dbContext.JournalEvents);
                    dbContext.ImportedJournalFiles.RemoveRange(dbContext.ImportedJournalFiles);
                    dbContext.StarSystem.RemoveRange(dbContext.StarSystem);
                    dbContext.SaveChanges();
                }

                //importer.ImportOrionNebulaSystems();
                importer.ImportSystems("D:\\data\\spansh\\nebula_star_systems_by_id.csv");
                importer.ImportLogsAsync().GetAwaiter().GetResult();

                // Create a HTML report showing the current progress of visited systems vs the total number of systems in the Orion Nebula
                ReportGenerator.GenerateReport(logger, dbContext, appSettings.DataFolder);

            }
            catch (Exception ex)
            {
                logger.Error("An error occurred: {ErrorMessage}", ex.Message);
                return 1;
            }

            return 0;
        }

        private static void ConfigureServices(IServiceCollection services, IConfiguration configuration)
        {
            services.AddSingleton<ILogger>(new LoggerConfiguration()
                .ReadFrom.Configuration(configuration)
                .CreateLogger());

            // Register the DbContext with the connection string from appsettings.json
            services.AddDbContext<OrionDbContext>(options =>
            {
                options.UseSqlServer(configuration["DbConnection"]);
            });

            // Also register a DbContextFactory for creating contexts on worker threads
            services.AddDbContextFactory<OrionDbContext>(options =>
            {
                options.UseSqlServer(configuration["DbConnection"]);
            });

            // Bind BulkConfig from configuration and register JournalBulkStore wired to a context factory
            var bulkConfig = new EFCore.BulkExtensions.BulkConfig();
            configuration.GetSection("BulkConfig").Bind(bulkConfig);
            services.AddSingleton(bulkConfig);
            services.AddSingleton<JournalBulkStore>(sp =>
            {
                var logger = sp.GetRequiredService<ILogger>();
                var store = new JournalBulkStore(() => sp.GetRequiredService<IDbContextFactory<OrionDbContext>>().CreateDbContext(), logger)
                {
                    BulkConfig = sp.GetRequiredService<EFCore.BulkExtensions.BulkConfig>()
                };
                return store;
            });

            services.AddSingleton<ReportGenerator, ReportGenerator>();
        }
    }
}