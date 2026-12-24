# Testing

Prefer AwesomeAssertions for unit test assertions over xUnit.Assert or TUnit.Assert.
Every test must include at least one explicit assertion, including asynchronous tests, to satisfy Sonar rule csharpsquid:S2699.

All test projects use xUnit v3 with Microsoft Testing Platform. Run the solution with `dotnet test --solution RepoM.slnx`, or a project with `dotnet test --project tests\SystemTests\SystemTests.csproj --report-trx`. Use `--filter-class`, `--filter-method`, or `--filter-trait` for filtered runs, not VSTest's `--filter`. Coverage uses Coverlet.MTP with `--coverlet`.
Keep xUnit v3 packages on version 3.2.2 while using Meziantou.Xunit.v3.ParallelTestFramework 1.0.6; its runner is not compatible with xUnit package version 4.x. The local EasyTestFile.Xunit project uses xUnit's test context and retains the EasyTestFile 2.1.10 core and embedded resources.

# Synchronization

Use `System.Threading.Lock` for dedicated synchronization locks and lock the typed instance directly. Retain object-based locking when interoperability with an external monitor or `Monitor.Wait`/`Pulse` is required.
