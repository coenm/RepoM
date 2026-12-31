namespace RepoM.MtpReporter;

// Structured fields are optional additions to schema version 1 so older readers keep working.
internal sealed record TestEvent(int Version, string Id, string Name, string State, string? Details)
{
    public const string DIRECTORY_VARIABLE = "REPOM_TEST_EVENTS_DIRECTORY";
    public const int SCHEMA_VERSION = 1;

    public string? Module { get; init; }

    public string? DisplayName { get; init; }

    public string? Namespace { get; init; }

    public string? TypeName { get; init; }

    public string? MethodName { get; init; }

    public double? DurationMs { get; init; }

    public string? Message { get; init; }

    public string? StackTrace { get; init; }

    public string? StandardOutput { get; init; }

    public string? StandardError { get; init; }
}
