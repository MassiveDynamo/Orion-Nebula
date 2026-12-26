using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using EFCore.BulkExtensions;
using Data.Models;

namespace Data.Journal
{
    // Bulk store that uses EFCore.BulkExtensions for high-performance inserts and falls back to AddRange/SaveChanges when necessary.
    public class JournalBulkStore
    {
        private readonly Func<OrionDbContext> _contextFactory;
        private readonly Serilog.ILogger _logger;
        private readonly SemaphoreSlim _storeLock = new(1, 1);

        public BulkConfig BulkConfig { get; set; } = new BulkConfig { PreserveInsertOrder = false };

        public JournalBulkStore(Func<OrionDbContext> contextFactory, Serilog.ILogger logger)
        {
            _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task StoreBatchAsync(List<object> batch, CancellationToken cancellation = default)
        {
            if (batch == null || batch.Count == 0) return;

            await _storeLock.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                // Group by runtime type so we can bulk-insert per entity type
                var groups = batch.GroupBy(x => x.GetType());

                foreach (var g in groups)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var type = g.Key;

                    // Create a List<T> of the concrete type and populate it
                    var listType = typeof(List<>).MakeGenericType(type);
                    IList list = (IList)Activator.CreateInstance(listType)!;
                    foreach (var item in g) list.Add(item);

                    using var context = _contextFactory();
                    list = await FilterPreviouslyStoredAsync(type, list, context, cancellation).ConfigureAwait(false);
                    if (list.Count == 0)
                    {
                        _logger.Debug("Skipped duplicate journal events of type {Type}", type.Name);
                        continue;
                    }

                    // Perform the bulk insert with retry/backoff, prefer BulkExtensions BulkInsertAsync
                    var attempts = 0;
                    var maxAttempts = 3;
                    var delay = TimeSpan.FromSeconds(1);
                    while (true)
                    {
                        attempts++;
                        try
                        {
                            var sw = System.Diagnostics.Stopwatch.StartNew();

                            // Use EFCore.BulkExtensions generic API to invoke BulkInsertAsync<T>
                            // Match a BulkInsertAsync overload that starts with (DbContext, IEnumerable<T>, ..., CancellationToken)
                            var method = typeof(DbContextBulkExtensions).GetMethods()
                                .FirstOrDefault(m =>
                                    m.Name == "BulkInsertAsync"
                                    && m.IsGenericMethodDefinition
                                    && m.GetParameters().Length >= 2
                                    && m.GetParameters()[0].ParameterType == typeof(DbContext)
                                    && m.GetParameters()[1].ParameterType.IsGenericType
                                    && (m.GetParameters()[1].ParameterType.GetGenericTypeDefinition() == typeof(IList<>)
                                        || m.GetParameters()[1].ParameterType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                                    && m.GetParameters().Last().ParameterType == typeof(CancellationToken)
                                );

                            if (method != null)
                            {
                                // Debug: log selected method and parameter types to ensure correct overload
                                try
                                {
                                    var paramTypes = method.GetParameters().Select(p => p.ParameterType.FullName).ToArray();
                                    _logger.Debug("Selected BulkInsertAsync method: {Method}; Params: {Params}", method, paramTypes);
                                }
                                catch (Exception logEx)
                                {
                                    _logger.Warning(logEx, "Failed to log BulkInsertAsync method info");
                                }

                                var generic = method.MakeGenericMethod(type);
                                var parameters = method.GetParameters();
                                var args = new List<object?> { context, list };

                                // third parameter may be BulkConfig or Action<BulkConfig>
                                if (parameters.Length >= 3)
                                {
                                    var p2 = parameters[2].ParameterType;
                                    if (p2 == typeof(BulkConfig) || p2.IsAssignableFrom(typeof(BulkConfig))) args.Add(BulkConfig);
                                    else args.Add((Action<BulkConfig>?)null);
                                }

                                // fourth parameter may be Action<decimal> (progress)
                                if (parameters.Length >= 4)
                                {
                                    var p3 = parameters[3].ParameterType;
                                    if (p3 == typeof(Action<decimal>) || p3.IsAssignableFrom(typeof(Action<decimal>))) args.Add((Action<decimal>?)null);
                                    else args.Add(null);
                                }

                                // fifth parameter may be Type
                                if (parameters.Length >= 5)
                                {
                                    var p4 = parameters[4].ParameterType;
                                    if (p4 == typeof(Type) || p4.IsAssignableFrom(typeof(Type))) args.Add((Type?)null);
                                    else args.Add(null);
                                }

                                // last parameter is CancellationToken
                                args.Add(cancellation);

                                var task = (Task)generic.Invoke(null, args.ToArray())!;
                                await task.ConfigureAwait(false);
                            }
                            else
                            {
                                _logger.Warning("BulkInsertAsync overload not found; falling back to AddRange/SaveChanges. Available overloads: {Overloads}",
                                    typeof(DbContextBulkExtensions).GetMethods()
                                        .Where(m => m.Name == "BulkInsertAsync")
                                        .Select(m => m.ToString())
                                        .ToArray());

                                // Fallback: AddRange + SaveChanges
                                context.AddRange(list.Cast<object>());
                                await context.SaveChangesAsync(cancellation).ConfigureAwait(false);
                            }

                            sw.Stop();
                            _logger.Debug("Bulk inserted {Count} items of {Type} in {Elapsed}ms (attempt {Attempt})", list.Count, type.Name, sw.ElapsedMilliseconds, attempts);
                            break;
                        }
                        catch (Exception ex)
                        {
                            _logger.Warning(ex, "Bulk insert attempt {Attempt} for {Type} failed", attempts, type.Name);
                            if (attempts >= maxAttempts)
                            {
                                _logger.Error(ex, "Bulk insert failed after {Attempts} attempts for {Type}. Falling back to single inserts.", attempts, type.Name);
                                // Try single inserts as final fallback
                                try
                                {
                                    context.AddRange(list.Cast<object>());
                                    await context.SaveChangesAsync(cancellation).ConfigureAwait(false);
                                }
                                catch (Exception inner)
                                {
                                    _logger.Error(inner, "Final fallback AddRange failed for {Type}", type.Name);
                                    throw new InvalidOperationException($"Failed to store journal events of type {type.Name} after all retries and fallback.", inner);
                                }
                                break;
                            }

                            await Task.Delay(delay, cancellation).ConfigureAwait(false);
                            delay = TimeSpan.FromSeconds(delay.TotalSeconds * 2);
                        }
                    }
                }
            }
            finally
            {
                _storeLock.Release();
            }
        }

