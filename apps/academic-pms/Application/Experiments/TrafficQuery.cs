namespace AcademicPms.Application.Experiments;

// Optional projection keeps the historical raw /traffic contract available.
public sealed record TrafficQuery
{
    public string? Projection { get; init; }
    public long AfterLine { get; init; }
    public int Limit { get; init; } = 50;
    public string? Revision { get; init; }
    public string? RequestId { get; init; }
    public string? Destination { get; init; }
    public string? Method { get; init; }
    public string? Path { get; init; }
    public string? Status { get; init; }
    public string? Event { get; init; }
    public string? FaultId { get; init; }
    public bool FaultsOnly { get; init; }
    public bool AppliedOnly { get; init; }
    public bool ErrorsOnly { get; init; }
    public bool IncompleteOnly { get; init; }
}
