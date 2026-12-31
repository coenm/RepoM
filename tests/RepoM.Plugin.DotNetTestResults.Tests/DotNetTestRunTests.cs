namespace RepoM.Plugin.DotNetTestResults.Tests;

using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using RepoM.Api.RepositoryActions.Executors;
using RepoM.Core.Plugin.RepositoryActions;
using RepoM.MtpReporter;
using Xunit;

public sealed class DotNetTestRunTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("repom test run ");
    private readonly DotNetTestCommand _command = new("Tests", "", ["**/*.Tests.csproj"], "Release", true, "",
        new ProcessVisualizationOptions { ShowOnSuccess = true, });

    [Fact]
    public void PatternsAreRelativeDeduplicatedAndSorted()
    {
        string nested = _root.CreateSubdirectory("sub").FullName;
        string a = Path.Combine(_root.FullName, "A.Tests.csproj");
        string b = Path.Combine(nested, "B.Tests.csproj");
        File.WriteAllText(b, "");
        File.WriteAllText(a, "");
        File.WriteAllText(Path.Combine(_root.CreateSubdirectory("obj").FullName, "Ignore.Tests.csproj"), "");
        File.WriteAllText(Path.Combine(nested, "Other.csproj"), "");
        var command = _command with { Projects = ["**/*.Tests.csproj", @"sub\B.Tests.csproj"], };

        DotNetTestRun.ResolveTargets(_root.FullName, command).Should().Equal(a, b);
    }

    [Theory]
    [InlineData("", "", "*exactly one*")]
    [InlineData("a.sln", "a.csproj", "*exactly one*")]
    [InlineData("missing.slnx", "", "*not found*")]
    [InlineData("", "../*.csproj", "*relative*")]
    [InlineData("", @"..\*.csproj", "*relative*")]
    [InlineData("", "**/*.csproj", "*No projects matched*")]
    public async Task InvalidSelectionReturnsFailure(string solution, string pattern, string message)
    {
        var command = _command with { Solution = solution, Projects = pattern.Length == 0 ? [] : [pattern], };
        var result = await CreateRun(command).ExecuteAsync();
        result.Succeeded.Should().BeFalse();
        result.Error.Should().Match(message);
    }

    [Fact]
    public void MissingReporterOrUnsupportedPlatformCannotInstallManifest()
    {
        string module = Path.Combine(_root.FullName, "Sample.dll");
        string platform = Path.Combine(_root.FullName, "Microsoft.Testing.Platform.dll");
        File.Copy(typeof(object).Assembly.Location, platform);
        using var manifests = new ReporterManifests(NullLogger.Instance);
        Action missing = () => manifests.Install([module], Path.Combine(_root.FullName, "missing.dll"));
        missing.Should().Throw<FileNotFoundException>();
        Action unsupported = () => manifests.Install([module], Path.Combine(AppContext.BaseDirectory, "RepoM.MtpReporter.dll"));
        unsupported.Should().Throw<InvalidDataException>().WithMessage("*Unsupported*");
        _root.GetFiles("*.testingplatformextensions.json").Should().BeEmpty();
    }

    [Fact]
    public void ManifestsUseAbsoluteReporterPathAndNeverOverwriteExistingFiles()
    {
        string existing = Path.Combine(_root.CreateSubdirectory("existing").FullName, "RepoM.testingplatformextensions.json");
        File.WriteAllText(existing, "user content");
        string module = Path.Combine(_root.FullName, "a.dll");
        string reporter = Path.Combine(AppContext.BaseDirectory, "RepoM.MtpReporter.dll");
        string manifest = Path.Combine(_root.FullName, "RepoM.testingplatformextensions.json");
        string platform = Path.Combine(AppContext.BaseDirectory, "Microsoft.Testing.Platform.dll");
        File.Copy(platform, Path.Combine(_root.FullName, "Microsoft.Testing.Platform.dll"));
        File.Copy(platform, Path.Combine(_root.FullName, "existing", "Microsoft.Testing.Platform.dll"));
        using (var manifests = new ReporterManifests(NullLogger.Instance))
        {
            Action act = () => manifests.Install([module, module, Path.Combine(_root.FullName, "existing", "b.dll")], reporter);
            act.Should().Throw<InvalidDataException>().WithMessage("*already exists*");
            using var json = JsonDocument.Parse(File.ReadAllText(manifest));
            json.RootElement.GetProperty("extensions")[0].GetProperty("assemblyPath").GetString().Should().Be(reporter);
        }

        File.Exists(manifest).Should().BeFalse();
        File.ReadAllText(existing).Should().Be("user content");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task NoBuildUsesExistingSolutionAndRespectsForeignManifests(bool existingManifest, bool enableDynamicRepomReporter)
    {
        var module = CreatePrebuiltModule();
        string manifest = Path.Combine(module.FullName, "user.testingplatformextensions.json");
        if (existingManifest)
        {
            File.WriteAllText(manifest, "invalid manifest that must not be activated");
        }

        var run = CreateRun(_command with
        {
            Solution = "Sample.slnx", Projects = [],
            EnableDynamicRepomReporter = enableDynamicRepomReporter,
            Arguments = "--filter-method *Summarize_UsesFinalMtpCountersAndIgnoresAnsiColor",
        });
        var result = await run.ExecuteAsync();

        result.Succeeded.Should().BeTrue($"{result.Error} {result.StandardError} {result.StandardOutput}");
        run.Summary!.Passed.Should().Be(1);
        var tests = MtpTestResults.ReadReporter(_root.FullName, NullLogger.Instance, true);
        if (!enableDynamicRepomReporter)
        {
            result.StandardError.Should().NotContain("without the dynamic RepoM reporter");
            tests.Should().BeEmpty();
        }
        else if (existingManifest)
        {
            result.StandardError.Should().Contain("without the dynamic RepoM reporter");
            tests.Should().BeEmpty();
            File.ReadAllText(manifest).Should().StartWith("invalid manifest");
        }
        else
        {
            tests.Should().ContainSingle(t => t.State == "Passed");
        }

        File.Exists(Path.Combine(module.FullName, "RepoM.testingplatformextensions.json")).Should().BeFalse();
    }

    [Fact]
    public async Task ProjectsContinueAfterBuildFailureButRunStillFails()
    {
        CreatePrebuiltModule(expectBuild: true);
        File.WriteAllText(Path.Combine(_root.FullName, "First.Tests.csproj"), """
            <Project DefaultTargets="Build">
              <Target Name="Restore" />
              <Target Name="Build"><Error Text="Intentional failure" /></Target>
            </Project>
            """);
        var run = CreateRun(_command with
        {
            NoBuild = false, Arguments = "--filter-method *Summarize_UsesFinalMtpCountersAndIgnoresAnsiColor",
        });
        var result = await run.ExecuteAsync();
        result.Succeeded.Should().BeFalse();
        File.Exists(Path.Combine(_root.FullName, "built.txt")).Should().BeTrue();
        result.StandardOutput.Should().Contain("Intentional failure").And.Contain("Test run summary: Passed!");
        MtpTestResults.ReadReporter(_root.FullName, NullLogger.Instance, true).Should().ContainSingle(t => t.State == "Passed");
        run.Summary.Should().BeNull();
    }

    [Fact]
    public async Task MissingBuildOutputIsNotReportedAsSuccessful()
    {
        File.WriteAllText(Path.Combine(_root.FullName, "global.json"), """{"test":{"runner":"Microsoft.Testing.Platform"}}""");
        File.WriteAllText(Path.Combine(_root.FullName, "Missing.Tests.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <IsTestingPlatformApplication>true</IsTestingPlatformApplication>
                <OutputType>Exe</OutputType>
              </PropertyGroup>
            </Project>
            """);
        var result = await CreateRun(_command).ExecuteAsync();
        result.Succeeded.Should().BeFalse();
        (result.StandardError + result.StandardOutput).Should().Contain("Missing.Tests");
        _root.GetDirectories("bin").Should().BeEmpty();
    }

    [Fact]
    public async Task ProjectGlobRunsEachModuleOnceAndCombinesTheResults()
    {
        CreatePrebuiltModule();
        File.Copy(Path.Combine(_root.FullName, "Sample.Tests.csproj"), Path.Combine(_root.FullName, "Another.Tests.csproj"));
        var run = CreateRun(_command with
        {
            Projects = ["**/*.Tests.csproj", "Another.Tests.csproj"],
            Arguments = "--filter-method *Summarize_UsesFinalMtpCountersAndIgnoresAnsiColor",
        });
        var result = await run.ExecuteAsync();
        result.Succeeded.Should().BeTrue($"{result.Error} {result.StandardError} {result.StandardOutput}");
        run.Summary!.Total.Should().Be(2);
        MtpTestResults.ReadReporter(_root.FullName, NullLogger.Instance, true).Should().HaveCount(2);
    }

    private DirectoryInfo CreatePrebuiltModule(bool expectBuild = false)
    {
        var module = _root.CreateSubdirectory(@"bin\Release\net10.0-windows");
        foreach (var source in Directory.EnumerateFiles(AppContext.BaseDirectory))
        {
            if (Path.GetExtension(source) is ".dll" or ".json" or ".exe" && Path.GetFileName(source) != "RepoM.MtpReporter.dll"
                && !source.EndsWith(".testingplatformextensions.json", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(source, Path.Combine(module.FullName, Path.GetFileName(source)));
            }
        }

        File.WriteAllText(Path.Combine(_root.FullName, "global.json"), """{"test":{"runner":"Microsoft.Testing.Platform"}}""");
        File.WriteAllText(Path.Combine(_root.FullName, "Sample.slnx"), """<Solution><Project Path="Sample.Tests.csproj" /></Solution>""");
        // Keep the fixture offline and leave the staged test application intact.
        string build = expectBuild ? """<Touch Files="built.txt" AlwaysCreate="true" />""" : """<Error Text="Unexpected build" />""";
        File.WriteAllText(Path.Combine(_root.FullName, "Sample.Tests.csproj"), $"""
            <Project DefaultTargets="Build">
              <Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />
              <PropertyGroup>
                <TargetFramework>net10.0-windows</TargetFramework>
                <AssemblyName>RepoM.Plugin.DotNetTestResults.Tests</AssemblyName>
                <OutputType>Exe</OutputType>
                <IsTestingPlatformApplication>true</IsTestingPlatformApplication>
              </PropertyGroup>
              <Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk" />
              <Target Name="Restore" />
              <Target Name="Build">{build}</Target>
            </Project>
            """);
        return module;
    }

    private DotNetTestRun CreateRun(DotNetTestCommand command)
    {
        var start = VisualizedProcessRunner.CreateStartInfo("dotnet", command.Arguments, _root.FullName);
        start.Environment[TestEvent.DIRECTORY_VARIABLE] = _root.FullName;
        return new DotNetTestRun(start, command, null, NullLogger.Instance);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