        private static async Task<IList> FilterPreviouslyStoredAsync(
            Type type,
            IList candidates,
            OrionDbContext context,
            CancellationToken cancellation)
        {
            if (type == typeof(JournalEvent))
            {
                return await FilterPreviouslyStoredJournalEventsAsync(
                    (List<JournalEvent>)candidates, context, cancellation).ConfigureAwait(false);
            }

            if (type == typeof(FSDJump))
            {
                return await FilterPreviouslyStoredAsync(
                    (List<FSDJump>)candidates, context, item => item.Timestamp, cancellation).ConfigureAwait(false);
            }

            if (type == typeof(FSSAllBodiesFound))
            {
                return await FilterPreviouslyStoredAsync(
                    (List<FSSAllBodiesFound>)candidates, context, item => item.Timestamp, cancellation).ConfigureAwait(false);
            }

            if (type == typeof(FSSSignalDiscovered))
            {
                return await FilterPreviouslyStoredAsync(
                    (List<FSSSignalDiscovered>)candidates, context, item => item.Timestamp, cancellation).ConfigureAwait(false);
            }

            if (type == typeof(SupercruiseExit))
            {
                return await FilterPreviouslyStoredAsync(
                    (List<SupercruiseExit>)candidates, context, item => item.Timestamp, cancellation).ConfigureAwait(false);
            }

            if (type == typeof(ProspectedAsteroid))
            {
                return await FilterPreviouslyStoredAsync(
                    (List<ProspectedAsteroid>)candidates, context, item => item.Timestamp, cancellation).ConfigureAwait(false);
            }

            if (type == typeof(MiningRefined))
            {
                return await FilterPreviouslyStoredAsync(
                    (List<MiningRefined>)candidates, context, item => item.Timestamp, cancellation).ConfigureAwait(false);
            }

            return candidates;
        }

        private static async Task<List<JournalEvent>> FilterPreviouslyStoredJournalEventsAsync(
            List<JournalEvent> candidates,
            OrionDbContext context,
            CancellationToken cancellation)
        {
            var existingHashes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var hashChunk in candidates.Select(item => item.PayloadHash)
                .Distinct(StringComparer.Ordinal)
                .Chunk(1000))
            {
                var hashes = hashChunk.ToArray();
                var storedHashes = await context.JournalEvents
                    .AsNoTracking()
                    .Where(item => hashes.Contains(item.PayloadHash))
                    .Select(item => item.PayloadHash)
                    .ToListAsync(cancellation)
                    .ConfigureAwait(false);
                existingHashes.UnionWith(storedHashes);
            }

            return candidates
                .Where(item => existingHashes.Add(item.PayloadHash))
                .ToList();
        }

        private static async Task<List<T>> FilterPreviouslyStoredAsync<T>(
            List<T> candidates,
            OrionDbContext context,
            Func<T, DateTime> getTimestamp,
            CancellationToken cancellation)
            where T : class
        {
            if (candidates.Count == 0)
            {
                return candidates;
            }

            var earliest = candidates.Min(getTimestamp);
            var latest = candidates.Max(getTimestamp);
            var existing = await context.Set<T>()
                .AsNoTracking()
                .Where(item => EF.Property<DateTime>(item, "Timestamp") >= earliest
                    && EF.Property<DateTime>(item, "Timestamp") <= latest)
                .ToListAsync(cancellation)
                .ConfigureAwait(false);

            var identities = existing.Select(GetEventIdentity).ToHashSet(StringComparer.Ordinal);
            var newEvents = new List<T>(candidates.Count);
            foreach (var candidate in candidates)
            {
                if (identities.Add(GetEventIdentity(candidate)))
                {
                    newEvents.Add(candidate);
                }
            }

            return newEvents;
        }

        private static string GetEventIdentity<T>(T journalEvent)
        {
            var properties = typeof(T).GetProperties()
                .Where(property => property.CanRead && property.Name != "Id")
                .OrderBy(property => property.Name, StringComparer.Ordinal);
            var values = new SortedDictionary<string, object?>(StringComparer.Ordinal);

            foreach (var property in properties)
            {
                var value = property.GetValue(journalEvent);
                values[property.Name] = value is DateTime timestamp ? timestamp.Ticks : value;
            }

            var serialized = JsonSerializer.Serialize(values);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serialized)));
        }
    }
}
