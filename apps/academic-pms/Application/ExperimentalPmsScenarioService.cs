using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using AcademicPms.Domain;
using AcademicPms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademicPms.Application;

public sealed record ExperimentalScenarioResult(
    string RuleVersion,
    int PropertiesConsidered,
    int CalendarSnapshotEventsAdded,
    int ResourcesCreated,
    int RatesCreated,
    int ReservationsCreated,
    int MaintenanceOrdersCreated,
    int PropertiesWithoutUsableCalendar,
    int TotalImportedProperties,
    int PendingAtStart,
    int PendingRemaining,
    int BatchesCommitted,
    int PropertiesWithoutCalendar,
    int PropertiesWithoutAvailableDates,
    int PropertiesWithoutSuitableStay);

public sealed record ExperimentalScenarioStatus(
    string RuleVersion,
    int TotalImportedProperties,
    int EvaluatedProperties,
    int PendingProperties,
    int PropertiesNotEvaluated,
    int PropertiesPendingReevaluation,
    int PropertiesWithoutCalendar,
    int PropertiesWithoutAvailableDates,
    int PropertiesWithoutSuitableStay);

internal sealed class ScenarioPropertyEvaluation
{
    public required string PropertyId { get; init; }
    public bool IsImported { get; init; }
    public string? Outcome { get; init; }
    public DateTime? EvaluatedAt { get; init; }
    public ScenarioPendingReason? PendingReason { get; init; }
}

internal enum ScenarioPendingReason { NotEvaluated, CalendarArrived }

internal sealed class ExperimentalScenarioConflictException(string message) : Exception(message);

/// <summary>
/// Generates a repeatable PMS scenario from the imported snapshot, committing one batch at a time.
/// </summary>
public sealed class ExperimentalPmsScenarioService(PmsDbContext db)
{
    public const string RuleVersion = "academic-pms-scenario-v1";
    public const int DefaultBatchSize = 5_000;
    private const int CalendarReadSize = 250;
    private const long ScenarioLockKey = 0x41434144504D5301;
    private const string Seed = "academic-pms-scenario-seed-2026-01";
    private const string Completed = "ScenarioPropertyEvaluated";
    private const string WithoutCalendar = "ScenarioPropertyWithoutCalendar";
    private const string WithoutAvailableDates = "ScenarioPropertyWithoutAvailableDates";
    private const string WithoutSuitableStay = "ScenarioPropertyWithoutSuitableStay";
    private const string SourceSnapshot =
        "Inside Airbnb Buenos Aires 2026-06-29; listings sha256 845472c69e282ba85caf651c918701f0ae81b86e123b238f1eec8ef176e28a00; calendar sha256 610564cebd7c2224006ebc7d4d090c8949aa3fd1c299e41134113050a2ef5d38";

    private static readonly string CompletionPrefix =
        $"{RuleVersion}:evaluated:{StableGuid(SourceSnapshot):N}:";

    internal IQueryable<ScenarioPropertyEvaluation> PropertyEvaluations() =>
        from property in db.Properties.AsNoTracking()
        join evaluation in db.ExperimentalDataProvenance.AsNoTracking()
            on CompletionPrefix + property.Id equals evaluation.ScenarioKey into evaluations
        from evaluation in evaluations.DefaultIfEmpty()
        select new ScenarioPropertyEvaluation
        {
            PropertyId = property.Id,
            IsImported = property.SourceListingId != null && property.Id == property.SourceListingId,
            Outcome = evaluation == null ? null : evaluation.EntityType,
            EvaluatedAt = evaluation == null ? null : evaluation.CreatedAt,
            PendingReason = evaluation == null ? ScenarioPendingReason.NotEvaluated
                : evaluation.EntityType == WithoutCalendar && db.CalendarDays.Any(day => day.PropertyId == property.Id)
                    ? ScenarioPendingReason.CalendarArrived
                    : null
        };

    public async Task<ExperimentalScenarioStatus> GetStatusAsync(CancellationToken ct)
    {
        var counts = await PropertyEvaluations()
            .Where(x => x.IsImported)
            .GroupBy(x => new { x.Outcome, x.PendingReason })
            .Select(g => new { g.Key.Outcome, g.Key.PendingReason, Count = g.Count() })
            .ToListAsync(ct);

        var total = counts.Sum(x => x.Count);
        var notEvaluated = counts.Where(x => x.PendingReason == ScenarioPendingReason.NotEvaluated).Sum(x => x.Count);
        var needsReevaluation = counts.Where(x => x.PendingReason == ScenarioPendingReason.CalendarArrived).Sum(x => x.Count);
        var pending = notEvaluated + needsReevaluation;

        int CountOutcome(string outcome) => counts.Where(x => x.PendingReason is null && x.Outcome == outcome)
            .Sum(x => x.Count);

        return new(RuleVersion, total, total - pending, pending, notEvaluated, needsReevaluation,
            CountOutcome(WithoutCalendar), CountOutcome(WithoutAvailableDates), CountOutcome(WithoutSuitableStay));
    }

