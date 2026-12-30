# Repository Action types

## Actions

Actions are a list of actions. This can be used in a sub menu.

### Example

```yaml
action-menu:
- type: folder@1
  actions:
  - type: just-text@1
    name: x
  - type: url@1
    name: x
  # etc. etc.
```

## Process output

Add `visualizer: console` to a `command@1` or `executable@1` action to capture
its output and display the result in a non-modal RepoM window:

```yaml
action-menu:
- type: command@1
  name: Check Git version
  command: git
  arguments: --version
  visualizer: console
  visualizer-options:
    show-on-success: true
    show-on-failure: true
    close-after-seconds: 8
    selectable: true
    opacity: 0.95
```

The defaults are to show only on failure, close after eight seconds, allow
selection, and use opacity `0.95`. Set `close-after-seconds: 0` to close
manually. Without `visualizer`, the action launches as before.

With both `show-on-success` and `show-on-failure` enabled, the window opens
when the action starts. It shows a moving, indeterminate progress bar and
updates stdout/stderr while the process runs, including partial lines.
The automatic-close countdown starts only after completion. If either
outcome is disabled, the window appears only after completion, for the
enabled outcome. Closing the live window does not stop the process;
the final result still appears when it finishes.

`visualizer` supports text templates, for example
`visualizer: '{{ selected_visualizer }}'`. If it renders to an empty or
whitespace-only value, the action launches without visualization.

Capture runs the executable directly in the repository directory, without Windows shell associations or
interactive input. Output is held in memory only, up to 65,536 characters
from the end of each stream. Live output depends on the child process flushing
its output; RepoM cannot display text still buffered by the child.
The exit code is that of the process
RepoM starts, not necessarily that of any subprocess.

RepoM plugins can append an `IProcessActionVisualizer` implementation to
the Simple Injector collection of that type. Names must be unique
(case-insensitive). `Show` may be called off the UI thread.
For live output, implement `IProcessActionSessionVisualizer`; its session
receives bounded snapshots through `UpdateOutput`, potentially concurrently
from the stdout and stderr readers, and is disposed after execution.

### Microsoft Testing Platform

Enable the **.NET Test Results** plugin and restart RepoM. Then use:

```yaml
- type: command@1
  name: Run tests
  command: dotnet
  arguments: 'test --project "tests\MyTests\MyTests.csproj" --no-ansi --progress off'
  visualizer: dotnet-test-viewer
  visualizer-options:
    show-on-success: true
    close-after-seconds: 12
```

Run with a .NET SDK that supports MTP mode and a `global.json` selecting
`Microsoft.Testing.Platform` as the test runner. Starting in the repository
directory lets the SDK find that configuration.

The visualizer reads the final English `Test run summary:` block produced by
Microsoft Testing Platform. When the run finishes, a proportional results bar
shows passed (green), failed (red) and skipped (gray) tests, with counts,
duration and any runner errors.
Captured stdout and stderr remain visible below the summary. If the summary
is missing or unrecognized (for example a build error, VSTest output or a
wrapper that does not forward stdout), the window shows the captured output
without inventing counts. No TRX file is needed for the summary.

For details after a run, ensure the test project has
`Microsoft.Testing.Extensions.TrxReport` and append
`--report-trx --results-directory "{repom-results}"` to the arguments.
RepoM replaces `{repom-results}` with a unique temporary directory, reads the
results (including failure messages and stack traces), and removes the
directory. Include `--results-directory-layout per-module` where supported
if multiple test modules could otherwise overwrite each other's reports.

Live console output and the moving progress bar work without TRX or a reporter.
For additional live test states and completed counts, build the separate Microsoft Testing Platform extension with
`dotnet pack src\RepoM.MtpReporter`, put it in a local NuGet feed, and
reference `RepoM.MtpReporter` from each participating test project. Unlike the
visualizer, the reporter runs in the test host, not in RepoM. The
standard MTP-generated entry point registers it automatically. No new CLI
flag is required: RepoM sets an event directory for each run and the
reporter is inactive when the directory is not supplied.

Enable both `show-on-success` and `show-on-failure` to see the live window.
It shows observed test states and a completed count, not an estimated
percentage. Test frameworks may not report a complete discovery inventory
through this extension. For a separate discovery list, use the SDK's
`dotnet test --list-tests json` (.NET 11 SDK or later); RepoM does not run
that command automatically. If no TRX is available after the run, RepoM uses the
reporter's latest test states for the details.

The reporter targets .NET 8 or later and is built against MTP 2.5.3;
it does not support MTP 1.x. Native `dotnet test` MTP mode requires
the .NET 10 SDK or later. RepoM itself does not load the MTP runtime to
consume the test events.

