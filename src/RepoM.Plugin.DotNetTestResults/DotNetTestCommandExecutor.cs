namespace RepoM.Plugin.DotNetTestResults;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.FileSystemGlobbing;
using Microsoft.Extensions.Logging;
using RepoM.Api.RepositoryActions;
using RepoM.Api.RepositoryActions.Executors;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Plugin.RepositoryActions;

internal sealed class DotNetTestCommandExecutor(MtpTestVisualizer visualizer, ILogger logger) : ICommandExecutor<DotNetTestCommand>
{
    public void Execute(IRepository repository, DotNetTestCommand command)
    {
        ProcessActionPresentation.ValidateOptions(command.Name, command.Options);
        var start = VisualizedProcessRunner.CreateStartInfo("dotnet", command.Arguments, repository.Path);
        using var session = visualizer.CreateSession(start, command.Name, command.Options);
        var live = command.Options.ShowOnSuccess && command.Options.ShowOnFailure ? session : null;
        var run = new DotNetTestRun(start, command, live, logger);
        var result = run.ExecuteAsync().GetAwaiter().GetResult();
        if (result.Succeeded ? command.Options.ShowOnSuccess : command.Options.ShowOnFailure)
        {
            session.Show(result, run.Summary);
        }
    }
}

internal sealed class DotNetTestRun(ProcessStartInfo start, DotNetTestCommand command,
    IProcessActionVisualizationSession? live, ILogger logger)
{
    private readonly List<MtpTestSummary> _summaries = [];
    private readonly Stopwatch _elapsed = new();
    private readonly string _arguments = start.Arguments;
    private ProcessActionResult _result = new(command.Name, start.WorkingDirectory, 0, "", "", false, null);
    private int _targetCount;

    internal MtpTestSummary? Summary => _summaries.Count switch
    {
        0 => null,
        var count when count != _targetCount => null,
        1 => _summaries[0],
        _ => new MtpTestSummary(_summaries.Sum(s => s.Total), _summaries.Sum(s => s.Passed),
            _summaries.Sum(s => s.Failed), _summaries.Sum(s => s.Skipped), _summaries.Sum(s => s.RunErrors),
            _elapsed.Elapsed.ToString(@"hh\:mm\:ss")),
    };

    public async Task<ProcessActionResult> ExecuteAsync()
    {
        _elapsed.Start();
        try
        {
            var paths = ResolveTargets(start.WorkingDirectory, command);
            _targetCount = paths.Count;
            foreach (var path in paths)
            {
                var result = await RunTargetAsync(path).ConfigureAwait(false);
                Append(result);
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            logger.LogError(e, "Could not run .NET tests for {Action}.", command.Name);
            _result = _result with { Error = e.Message, ExitCode = null, };
        }

        _elapsed.Stop();
        return _result;
    }

    internal static IReadOnlyList<string> ResolveTargets(string root, DotNetTestCommand command)
    {
        bool hasSolution = !string.IsNullOrWhiteSpace(command.Solution);
        if (hasSolution == (command.Projects.Count > 0))
        {
            throw new InvalidDataException("Specify exactly one of solution or projects for dotnet-test@1.");
        }

        if (string.IsNullOrWhiteSpace(command.Configuration) || command.Configuration.IndexOfAny(['"', ';', ',']) >= 0)
        {
            throw new InvalidDataException("Invalid .NET build configuration.");
        }

        if (hasSolution)
        {
            string path = Path.GetFullPath(command.Solution, root);
            return File.Exists(path) ? [path] : throw new FileNotFoundException($"Solution not found: {path}");
        }

        var matcher = new Matcher(StringComparison.OrdinalIgnoreCase);
        foreach (var pattern in command.Projects)
        {
            if (string.IsNullOrWhiteSpace(pattern) || Path.IsPathRooted(pattern) || pattern.Split(['/', '\\'], StringSplitOptions.None).Contains(".."))
            {
                throw new InvalidDataException($"Expected a repository-relative project path or pattern: '{pattern}'.");
            }

            matcher.AddInclude(pattern);
        }

        var projects = matcher.AddExclude("**/bin/**").AddExclude("**/obj/**").AddExclude("**/.git/**")
            .GetResultsInFullPath(root).Where(p => p.EndsWith("proj", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        return projects.Length > 0 ? projects : throw new InvalidDataException($"No projects matched: {string.Join(", ", command.Projects)}");
    }

    private async Task<ProcessActionResult> RunTargetAsync(string path)
    {
        string target = $"\"{path}\"";
        string configuration = $"\"{command.Configuration}\"";
        if (!command.NoBuild)
        {
            start.Arguments = $"build {target} -c {configuration}";
            var build = await VisualizedProcessRunner.RunAsync(start, command.Name, live, logger).ConfigureAwait(false);
            if (!build.Succeeded)
            {
                return build;
            }
        }

        using var manifests = new ReporterManifests(logger);
        bool useReporter = command.EnableDynamicRepomReporter
            && await PrepareReporterAsync(target, configuration, manifests).ConfigureAwait(false);
        string selector = command.Projects.Count == 0 ? "--solution" : "--project";
        string extensions = useReporter ? " --enable-dynamic-extensions" : "";
        start.Arguments = $"test {selector} {target} -c {configuration} --no-build --no-ansi{extensions} {_arguments}";
        var result = await VisualizedProcessRunner.RunAsync(start, command.Name, live, logger).ConfigureAwait(false);
        if (MtpTestVisualizer.Summarize(result.StandardOutput) is { } summary)
        {
            _summaries.Add(summary);
        }

        return result;
    }

    private async Task<bool> PrepareReporterAsync(string target, string configuration, ReporterManifests manifests)
    {
        try
        {
            var modules = await DiscoverAsync(target, configuration).ConfigureAwait(false);
            if (modules.Length == 0)
            {
                return false;
            }

            manifests.Install(modules, Path.Combine(AppContext.BaseDirectory, "RepoM.MtpReporter.dll"));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or BadImageFormatException)
        {
            logger.LogWarning(e, "Running {Target} without the dynamic RepoM reporter.", target);
            string warning = $"Warning: running {target} without the dynamic RepoM reporter: {e.Message}";
            Append(new ProcessActionResult(command.Name, start.WorkingDirectory, 0, "", warning + Environment.NewLine, false, null));
            live?.UpdateOutput(warning, true, false);
            return false;
        }
    }

    private async Task<string[]> DiscoverAsync(string target, string configuration)
    {
        var directory = Directory.CreateTempSubdirectory("repom-modules-");
        try
        {
            var targets = Path.Combine(AppContext.BaseDirectory, "RepoM.TestModules.targets");
            var discovery = VisualizedProcessRunner.CreateStartInfo("dotnet",
                $"msbuild {target} -nologo -t:RepoMDiscoverTestModules -p:Configuration={configuration}", start.WorkingDirectory);
            discovery.Environment["CustomAfterMicrosoftCommonTargets"] = targets;
            discovery.Environment["CustomAfterMicrosoftCommonCrossTargetingTargets"] = targets;
            discovery.Environment["RepoMModuleDirectory"] = directory.FullName;
            var result = await VisualizedProcessRunner.RunAsync(discovery, command.Name, null, logger).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                throw new InvalidDataException($"MSBuild test discovery failed: {result.Error} {result.StandardError} {result.StandardOutput}");
            }

            var modules = directory.EnumerateFiles("*.module").Select(file => File.ReadAllLines(file.FullName)).ToArray();
            if (modules.Length == 0 || modules.Any(lines => lines.Length == 0))
            {
                throw new InvalidDataException("No Microsoft.Testing.Platform modules were discovered.");
            }

            // A NuGet-registered hook must not be registered a second time by the dynamic loader.
            return modules.Where(lines => !lines.Contains(ReporterManifests.HOOK)).Select(lines => lines[0]).ToArray();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private void Append(ProcessActionResult result)
    {
        string output = _result.StandardOutput + result.StandardOutput;
        string error = _result.StandardError + result.StandardError;
        const int limit = VisualizedProcessRunner.MAX_STREAM_CHARS;
        _result = _result with
        {
            ExitCode = _result.Succeeded ? result.ExitCode : _result.ExitCode,
            Error = _result.Error ?? result.Error,
            StandardOutput = output.Length > limit ? output[^limit..] : output,
            StandardError = error.Length > limit ? error[^limit..] : error,
            OutputTruncated = _result.OutputTruncated || result.OutputTruncated || output.Length > limit || error.Length > limit,
        };
    }
}