    public async Task<ExperimentalScenarioResult> InitializeAsync(
        int batchSize, int? maxProperties, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        if (maxProperties is int maximum)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);

        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            // A session lock spans commits and prevents competing runs across PMS instances.
            var acquired = await db.Database.SqlQuery<bool>(
                $"""SELECT pg_try_advisory_lock({ScenarioLockKey}) AS "Value" """).SingleAsync(ct);
            if (!acquired)
                throw new ExperimentalScenarioConflictException("Ya hay una inicialización del escenario en curso.");

            try
            {
                return await InitializePendingAsync(batchSize, maxProperties, ct);
            }
            finally
            {
                await db.Database.SqlQuery<bool>(
                    $"""SELECT pg_advisory_unlock({ScenarioLockKey}) AS "Value" """).SingleAsync(CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<ExperimentalScenarioResult> InitializePendingAsync(
        int batchSize, int? maxProperties, CancellationToken ct)
    {
        // The importer sets both identity fields to the Inside Airbnb listing ID.
        var imported = await PropertyEvaluations()
            .Where(x => x.IsImported)
            .OrderBy(x => x.PropertyId)
            .ToListAsync(ct);

        if (imported.Count == 0)
            throw new ExperimentalScenarioConflictException("Primero se deben importar propiedades en Academic PMS.");

        var pending = imported
            .Select((evaluation, ordinal) => (evaluation, ordinal))
            .Where(x => x.evaluation.PendingReason != null)
            .Select(x => new ScenarioProperty(x.evaluation.PropertyId, x.ordinal,
                x.evaluation.PendingReason == ScenarioPendingReason.CalendarArrived))
            .ToArray();

        var counts = new ScenarioCounts();
        var propertiesProcessed = 0;
        var batchesCommitted = 0;
        foreach (var batch in pending.Take(maxProperties ?? pending.Length).Chunk(batchSize))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Limit materialization independently of the requested commit size.
            foreach (var page in batch.Chunk(CalendarReadSize))
            {
                await PreparePageAsync(page, counts, ct);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }

            await transaction.CommitAsync(ct);
            propertiesProcessed += batch.Length;
            batchesCommitted++;
        }

        return new(RuleVersion, propertiesProcessed, counts.CalendarEvents, counts.Resources, counts.Rates,
            counts.Reservations, counts.MaintenanceOrders, counts.WithoutCalendar + counts.WithoutAvailableDates,
            imported.Count, pending.Length, pending.Length - propertiesProcessed, batchesCommitted,
            counts.WithoutCalendar, counts.WithoutAvailableDates, counts.WithoutSuitableStay);
    }

    private async Task PreparePageAsync(
        ScenarioProperty[] properties, ScenarioCounts counts, CancellationToken ct)
    {
        var propertyIds = properties.Select(x => x.Id).ToArray();
        var resourceIds = properties.Select(x => StableGuid(ScenarioKey("resource", x.Id))).ToArray();
        var rateIds = properties.Select(x => StableGuid(ScenarioKey("rate", x.Id))).ToArray();
        var reservationIds = properties.Select(x => StableGuid(ScenarioKey("reservation", x.Id))).ToArray();
        var maintenanceIds = properties.Select(x => StableGuid(ScenarioKey("maintenance", x.Id))).ToArray();
        var calendarEventIds = propertyIds.Select(StableCalendarEventId).ToArray();
        var reevaluationKeys = properties.Where(x => x.NeedsReevaluation)
            .Select(x => CompletionPrefix + x.Id).ToArray();

        var existingResources = await db.PropertyResources
            .Where(x => resourceIds.Contains(x.Id)).Select(x => x.Id).ToHashSetAsync(ct);
        var existingRates = await db.PmsRates
            .Where(x => rateIds.Contains(x.Id)).Select(x => x.Id).ToHashSetAsync(ct);
        var existingReservations = await db.Reservations
            .Where(x => reservationIds.Contains(x.Id)).Select(x => x.Id).ToHashSetAsync(ct);
        var existingMaintenance = await db.MaintenanceOrders
            .Where(x => maintenanceIds.Contains(x.Id)).Select(x => x.Id).ToHashSetAsync(ct);
        var existingCalendarEvents = await db.OperationalChanges
            .Where(x => calendarEventIds.Contains(x.EventId)).Select(x => x.EventId).ToHashSetAsync(ct);
        var completionRows = await db.ExperimentalDataProvenance
            .Where(x => reevaluationKeys.Contains(x.ScenarioKey))
            .ToDictionaryAsync(x => x.EntityId, StringComparer.Ordinal, ct);
        var calendarRows = await db.CalendarDays.AsNoTracking()
            .Where(x => propertyIds.Contains(x.PropertyId))
            .OrderBy(x => x.Date)
            .ToListAsync(ct);
        var calendar = calendarRows.ToLookup(x => x.PropertyId, StringComparer.Ordinal);
        var now = DateTime.UtcNow;

        for (var index = 0; index < properties.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var property = properties[index];
            var days = calendar[property.Id].ToArray();
            var outcome = Evaluate();
            if (completionRows.TryGetValue(property.Id, out var completion))
            {
                completion.EntityType = outcome;
                completion.CreatedAt = now;
            }
            else
            {
                AddProvenance(CompletionPrefix + property.Id, outcome, property.Id, now);
            }

            string Evaluate()
            {
                if (days.Length == 0)
                {
                    counts.WithoutCalendar++;
                    return WithoutCalendar;
                }

                if (!existingCalendarEvents.Contains(calendarEventIds[index]))
                {
                    AddChange(property.Id, null, "CalendarSnapshotImported", days[0].Date,
                        days[^1].Date.AddDays(1), calendarEventIds[index], now);
                    counts.CalendarEvents++;
                }

                var resourceId = resourceIds[index];
                if (!existingResources.Contains(resourceId))
                {
                    db.PropertyResources.Add(new PropertyResource
                    {
                        Id = resourceId,
                        PropertyId = property.Id,
                        ResourceKey = "academic-pms-scenario-v1-primary",
                        Name = "Recurso reservable sintético",
                        IsReservable = true,
                        IsActive = true,
                        CreatedAt = now
                    });
                    AddProvenance(ScenarioKey("resource", property.Id), "PropertyResource", resourceId.ToString(), now);
                    counts.Resources++;
                }

                var firstAvailable = days.FirstOrDefault(x => x.IsAvailable);
                if (firstAvailable is null)
                {
                    counts.WithoutAvailableDates++;
                    return WithoutAvailableDates;
                }

                var amount = SyntheticAmount(property.Id);
                var rateId = rateIds[index];
                if (!existingRates.Contains(rateId))
                {
                    var rateEndsOn = firstAvailable.Date.AddDays(30);
                    db.PmsRates.Add(new PmsRate
                    {
                        Id = rateId,
                        PropertyId = property.Id,
                        ResourceId = resourceId,
                        StartsOn = firstAvailable.Date,
                        EndsOn = rateEndsOn,
                        NightlyAmount = amount,
                        CurrencyCode = "ARS",
                        CreatedAt = now,
                        ScenarioKey = ScenarioKey("rate", property.Id)
                    });
                    AddProvenance(ScenarioKey("rate", property.Id), "PmsRate", rateId.ToString(), now);
                    AddChange(property.Id, resourceId, "RateDefined", firstAvailable.Date,
                        rateEndsOn, StableGuid(ScenarioKey("rate-event", property.Id)), now);
                    counts.Rates++;
                }

                // Keep fixtures already generated by the original run even if cohort membership differed.
                var reservationId = reservationIds[index];
                var maintenanceId = maintenanceIds[index];
                if (existingReservations.Contains(reservationId) || existingMaintenance.Contains(maintenanceId))
                    return Completed;

                if (property.Ordinal % 4 == 0)
                {
                    var stay = FindAvailableStay(days);
                    if (stay is null)
                    {
                        counts.WithoutSuitableStay++;
                        return WithoutSuitableStay;
                    }

                    var (startsOn, endsOn) = stay.Value;
                    db.Reservations.Add(new Reservation
                    {
                        Id = reservationId,
                        PropertyId = property.Id,
                        ResourceId = resourceId,
                        StartsOn = startsOn,
                        EndsOn = endsOn,
                        Status = "Confirmed",
                        GuestCount = 2,
                        AgreedAmount = amount * (endsOn.DayNumber - startsOn.DayNumber),
                        CurrencyCode = "ARS",
                        CreatedAt = now,
                        ScenarioKey = ScenarioKey("reservation", property.Id)
                    });
                    AddProvenance(ScenarioKey("reservation", property.Id), "Reservation", reservationId.ToString(), now);
                    AddChange(property.Id, resourceId, "ReservationCreated", startsOn,
                        endsOn, StableGuid(ScenarioKey("reservation-event", property.Id)), now);
                    counts.Reservations++;
                }
                else if (property.Ordinal % 4 == 1)
                {
                    var endsOn = firstAvailable.Date.AddDays(1);
                    db.MaintenanceOrders.Add(new MaintenanceOrder
                    {
                        Id = maintenanceId,
                        PropertyId = property.Id,
                        ResourceId = resourceId,
                        Title = "Mantenimiento sintético del escenario",
                        Status = "Scheduled",
                        StartsOn = firstAvailable.Date,
                        EndsOn = endsOn,
                        CreatedAt = now,
                        ScenarioKey = ScenarioKey("maintenance", property.Id)
                    });
                    AddProvenance(ScenarioKey("maintenance", property.Id), "MaintenanceOrder", maintenanceId.ToString(), now);
                    AddChange(property.Id, resourceId, "MaintenanceScheduled", firstAvailable.Date,
                        endsOn, StableGuid(ScenarioKey("maintenance-event", property.Id)), now);
                    counts.MaintenanceOrders++;
                }

                return Completed;
            }
        }
    }

    private void AddProvenance(string scenarioKey, string entityType, string entityId, DateTime createdAt)
    {
        db.ExperimentalDataProvenance.Add(new ExperimentalDataProvenance
        {
            ScenarioKey = scenarioKey,
            RuleVersion = RuleVersion,
            Seed = Seed,
            SourceSnapshot = SourceSnapshot,
            EntityType = entityType,
            EntityId = entityId,
            CreatedAt = createdAt
        });
    }

    private void AddChange(string propertyId, Guid? resourceId, string kind, DateOnly startsOn, DateOnly endsOn,
        Guid eventId, DateTime occurredAt)
    {
        db.OperationalChanges.Add(new OperationalChange
        {
            EventId = eventId,
            PropertyId = propertyId,
            ResourceId = resourceId,
            ChangeKind = kind,
            StartsOn = startsOn,
            EndsOn = endsOn,
            OccurredAt = occurredAt
        });
    }

    private sealed record ScenarioProperty(string Id, int Ordinal, bool NeedsReevaluation);

    private sealed class ScenarioCounts
    {
        public int CalendarEvents { get; set; }
        public int Resources { get; set; }
        public int Rates { get; set; }
        public int Reservations { get; set; }
        public int MaintenanceOrders { get; set; }
        public int WithoutCalendar { get; set; }
        public int WithoutAvailableDates { get; set; }
        public int WithoutSuitableStay { get; set; }
    }

    private static (DateOnly StartsOn, DateOnly EndsOn)? FindAvailableStay(
        IReadOnlyList<CalendarDays> days)
    {
        for (var start = 0; start < days.Count; start++)
        {
            var first = days[start];
            if (!first.IsAvailable)
                continue;

            var requiredNights = Math.Max(first.MinimumNights, 1);
            if (first.MaximumNights > 0 && requiredNights > first.MaximumNights)
                continue;
            if (requiredNights > days.Count - start)
                continue;

            var consecutive = true;
            for (var offset = 0; offset < requiredNights; offset++)
            {
                var day = days[start + offset];
                if (!day.IsAvailable || day.Date != first.Date.AddDays(offset))
                {
                    consecutive = false;
                    break;
                }
            }

            if (consecutive)
                return (first.Date, first.Date.AddDays(requiredNights));
        }

        return null;
    }

    private static decimal SyntheticAmount(string sourceKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{Seed}:{sourceKey}:rate"));
        var value = BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(0, 4)) % 200_001;
        return 50_000m + value;
    }

    internal static string ScenarioKey(string kind, string propertyId) =>
        $"{RuleVersion}:{kind}:{propertyId}";

    internal static string[] PropertyProvenanceKeys(string propertyId) =>
        [CompletionPrefix + propertyId, ScenarioKey("resource", propertyId), ScenarioKey("rate", propertyId),
            ScenarioKey("reservation", propertyId), ScenarioKey("maintenance", propertyId)];

    internal static Guid[] SyntheticChangeIds(string propertyId) =>
        [StableGuid(ScenarioKey("rate-event", propertyId)), StableGuid(ScenarioKey("reservation-event", propertyId)),
            StableGuid(ScenarioKey("maintenance-event", propertyId))];

    private static Guid StableGuid(string value)
    {
        var hex = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(value))[..16]);
        return Guid.ParseExact(hex, "N");
    }

    private static Guid StableCalendarEventId(string propertyId) =>
        StableGuid($"inside-airbnb-calendar-v1:{propertyId}");
}
