namespace AcademicPms.Domain;

/// <summary>
/// A resource managed by Academic PMS. A property can be reservable itself or
/// contain explicitly configured child resources. Imports do not fabricate
/// resource rows when the source has no such information.
/// </summary>
public sealed class PropertyResource
{
    public Guid Id { get; set; }
    public string PropertyId { get; set; } = "";
    public Guid? ParentResourceId { get; set; }
    public string ResourceKey { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsReservable { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>A PMS reservation and its agreed commercial snapshot.</summary>
public sealed class Reservation
{
    public Guid Id { get; set; }
    public string PropertyId { get; set; } = "";
    public Guid? ResourceId { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }
    public string Status { get; set; } = "Requested";
    public int GuestCount { get; set; }
    public decimal? AgreedAmount { get; set; }
    public string? CurrencyCode { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? ScenarioKey { get; set; }
}

/// <summary>A PMS-managed maintenance job affecting a property or resource.</summary>
public sealed class MaintenanceOrder
{
    public Guid Id { get; set; }
    public string PropertyId { get; set; } = "";
    public Guid? ResourceId { get; set; }
    public string Title { get; set; } = "";
    public string Status { get; set; } = "Scheduled";
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? ScenarioKey { get; set; }
}

/// <summary>
/// A price defined by Academic PMS for a date range. This is independent of
/// the unqualified amount imported into properties.price from the source data.
/// </summary>
public sealed class PmsRate
{
    public Guid Id { get; set; }
    public string PropertyId { get; set; } = "";
    public Guid? ResourceId { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }
    public decimal NightlyAmount { get; set; }
    public string CurrencyCode { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string? ScenarioKey { get; set; }
}

/// <summary>
/// Records why a generated PMS fixture exists. ScenarioKey is stable and
/// unique so reapplying a scenario can be idempotent.
/// </summary>
public sealed class ExperimentalDataProvenance
{
    public long Id { get; set; }
    public string ScenarioKey { get; set; } = "";
    public string RuleVersion { get; set; } = "";
    public string Seed { get; set; } = "";
    public string SourceSnapshot { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string EntityId { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// Logical publication command and its known outcome. Technical delivery
/// attempts remain owned by the synchronization strategy.
/// </summary>
public sealed class PublicationOperation
{
    public long Id { get; set; }
    public string PropertyId { get; set; } = "";
    public long ChannelId { get; set; }
    public Guid OperationId { get; set; }
    public long Sequence { get; set; }
    public string Operation { get; set; } = "";
    public string Status { get; set; } = "Requested";
    public string? ObservedState { get; set; }
    public string? ExternalPropertyId { get; set; }
    public string? ResultCode { get; set; }
    public string? ResultMessage { get; set; }
    public DateTime RequestedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

/// <summary>Ordered changes to PMS availability or pricing state.</summary>
public sealed class OperationalChange
{
    public long Sequence { get; set; }
    public Guid EventId { get; set; }
    public string PropertyId { get; set; } = "";
    public Guid? ResourceId { get; set; }
    public string ChangeKind { get; set; } = "";
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }
    public DateTime OccurredAt { get; set; }
}
