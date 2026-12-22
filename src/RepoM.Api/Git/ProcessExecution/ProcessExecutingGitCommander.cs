namespace RepoM.Api.Git.ProcessExecution;

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RepoM.Api.Common;
using RepoM.Core.Plugin.Repository;

public partial class ProcessExecutingGitCommander : IGitCommander
{
    private readonly ILogger _logger;
    private readonly string _gitExecutable;
    private const string GIT_EXE = "git";
    private const int GIT_PROCESS_TIMEOUT_MS = 10_000;

    /// <summary>
    /// Starting with version 1.7.10, Git uses UTF-8.
    /// Use this encoding for Git input and output.
    /// </summary>
    private static readonly Encoding _encoding = new UTF8Encoding(false, true);

    private static readonly Regex _validCommandName = ValidCommandNameRegex();

    public ProcessExecutingGitCommander(ILogger logger, IAppSettingsService settings, IFileSystem fileSystem)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(fileSystem);

        string configuredPath = settings.GitExecutablePath;
        if (string.IsNullOrEmpty(configuredPath))
        {
            _gitExecutable = GIT_EXE;
        }
        else if (!fileSystem.File.Exists(configuredPath))
        {
            throw new FileNotFoundException($"The configured GitExecutablePath does not point to an existing file: '{configuredPath}'.", configuredPath);
        }
        else
        {
            _gitExecutable = fileSystem.Path.GetFullPath(configuredPath);
        }
    }

    /// <summary>
    /// Runs a read-only Git command, preserving raw output (including NUL delimiters).
    /// </summary>
    public Task<string> CommandAsync(string workingDirectory, CancellationToken cancellationToken, params string[] command)
    {
        return ExecuteAsync(workingDirectory, null, command, cancellationToken);
    }

    public Task<string> CommandInGitDirectoryAsync(string gitDirectory, CancellationToken cancellationToken, params string[] command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gitDirectory);
        var fullPath = Path.GetFullPath(gitDirectory);
        return ExecuteAsync(fullPath, fullPath, command, cancellationToken);
    }

    private async Task<string> ExecuteAsync(string workingDirectory, string? gitDirectory, string[] command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AssertValidCommand(command);
        var startInfo = new ProcessStartInfo
        {
            FileName = _gitExecutable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = _encoding,
            StandardErrorEncoding = _encoding,
        };
        if (gitDirectory != null)
        {
            startInfo.ArgumentList.Add("--git-dir=" + gitDirectory);
        }

        foreach (var argument in command)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["GIT_PAGER"] = "cat";
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";

        using var timeout = new CancellationTokenSource(GIT_PROCESS_TIMEOUT_MS);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var process = new Process { StartInfo = startInfo, };
        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            throw new GitCommandException($"Could not start Git using '{_gitExecutable}'. Check the configured path or ensure Git is available on PATH.", exception);
        }
        // Drain both streams concurrently; line-based reading would corrupt porcelain -z.
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).WaitAsync(linked.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                throw new GitCommandException($"Git {command[0]} exited with error code {process.ExitCode}: {await stderr.ConfigureAwait(false)}");
            }

            return await stdout.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The process exited between the check and the kill.
                }
            }

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            throw new GitCommandException($"Git {command[0]} timed out after {GIT_PROCESS_TIMEOUT_MS} ms.");
        }
    }

    /// <summary>
    /// Runs the given git command, and returns the contents of its STDOUT.
    /// </summary>
    public string Command(IRepository repository, params string[] command)
    {
        var retVal = string.Empty;
        CommandOutputPipe(repository, output => retVal = output, command);
        return retVal;
    }

    /// <summary>
    /// Runs the given git command, and passes STDOUT through to the current process's STDOUT.
    /// </summary>
    public void CommandNoisy(IRepository repository, params string[] command)
    {
        CommandOutputPipe(repository, output => Trace.TraceInformation(output), command);
    }

    /// <summary>
    /// Runs the given git command, and redirects STDOUT to the provided action.
    /// </summary>
    public void CommandOutputPipe(IRepository repository, Action<string> handleOutput, params string[] command)
    {
        Time(command, () =>
            {
                AssertValidCommand(command);
                var output = Start(repository, command, RedirectStdout);
                handleOutput(output);
            });
    }

    /// <summary>
    /// The encoding used by a stream is a read-only property. Use this method to
    /// create a new stream based on <paramref name="stream"/> that uses
    /// the given <paramref name="encoding"/> instead.
    /// </summary>
    public static StreamWriter NewStreamWithEncoding(StreamWriter stream, Encoding encoding)
    {
        return new StreamWriter(stream.BaseStream, encoding);
    }

    private void Time(string[] command, Action action)
    {
        DateTime start = DateTime.Now;

        try
        {
            action();
        }
        finally
        {
            DateTime end = DateTime.Now;
            _logger.LogTrace("git command '{Command}' time took {Duration}", string.Join(" ", command), end - start);
        }
    }

    private static void RedirectStdout(ProcessStartInfo startInfo)
    {
        startInfo.RedirectStandardOutput = true;
        startInfo.StandardOutputEncoding = _encoding;
    }

    private static void RedirectStderr(ProcessStartInfo startInfo)
    {
        startInfo.RedirectStandardError = true;
        startInfo.StandardErrorEncoding = _encoding;
    }

    private string Start(IRepository repository, string[] command, Action<ProcessStartInfo> initialize)
    {
        var psi = new ProcessStartInfo
            {
                FileName = _gitExecutable,
                WorkingDirectory = repository.Path,
            };

        SetArguments(psi, command);
        psi.CreateNoWindow = true;
        psi.UseShellExecute = false;
        psi.EnvironmentVariables["GIT_PAGER"] = "cat";
        RedirectStderr(psi);
        initialize(psi);

        var output = new StringBuilder();
        var error = new StringBuilder();

        using var outputWaitHandle = new AutoResetEvent(initialState: false);
        using var errorWaitHandle = new AutoResetEvent(initialState: false);
        using var process = new Process();
        process.StartInfo = psi;

        process.OutputDataReceived += (sender, e) =>
            {
                if (e.Data == null)
                {
                    TrySetAutoResetEvent(outputWaitHandle);
                }
                else
                {
                    output.AppendLine(e.Data);
                }
            };

        process.ErrorDataReceived += (sender, e) =>
            {
                if (e.Data == null)
                {
                    TrySetAutoResetEvent(errorWaitHandle);
                }
                else
                {
                    error.AppendLine(e.Data);
                }
            };

        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (process.WaitForExit(GIT_PROCESS_TIMEOUT_MS) &&
                outputWaitHandle.WaitOne(GIT_PROCESS_TIMEOUT_MS) &&
                errorWaitHandle.WaitOne(GIT_PROCESS_TIMEOUT_MS))
            {
                // Process completed. Check process.ExitCode here.
                return output.ToString();
            }

            // Timed out.
            return error?.ToString() ?? "Unknown error";
        }
        finally
        {
            if (!process.WaitForExit(GIT_PROCESS_TIMEOUT_MS))
            {
                throw new GitCommandException("Command did not terminate.");
            }

            if (process.ExitCode != 0)
            {
                throw new GitCommandException($"Command exited with error code: {process.ExitCode}\n{error?.ToString() ?? "Unknown error"}");
            }
        }
    }

    private static void SetArguments(ProcessStartInfo startInfo, params string[] args)
    {
        startInfo.Arguments = string.Join(" ", args.Select(QuoteProcessArgument));
    }

    private static string QuoteProcessArgument(string arg)
    {
        return arg.Contains(' ') ? "\"" + arg + "\"" : arg;
    }

    private static void AssertValidCommand(string[] command)
    {
        if (command.Length < 1 || !_validCommandName.IsMatch(command[0]))
        {
            throw new GitCommandException("bad git command: " + (command.Length == 0 ? "" : command[0]));
        }
    }

    private static void TrySetAutoResetEvent(AutoResetEvent handle)
    {
        try
        {
            handle.Set();
        }
        catch (ObjectDisposedException)
        {
            // if the wait handle was disposed,
            // we can ignore the call to .Set()
        }
    }

    [GeneratedRegex("^[a-z0-9A-Z_-]+$", RegexOptions.Compiled)]
    private static partial Regex ValidCommandNameRegex();
}