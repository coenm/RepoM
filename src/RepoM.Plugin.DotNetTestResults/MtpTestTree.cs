namespace RepoM.Plugin.DotNetTestResults;

using System;
using System.Collections.Generic;
using System.Linq;

internal enum MtpTestOutcome
{
    Pending,
    Running,
    Passed,
    Skipped,
    Failed,
}

internal enum MtpTestNodeKind
{
    Module,
    Namespace,
    Type,
    Method,
    Test,
}

internal readonly record struct MtpTestCounts(int Passed, int Failed, int Skipped, int Running, int Pending)
{
    public int Total => Passed + Failed + Skipped + Running + Pending;

    public int Completed => Passed + Failed + Skipped;

    public static MtpTestCounts For(MtpTestOutcome outcome) => outcome switch
    {
        MtpTestOutcome.Passed => new(1, 0, 0, 0, 0),
        MtpTestOutcome.Failed => new(0, 1, 0, 0, 0),
        MtpTestOutcome.Skipped => new(0, 0, 1, 0, 0),
        MtpTestOutcome.Running => new(0, 0, 0, 1, 0),
        _ => new(0, 0, 0, 0, 1),
    };

    public static MtpTestCounts operator +(MtpTestCounts left, MtpTestCounts right)
        => new(left.Passed + right.Passed, left.Failed + right.Failed, left.Skipped + right.Skipped,
            left.Running + right.Running, left.Pending + right.Pending);
}

/// <summary>A node in the ReSharper-style "project / namespace / class / test" result tree.</summary>
internal sealed class MtpTestNode
{
    public MtpTestNode(string key, string label, MtpTestNodeKind kind, MtpTestResult? test = null)
    {
        Key = key;
        Label = label;
        Kind = kind;
        Test = test;
    }

    public string Key { get; }

    public string Label { get; }

    public MtpTestNodeKind Kind { get; }

    public MtpTestResult? Test { get; }

    public List<MtpTestNode> Children { get; } = [];

    public MtpTestCounts Counts { get; private set; }

    public MtpTestOutcome Outcome { get; private set; }

    public TimeSpan? Duration { get; private set; }

    public string FullName => Test is null ? Label : MtpTestTree.FullName(Test);

    public IEnumerable<MtpTestNode> Tests()
        => Test is not null ? [this,] : Children.SelectMany(child => child.Tests());

    internal void Aggregate()
    {
        if (Test is not null)
        {
            Outcome = MtpTestTree.Classify(Test.State);
            Counts = MtpTestCounts.For(Outcome);
            Duration = Test.Duration;
            return;
        }

        var counts = default(MtpTestCounts);
        TimeSpan? duration = null;
        foreach (var child in Children)
        {
            child.Aggregate();
            counts += child.Counts;
            if (child.Duration is { } elapsed)
            {
                duration = (duration ?? TimeSpan.Zero) + elapsed;
            }
        }

        Counts = counts;
        Duration = duration;
        Outcome = counts switch
        {
            { Failed: > 0, } => MtpTestOutcome.Failed,
            { Running: > 0, } => MtpTestOutcome.Running,
            { Pending: > 0, } when counts.Completed > 0 => MtpTestOutcome.Running,
            { Pending: > 0, } => MtpTestOutcome.Pending,
            { Passed: > 0, } => MtpTestOutcome.Passed,
            _ => MtpTestOutcome.Skipped,
        };
    }
}

internal static class MtpTestTree
{
    private const string MODULE_SEPARATOR = " / ";

    public static MtpTestOutcome Classify(string state) => state switch
    {
        "Passed" or "PassedButRunAborted" or "Completed" or "Warning" => MtpTestOutcome.Passed,
        "Failed" or "Error" or "Timeout" or "Aborted" or "Disconnected" => MtpTestOutcome.Failed,
        "Skipped" or "NotExecuted" or "Inconclusive" or "NotRunnable" => MtpTestOutcome.Skipped,
        "Running" or "InProgress" => MtpTestOutcome.Running,
        _ => MtpTestOutcome.Pending,
    };

