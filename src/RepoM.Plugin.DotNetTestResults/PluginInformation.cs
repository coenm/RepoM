using System.Runtime.CompilerServices;
using RepoM.Core.Plugin.AssemblyInformation;

[assembly: InternalsVisibleTo("RepoM.App.Tests")]
[assembly: InternalsVisibleTo("RepoM.Plugin.DotNetTestResults.Tests")]
[assembly: Package(
    ".NET Test Results",
    "Shows Microsoft Testing Platform results for repository actions.",
    "Registers the dotnet-test-viewer visualizer for Microsoft Testing Platform console output.")]
