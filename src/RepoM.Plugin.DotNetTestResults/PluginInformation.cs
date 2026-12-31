using System.Runtime.CompilerServices;
using RepoM.Core.Plugin.AssemblyInformation;

[assembly: InternalsVisibleTo("RepoM.App.Tests")]
[assembly: InternalsVisibleTo("RepoM.Plugin.DotNetTestResults.Tests")]
[assembly: Package(
    ".NET Test Results",
    "Shows Microsoft Testing Platform results for repository actions.",
    "Registers the dotnet-test@1 action and dotnet-test-viewer visualizer for Microsoft Testing Platform.")]
