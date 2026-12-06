using System.ComponentModel.DataAnnotations;

namespace AcademicPms.Api.Models;

public class PublicationCatalogQuery
{
    [Range(1, int.MaxValue)]
    public int Page { get; set; } = 1;

    [Range(1, ReadPage.MaxLimit)]
    public int Limit { get; set; } = 25;

    [StringLength(255)]
    public string? Search { get; set; }

    [StringLength(50)]
    public string? PropertyId { get; set; }

    [Range(1L, long.MaxValue)]
    public long? ChannelId { get; set; }
}

public sealed class PublicationListQuery : PublicationCatalogQuery
{
    public bool? Published { get; set; }
}

public sealed class PublicationOperationListQuery : PublicationCatalogQuery, IValidatableObject
{
    [RegularExpression("^(Publish|Close|Open|Remove)$")]
    public string? Operation { get; set; }

    [RegularExpression("^(Requested|Succeeded|Failed|OutcomeUnknown)$")]
    public string? Status { get; set; }

    public DateOnly? From { get; set; }
    public DateOnly? Until { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (From.HasValue != Until.HasValue || From >= Until)
            yield return new ValidationResult("Indicá ambas fechas y asegurate de que from sea anterior a until.",
                [nameof(From), nameof(Until)]);
    }
}

public sealed record PublicationCatalogPage<T>(
    IReadOnlyList<T> Items, int Page, int PageSize, int TotalItems, int TotalPages);

public sealed record PublicationCatalogItem(
    string PropertyId, string PropertyName, long ChannelId, string ChannelName, string ChannelCode,
    bool ChannelIsEnabled, string? ExternalPropertyId, bool Published, DateTime CreatedAt, DateTime UpdatedAt);

public sealed record PublicationOperationCatalogItem(
    string PropertyId, string PropertyName, long ChannelId, string ChannelName, string ChannelCode,
    Guid OperationId, long Sequence, string Operation, string Status, string? ObservedState,
    string? ExternalPropertyId, string? ResultCode, string? ResultMessage, DateTime RequestedAt, DateTime? CompletedAt);
