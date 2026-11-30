using IntegrationsCore.Contracts;

namespace IntegrationsCore.Source;

public sealed record PmsContent(
    string PropertyId, long Version, long? ChangeSequence, Guid? ChangeEventId,
    string Name, string? RoomType, string? Neighbourhood, decimal? Latitude,
    decimal? Longitude, int? MinimumNights);

public sealed record PmsResource(Guid Id, string Key, string Name);
public sealed record PmsRate(Guid Id, Guid? ResourceId, DateOnly From, DateOnly Until, decimal Amount, string CurrencyCode);
public sealed record ObservedCalendarDay(DateOnly Date, bool IsAvailable);

public sealed record PmsPublication(
    PublicationKey Key, string ChannelCode, bool ChannelEnabled,
    bool? DesiredPublished, string? ExternalPropertyId);

public sealed record PmsPublicationCommand(
    PublicationKey Publication, Guid OperationId, long Sequence, PublicationIntent Intent,
    string Status, string? ObservedState, string? ReportedExternalId);

public sealed record PmsSnapshot(
    PmsContent Content, PmsPublication Publication, DateWindow Window,
    IReadOnlyList<PmsResource> ReservableResources, IReadOnlyList<PmsRate> Rates,
    IReadOnlyList<ObservedCalendarDay> Observations);

public sealed record PmsCalendarSources(PmsSnapshot OtaA, PmsSnapshot OtaB);

public sealed record PmsReadResult<T>(T? Value, IntegrationIssue? Issue) where T : class;
