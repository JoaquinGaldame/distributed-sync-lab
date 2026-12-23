namespace AcademicPms.Infrastructure.Experiments;

public sealed class ExperimentResultsOptions
{
    public string? RootPath { get; set; }
    public long MaxJsonBytes { get; set; } = 8 * 1024 * 1024;
    public long MaxJsonlBytes { get; set; } = 128 * 1024 * 1024;
    public int MaxScanLines { get; set; } = 10000;
    public string CachePath { get; set; } = ".cache/experiments";
    public long MaxCacheBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    public int MaxRecordBytes { get; set; } = 4 * 1024 * 1024;
    public int MaxTokenBytes { get; set; } = 1024 * 1024;
    public int MaxResponseBytes { get; set; } = 1024 * 1024;
    public int MaxDepth { get; set; } = 64;
    public int MaxPendingBuilds { get; set; } = 100;
}
