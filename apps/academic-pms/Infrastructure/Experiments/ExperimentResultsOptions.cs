namespace AcademicPms.Infrastructure.Experiments;

public sealed class ExperimentResultsOptions
{
    public string? RootPath { get; set; }
    public long MaxJsonBytes { get; set; } = 8 * 1024 * 1024;
    public long MaxJsonlBytes { get; set; } = 128 * 1024 * 1024;
    public int MaxScanLines { get; set; } = 10000;
}
