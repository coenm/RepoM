namespace RepoM.Plugin.DotNetTestResults.Tests;

using System;
using System.Linq;
using AwesomeAssertions;
using Xunit;

public class MtpTestTreeTests
{
    [Fact]
    public void Build_GroupsByProjectNamespaceClassAndTheoryMethodLikeReSharper()
    {
        MtpTestResult Test(string id, string display, string state, string method, double ms, string type = "CalculatorTests")
            => new($"My.Tests / {display}", state, null)
            {
                Id = id, Module = "My.Tests", DisplayName = display, Namespace = "My.Tests.Math", TypeName = type,
                MethodName = method, Duration = TimeSpan.FromMilliseconds(ms),
            };

        var roots = MtpTestTree.Build(
        [
            Test("1", "My.Tests.Math.CalculatorTests.Adds(a: 1)", "Passed", "Adds", 10),
            Test("2", "My.Tests.Math.CalculatorTests.Adds(a: 2)", "Failed", "Adds", 20),
            Test("3", "My.Tests.Math.CalculatorTests.Divides", "Skipped", "Divides", 5),
            Test("4", "Subtracts", "Running", "Subtracts", 0, type: "OtherTests"),
        ]);

        var module = roots.Should().ContainSingle().Which;
        module.Label.Should().Be("My.Tests");
        module.Counts.Should().Be(new MtpTestCounts(Passed: 1, Failed: 1, Skipped: 1, Running: 1, Pending: 0));
        module.Outcome.Should().Be(MtpTestOutcome.Failed);
        module.Duration.Should().Be(TimeSpan.FromMilliseconds(35));

        var ns = module.Children.Should().ContainSingle().Which;
        ns.Kind.Should().Be(MtpTestNodeKind.Namespace);
        ns.Children.Select(type => type.Label).Should().Equal("CalculatorTests", "OtherTests");
        ns.Children[1].Outcome.Should().Be(MtpTestOutcome.Running);

        var calculator = ns.Children[0];
        calculator.Children.Select(child => (child.Kind, child.Label)).Should().Equal(
            (MtpTestNodeKind.Method, "Adds"),
            (MtpTestNodeKind.Test, "Divides"));
        calculator.Children[0].Children.Select(test => test.Label).Should().Equal("Adds(a: 1)", "Adds(a: 2)");
        calculator.Children[0].Outcome.Should().Be(MtpTestOutcome.Failed);
        calculator.Children[1].FullName.Should().Be("My.Tests.Math.CalculatorTests.Divides");
    }

    [Fact]
    public void Build_FallsBackToModulePrefixWhenTheReporterProvidesNoStructure()
    {
        var roots = MtpTestTree.Build(
        [
            new MtpTestResult("ModuleA / First", "Passed", null) { Id = "1", },
            new MtpTestResult("ModuleA / Second", "Discovered", null) { Id = "2", },
            new MtpTestResult("Unstructured", "Error", "boom"),
        ]);

        roots.Select(root => root.Label).Should().Equal("ModuleA", "Tests");
        roots[0].Children.Select(test => test.Label).Should().Equal("First", "Second");
        roots[0].Outcome.Should().Be(MtpTestOutcome.Running, "some tests completed while others still have to run");
        roots[1].Children.Should().ContainSingle().Which.Outcome.Should().Be(MtpTestOutcome.Failed);
    }
}