    public static IReadOnlyList<MtpTestNode> Build(IEnumerable<MtpTestResult> tests)
    {
        var roots = new List<MtpTestNode>();
        foreach (var module in tests.GroupBy(ModuleOf, StringComparer.OrdinalIgnoreCase).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
        {
            var moduleNode = new MtpTestNode("m:" + module.Key, module.Key, MtpTestNodeKind.Module);
            foreach (var ns in module.GroupBy(test => test.Namespace ?? "", StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
            {
                var nsNode = ns.Key.Length == 0
                    ? moduleNode
                    : Add(moduleNode, new MtpTestNode($"{moduleNode.Key}/n:{ns.Key}", ns.Key, MtpTestNodeKind.Namespace));
                foreach (var type in ns.GroupBy(test => test.TypeName ?? "", StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var typeNode = type.Key.Length == 0
                        ? nsNode
                        : Add(nsNode, new MtpTestNode($"{nsNode.Key}/t:{type.Key}", type.Key, MtpTestNodeKind.Type));
                    AddTests(typeNode, type);
                }
            }

            moduleNode.Aggregate();
            roots.Add(moduleNode);
        }

        return roots;
    }

    public static string FullName(MtpTestResult test)
    {
        var label = LabelOf(test);
        var type = string.Join('.', new[] { test.Namespace, test.TypeName, }.Where(part => !string.IsNullOrEmpty(part)));
        return type.Length == 0 ? label : $"{type}.{label}";
    }

    private static void AddTests(MtpTestNode parent, IEnumerable<MtpTestResult> tests)
    {
        var groups = tests
            .GroupBy(test => test.MethodName ?? "", StringComparer.Ordinal)
            .SelectMany(method => method.Key.Length > 0 && method.Skip(1).Any()
                ? [(Label: method.Key, Tests: method.ToArray()),]
                : method.Select(test => (Label: LabelOf(test), Tests: new[] { test, })))
            .OrderBy(group => group.Label, StringComparer.OrdinalIgnoreCase);
        foreach (var (label, items) in groups)
        {
            // Data-driven tests (theories) share one method; group their cases like ReSharper does.
            var target = items.Length > 1
                ? Add(parent, new MtpTestNode($"{parent.Key}/f:{label}", label, MtpTestNodeKind.Method))
                : parent;

            foreach (var test in items.OrderBy(LabelOf, StringComparer.OrdinalIgnoreCase))
            {
                Add(target, new MtpTestNode($"{target.Key}/x:{test.Id ?? test.Name}", LabelOf(test), MtpTestNodeKind.Test, test));
            }
        }
    }

    private static MtpTestNode Add(MtpTestNode parent, MtpTestNode child)
    {
        parent.Children.Add(child);
        return child;
    }

    private static string ModuleOf(MtpTestResult test)
    {
        if (!string.IsNullOrWhiteSpace(test.Module))
        {
            return test.Module;
        }

        int separator = test.Name.IndexOf(MODULE_SEPARATOR, StringComparison.Ordinal);
        return separator > 0 ? test.Name[..separator] : "Tests";
    }

    private static string LabelOf(MtpTestResult test)
    {
        var label = test.DisplayName;
        if (string.IsNullOrWhiteSpace(label))
        {
            label = test.Name;
            int separator = label.IndexOf(MODULE_SEPARATOR, StringComparison.Ordinal);
            if (test.Module is null && separator > 0)
            {
                label = label[(separator + MODULE_SEPARATOR.Length)..];
            }
            else if (test.Module is not null && label.StartsWith(test.Module + MODULE_SEPARATOR, StringComparison.Ordinal))
            {
                label = label[(test.Module.Length + MODULE_SEPARATOR.Length)..];
            }
        }

        // Frameworks such as xUnit prefix display names with the declaring type; the tree already shows it.
        if (!string.IsNullOrEmpty(test.TypeName))
        {
            var type = string.IsNullOrEmpty(test.Namespace) ? test.TypeName : $"{test.Namespace}.{test.TypeName}";
            foreach (var prefix in new[] { type + ".", test.TypeName + ".", })
            {
                if (label.Length > prefix.Length && label.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return label[prefix.Length..];
                }
            }
        }

        return label;
    }
}
