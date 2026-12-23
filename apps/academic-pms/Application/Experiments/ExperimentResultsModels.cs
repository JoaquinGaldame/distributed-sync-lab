using System.Text.Json;

namespace AcademicPms.Application.Experiments;

public sealed record EvidenceIssue(string File, string Code, string Message, long? Line = null);
public sealed record EvidenceFile(string Name, bool Exists, long? Size, string? Revision);
public sealed record ExperimentRunDetail(string RunKey, JsonElement? Run, JsonElement? Metrics,
    EvidenceFile[] Evidence, EvidenceIssue[] Issues);
public sealed record ExperimentRunSummary(string RunKey, string? Id, string? Strategy, string? Scenario,
    string? Status, string? CreatedAtUtc, int? SampleCount, int? PhaseCount, bool MetricsAvailable,
    EvidenceFile[] Evidence, EvidenceIssue[] Issues, string Processing = "ready");
public sealed record ExperimentCatalogPage(ExperimentRunSummary[] Items, int Page, int Limit, bool HasMore,
    EvidenceIssue[] Issues);
public sealed record ExperimentOverview(string RunKey, JsonElement? Run, JsonElement? Metrics,
    int SampleCount, int PhaseCount, int OperationCount, string Revision, object Processing,
    EvidenceFile[] Evidence, EvidenceIssue[] Issues);
public sealed record ExperimentCollectionQuery(string? Cursor = null, int Limit = 50, int? Phase = null,
    string? PropertyId = null, string? Destination = null, string? Outcome = null, string? Search = null, string? Revision = null);
public sealed record ExperimentCollectionItem(long Index, JsonElement Data);
public sealed record ExperimentCollectionPage(ExperimentCollectionItem[] Items, string Revision,
    string? NextCursor, bool HasMore, long? Total, EvidenceIssue[] Issues);
public sealed record EvidenceLine(long Line, JsonElement Data);
public sealed record ExperimentEvidencePage(EvidenceLine[] Entries, EvidenceIssue[] Issues,
    long? NextAfterLine, bool HasMore, string FileRevision,
    string Continuation, int ScannedLines, int ValidRecords, int InvalidRecords);
public sealed record ObservationQuery(long AfterLine = 0, int Limit = 50, int? Phase = null,
    string? Destination = null, string? PropertyId = null, string State = "all",
    string Projection = "summary", bool ChangesOnly = false, string? Revision = null, string? Context = null);
public sealed record ObservationPage(EvidenceLine[] Entries, EvidenceIssue[] Issues,
    long? NextAfterLine, bool HasMore, string FileRevision, string Continuation,
    int ScannedLines, int ValidRecords, int InvalidRecords, string? NextContext);
public sealed record ObservationLineResult(string Kind, long Line, string FileRevision,
    object? Data = null, int TotalTargets = 0, int TargetAfter = 0, bool HasMoreTargets = false,
    bool Excluded = false, string? RawText = null);

public sealed class ExperimentResultsException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}
