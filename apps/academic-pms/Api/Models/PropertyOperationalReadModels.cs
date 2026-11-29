using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace AcademicPms.Api.Models;

public sealed record ReadPageResponse<T>(IReadOnlyList<T> Items, string? NextAfter, bool HasMore);

internal static class ReadPage
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;

    public static async Task<ReadPageResponse<T>> ReadAsync<T>(
        IQueryable<T> query, int limit, Func<T, string> cursor, CancellationToken ct)
    {
        var items = await query.Take(limit + 1).ToListAsync(ct);
        var hasMore = items.Count > limit;
        if (hasMore)
            items.RemoveAt(limit);

        return new(items, items.Count == 0 ? null : cursor(items[^1]), hasMore);
    }
}

public sealed class OperationalDatePageQuery : IValidatableObject
{
    public DateOnly? From { get; set; }
    public DateOnly? Until { get; set; }
    public Guid? After { get; set; }

    [Range(1, ReadPage.MaxLimit)]
    public int Limit { get; set; } = ReadPage.DefaultLimit;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (From.HasValue != Until.HasValue || From >= Until)
            yield return new ValidationResult("Indicá ambas fechas y asegurate de que from sea anterior a until.",
                [nameof(From), nameof(Until)]);
    }
}

public sealed record PropertyListItem(string Id, string Name, string? Neighbourhood, string? RoomType);

public sealed record PropertyCatalogPage(
    IReadOnlyList<PropertyListItem> Items, int Page, int PageSize, int TotalItems, int TotalPages);

public sealed record PropertyOperationalSummary(
    string PropertyId, string RuleVersion, string EvaluationStatus, string? EvaluationOutcome,
    DateTime? EvaluatedAt, int ResourceCount, int RateCount, int ReservationCount, int MaintenanceOrderCount);

public sealed record PropertyResourceRead(
    Guid Id, Guid? ParentResourceId, string ResourceKey, string Name, bool IsReservable, bool IsActive,
    DateTime CreatedAt, bool IsSynthetic);

public sealed record PropertyRateRead(
    Guid Id, Guid? ResourceId, DateOnly StartsOn, DateOnly EndsOn, decimal NightlyAmount,
    string CurrencyCode, DateTime CreatedAt, bool IsSynthetic, string? ScenarioKey);

public sealed record PropertyReservationRead(
    Guid Id, Guid? ResourceId, DateOnly StartsOn, DateOnly EndsOn, string Status, int GuestCount,
    decimal? AgreedAmount, string? CurrencyCode, DateTime CreatedAt, bool IsSynthetic, string? ScenarioKey);

public sealed record PropertyMaintenanceOrderRead(
    Guid Id, Guid? ResourceId, DateOnly StartsOn, DateOnly EndsOn, string Title, string Status,
    DateTime CreatedAt, bool IsSynthetic, string? ScenarioKey);

public sealed record ObservedCalendarDay(DateOnly Date, string Status, int? MinimumNights, int? MaximumNights);

public sealed record PropertyObservedCalendar(
    string PropertyId, DateOnly From, DateOnly Until, IReadOnlyList<ObservedCalendarDay> Items);

public sealed record PropertyOperationalChangeRead(
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] long Sequence,
    Guid EventId, Guid? ResourceId, string ChangeKind, DateOnly StartsOn, DateOnly EndsOn,
    DateTime OccurredAt, bool IsSynthetic);

public sealed record PropertyExperimentalProvenanceRead(
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] long Id,
    string ScenarioKey, string RuleVersion, string Seed, string SourceSnapshot, string EntityType,
    string EntityId, DateTime CreatedAt);
