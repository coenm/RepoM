namespace RepoM.Plugin.DotNetTestResults;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;

internal sealed class ReporterManifests(ILogger logger) : IDisposable
{
    private const string MANIFEST = "RepoM.testingplatformextensions.json";
    internal const string HOOK = "RepoM.MtpReporter.ReporterBuilderHook";
    private readonly List<string> _owned = [];

    public void Install(IEnumerable<string> modulePaths, string reporterPath)
    {
        if (!File.Exists(reporterPath))
        {
            throw new FileNotFoundException($"Reporter not found: {reporterPath}");
        }

        AssemblyName.GetAssemblyName(reporterPath);
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            extensions = new[]
            {
                new { assemblyPath = reporterPath, typeFullName = HOOK, },
            },
        });
        foreach (string directory in modulePaths.Select(path => Path.GetDirectoryName(path)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            CheckDirectory(directory);
            string path = Path.Combine(directory, MANIFEST);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            _owned.Add(path);
            file.Write(manifest);
        }
    }

    private static void CheckDirectory(string directory)
    {
        var platform = Path.Combine(directory, "Microsoft.Testing.Platform.dll");
        var version = AssemblyName.GetAssemblyName(platform).Version;
        if (version is not { Major: 2, Minor: >= 4, })
        {
            throw new InvalidDataException($"Unsupported Microsoft.Testing.Platform version {version} in {directory}.");
        }

        // The MTP flag activates every manifest in the directory, not only ours.
        if (Directory.EnumerateFiles(directory, "*.testingplatformextensions.json").Any())
        {
            throw new InvalidDataException($"An extension manifest already exists in {directory}.");
        }
    }

    public void Dispose()
    {
        foreach (string path in _owned)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(e, "Could not remove the temporary test manifest {Path}.", path);
            }
        }

        _owned.Clear();
    }
}