## Context

The context type enables you to create or load variables and add some custom scriban methods in order to render [Text](#text) or calculate [Predicats](#predicate).
Currenlty, RepoM supports the following types of context actions which can be added as item to the context.

- `evaluate-variable@1` A scriban template which, when evaluated, returns a value to be stored as variable.
- `evaluate-script@1` A scriban template which, when evaluated adds 'content' like variables or methods, to the current scriban context.
- `load-file@1` Loads a file (only `.env` or `.yaml`) and processes the content. An environment file is read and all environment variables are stored and accessable.
- `render-variable@1` Renders a scriban template and stores the outcomming text as variable.
- `set-variable@1` Sets a variable with static content.

## Text

Text is a scriban template for rendering textual content. These scriban templates can contain mixed content of text and scriban code blocks which are enclosed by `{{` and `}}`.

### Examples

For this example, the current repository branch name is `feature/abcdefghi` and the date is the 21st of december in 2023.

| Input | Output (string) |
|---|---|
| `static text` | static text |
| `static {{ 1 + 2 }} text` | static 3 text |
| `today is {{ date.now \| date.to_string "%Y-%m-%d" }}` | today is 2023-12-21 |
| `this is {{ 42 < 11 && true }}!` | this is false! |
| `Create PR ({{ repository.branch \| string.replace "feature/" "" \| string.truncate 4 ".." }})` |  Create PR abcd..  |

### Internals

Text uses the following scriban lexer and parser options:

<!-- snippet: DefaultLexerAndParserOptions_DefaultParserOptions -->
<a id='snippet-DefaultLexerAndParserOptions_DefaultParserOptions'></a>
```cs
public static readonly ParserOptions DefaultParserOptions = new()
{
    ExpressionDepthLimit = 100,
    LiquidFunctionsToScriban = false,
    ParseFloatAsDecimal = default,
};
```
<sup><a href='/src/RepoM.ActionMenu.Core/Model/Lexers.cs#L24-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-DefaultLexerAndParserOptions_DefaultParserOptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: DefaultLexerAndParserOptions_MixedLexer -->
<a id='snippet-DefaultLexerAndParserOptions_MixedLexer'></a>
```cs
public static readonly LexerOptions MixedLexer = new()
{
    FrontMatterMarker = LexerOptions.DefaultFrontMatterMarker,
    Lang = ScriptLang.Default,
    Mode = ScriptMode.Default,
};
```
<sup><a href='/src/RepoM.ActionMenu.Core/Model/Lexers.cs#L15-L22' title='Snippet source file'>snippet source</a> | <a href='#snippet-DefaultLexerAndParserOptions_MixedLexer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

## Predicate

A predicate is a scriban expression resulting in a boolean. Beause it is an expression, RepoM uses the pure scripting mode of scriban (`ScriptOnly` lexer mode) without templating (`{{` and `}}`). In other words, a Predicate is not about rendering text but evaluating a boolean expression.

### Examples

| Input | Output (boolean) |
|---|---|
| `true` | true |
| `false` | false |
| `1` | true |
| `0` | false |
| `1 == 2` | false |
| `a = [1, 2, 3]; a.size > 10` | false |
| `file.file_exists(repository.path + "\readme.md")` | true or false depending if file exists |

### Internals

Predicate uses the following scriban lexer and parser options:

<!-- snippet: DefaultLexerAndParserOptions_DefaultParserOptions -->
<a id='snippet-DefaultLexerAndParserOptions_DefaultParserOptions'></a>
```cs
public static readonly ParserOptions DefaultParserOptions = new()
{
    ExpressionDepthLimit = 100,
    LiquidFunctionsToScriban = false,
    ParseFloatAsDecimal = default,
};
```
<sup><a href='/src/RepoM.ActionMenu.Core/Model/Lexers.cs#L24-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-DefaultLexerAndParserOptions_DefaultParserOptions' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: DefaultLexerAndParserOptions_ScriptOnlyLexer -->
<a id='snippet-DefaultLexerAndParserOptions_ScriptOnlyLexer'></a>
```cs
public static readonly LexerOptions ScriptOnlyLexer = new()
{
    Lang = ScriptLang.Default, 
    Mode = ScriptMode.ScriptOnly,
};
```
<sup><a href='/src/RepoM.ActionMenu.Core/Model/Lexers.cs#L7-L13' title='Snippet source file'>snippet source</a> | <a href='#snippet-DefaultLexerAndParserOptions_ScriptOnlyLexer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->
