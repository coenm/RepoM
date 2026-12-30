namespace RepoM.Api.RepositoryActions.Executors;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Plugin.RepositoryActions;
using RepoM.Core.Plugin.RepositoryActions.Commands;

public sealed class VisualizedProcessCommandExecutor(
    IEnumerable<IProcessActionVisualizer> visualizers,
    ILogger logger) : ICommandExecutor<VisualizedProcessRepositoryCommand>
{
    public void Execute(IRepository repository, VisualizedProcessRepositoryCommand command)
    {
        var visualizer = ProcessActionPresentation.Resolve(visualizers, command);
        var startInfo = VisualizedProcessRunner.CreateStartInfo(command.Executable, command.Arguments, repository.Path);
        using var session = (visualizer as IProcessActionSessionVisualizer)?.Prepare(startInfo, command.Name, command.Options);
        var liveSession = command.Options.ShowOnSuccess && command.Options.ShowOnFailure ? session : null;
        // Repository actions already execute on a worker. Keep the synchronous executor contract for decorators.
        var result = VisualizedProcessRunner.RunAsync(startInfo, command.Name, liveSession, logger).GetAwaiter().GetResult();
        if (session is null)
        {
            ProcessActionPresentation.Show(visualizer, result, command.Options);
        }
        else if (result.Succeeded ? command.Options.ShowOnSuccess : command.Options.ShowOnFailure)
        {
            session.Show(result);
        }
    }
}

public static class VisualizedProcessRunner
{
    public const int MAX_STREAM_CHARS = 64 * 1024;
    private const string STREAM_TIMEOUT = "An output stream remained open after the process exited.";

    public static ProcessStartInfo CreateStartInfo(string executable, string arguments, string repositoryPath)
        => new(executable, arguments)
        {
            WorkingDirectory = repositoryPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };

    public static async Task<ProcessActionResult> RunAsync(ProcessStartInfo startInfo, string actionName,
        IProcessActionVisualizationSession? session, ILogger logger)
    {
        string repositoryPath = startInfo.WorkingDirectory;
        using var process = new Process { StartInfo = startInfo, };

        try
        {
            process.Start();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            logger.LogError(e, "Could not start process for repository action {ActionName}.", actionName);
            return new ProcessActionResult(actionName, repositoryPath, null, string.Empty, string.Empty, false, e.Message);
        }

        using var drain = new CancellationTokenSource();
        using var outputReader = process.StandardOutput;
        using var errorReader = process.StandardError;
        var stdout = ReadAsync(outputReader, drain.Token, session, isStandardError: false);
        var stderr = ReadAsync(errorReader, drain.Token, session, isStandardError: true);
        process.StandardInput.Close();
        await process.WaitForExitAsync().ConfigureAwait(false);
        // A descendant may still hold the redirected handles after the launched process exits.
        try
        {
            await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await drain.CancelAsync().ConfigureAwait(false);
        }

        var output = stdout.IsCompleted ? await stdout.ConfigureAwait(false) : (Text: string.Empty, Truncated: true, Error: STREAM_TIMEOUT);
        var error = stderr.IsCompleted ? await stderr.ConfigureAwait(false) : (Text: string.Empty, Truncated: true, Error: STREAM_TIMEOUT);
        string? captureError = output.Error ?? error.Error;
        if (captureError is not null)
        {
            logger.LogWarning("Output capture incomplete for repository action {ActionName}: {CaptureError}", actionName, captureError);
        }

        return new ProcessActionResult(actionName, repositoryPath, process.ExitCode, output.Text, error.Text,
            output.Truncated || error.Truncated, captureError);
    }

    private static async Task<(string Text, bool Truncated, string? Error)> ReadAsync(StreamReader reader, CancellationToken cancellationToken,
        IProcessActionVisualizationSession? session, bool isStandardError)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        var truncated = false;
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                int overflow = text.Length + read - MAX_STREAM_CHARS;
                if (overflow > 0)
                {
                    text.Remove(0, overflow);
                    truncated = true;
                }

                text.Append(buffer, 0, read);
                session?.UpdateOutput(text.ToString(), isStandardError, truncated);
            }

            return (text.ToString(), truncated, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (text.ToString(), true, STREAM_TIMEOUT);
        }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
        {
            return (text.ToString(), true, STREAM_TIMEOUT);
        }
        catch (IOException e)
        {
            return (text.ToString(), true, e.Message);
        }
    }
}
