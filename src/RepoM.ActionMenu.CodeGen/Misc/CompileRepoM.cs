namespace RepoM.ActionMenu.CodeGen.Misc;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Broslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

public class CompileRepoM
{
    private readonly ConcurrentDictionary<string, Tuple<Project, Compilation>> _compilations = new();

    public Dictionary<string, Tuple<Project, Compilation>> Store => _compilations.ToDictionary(x => x.Key, x => x.Value);

    public async Task<Compilation> CompileAsync(string pathToSolution, string projectName)
    {
        if (_compilations.TryGetValue(projectName, out Tuple<Project, Compilation>? cached))
        {
            return cached.Item2;
        }

        DirectoryInfo generatedFilesDirectory = Directory.CreateTempSubdirectory("RepoM-CodeGen-");
        try
        {
            CSharpCompilationCaptureResult compilationCaptureResult = CSharpCompilationCapture.Build(
                pathToSolution,
                properties: new Dictionary<string, string>
                {
                    ["RepoMCodeGenGeneratedFilesRoot"] = generatedFilesDirectory.FullName,
                });
            Solution solution = compilationCaptureResult.Workspace.CurrentSolution;

            foreach (Project p in solution.Projects)
            {
                if (_compilations.ContainsKey(p.Name))
                {
                    continue;
                }

                Project project = p.WithParseOptions(p.ParseOptions!.WithDocumentationMode(DocumentationMode.Parse));
                if (!compilationCaptureResult.TryGetCommandLineArguments(p, out CSharpCommandLineArguments? arguments))
                {
                    throw new InvalidOperationException($"Could not retrieve compiler arguments for {p.Name}.");
                }

                string generatedFilesPath = arguments.GeneratedFilesOutputDirectory
                    ?? throw new InvalidOperationException($"Compiler-generated files output is not configured for {p.Name}.");
                if (Directory.Exists(generatedFilesPath))
                {
                    foreach (string file in Directory.EnumerateFiles(generatedFilesPath, "*.cs", SearchOption.AllDirectories))
                    {
                        project = project.AddDocument(Path.GetFileName(file), SourceText.From(File.ReadAllText(file), Encoding.UTF8), filePath: file).Project;
                    }
                }

                Compilation compilation = await project.GetCompilationAsync() ?? throw new Exception("Compilation failed");
                ValidateCompilation(compilation);

                _compilations.AddOrUpdate(p.Name, _ => new Tuple<Project, Compilation>(project, compilation), (_, __) => new Tuple<Project, Compilation>(project, compilation));
            }

            if (_compilations.TryGetValue(projectName, out Tuple<Project, Compilation>? tuple))
            {
                return tuple.Item2;
            }

            throw new Exception("Not found");
        }
        finally
        {
            generatedFilesDirectory.Delete(recursive: true);
        }
    }

    private static void ValidateCompilation(Compilation compilation)
    {
        ImmutableArray<Diagnostic> diagnostics = compilation.GetDiagnostics();
        Diagnostic[] errors = diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();

        if (errors.Length <= 0)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Compilation errors in {compilation.AssemblyName}:{Environment.NewLine}{string.Join(Environment.NewLine, errors.Select(error => error.ToString()))}");
    }
}