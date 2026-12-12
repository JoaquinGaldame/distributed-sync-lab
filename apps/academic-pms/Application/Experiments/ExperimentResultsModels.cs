using System.Text.Json;

namespace AcademicPms.Application.Experiments;

public sealed record EvidenceIssue(string File, string Code, string Message, long? Line = null);
public sealed record EvidenceFile(string Name, bool Exists, long? Size, string? Revision);
public sealed record ExperimentRunDetail(string RunKey, JsonElement? Run, JsonElement? Metrics,
    EvidenceFile[] Evidence, EvidenceIssue[] Issues);
public sealed record ExperimentRunSummary(string RunKey, string? Id, string? Strategy, string? Scenario,
    string? Status, string? CreatedAtUtc, int? SampleCount, int? PhaseCount, bool MetricsAvailable,
    EvidenceFile[] Evidence, EvidenceIssue[] Issues);
public sealed record ExperimentCatalogPage(ExperimentRunSummary[] Items, int Page, int Limit, bool HasMore,
    EvidenceIssue[] Issues);
public sealed record EvidenceLine(long Line, JsonElement Data);
public sealed record ExperimentEvidencePage(EvidenceLine[] Entries, EvidenceIssue[] Issues,
    long? NextAfterLine, bool HasMore, string FileRevision,
    string Continuation, int ScannedLines, int ValidRecords, int InvalidRecords);

public sealed class ExperimentResultsException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}
