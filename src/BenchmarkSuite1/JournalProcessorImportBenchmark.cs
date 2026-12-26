using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using Data.Journal;
using Microsoft.VSDiagnostics;

[CPUUsageDiagnoser]
public class JournalProcessorImportBenchmark
{
    private string[] _files = Array.Empty<string>();
    [GlobalSetup]
    public void Setup()
    {
        var journalDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games", "Frontier Developments", "Elite Dangerous");
        _files = Directory.GetFiles(journalDirectory, "*.log", SearchOption.TopDirectoryOnly).OrderBy(Path.GetFileName, StringComparer.Ordinal).Take(100).ToArray();
        if (_files.Length == 0)
        {
            throw new InvalidOperationException($"No journal files found in {journalDirectory}.");
        }
    }

    [Benchmark]
    public async Task ProcessFirst100JournalFiles()
    {
        foreach (var file in _files)
        {
            await JournalProcessor.ProcessFileAsync(file, ConsumeBatchAsync, workerCount: 4, batchSize: 1000);
        }
    }

    private static Task ConsumeBatchAsync(List<object> batch) => Task.CompletedTask;
}