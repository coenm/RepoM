namespace RepoM.MtpReporter;

internal sealed record TestEvent(int Version, string Id, string Name, string State, string? Details)
{
    public const string DIRECTORY_VARIABLE = "REPOM_TEST_EVENTS_DIRECTORY";
    public const int SCHEMA_VERSION = 1;
}
