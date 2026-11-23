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
    int PropertiesWithoutUsableCalendar);

/// <summary>
/// Creates a small, repeatable PMS-owned scenario from rows already stored in
/// Academic PMS. It never interprets unavailable source dates as bookings or
/// maintenance and never reads another file.
/// </summary>
public sealed class ExperimentalPmsScenarioService(PmsDbContext db)
{
    public const string RuleVersion = "academic-pms-scenario-v1";
    private const string Seed = "academic-pms-scenario-seed-2026-01";
    private const int PropertyLimit = 100;
    private const string SourceSnapshot =
        "Inside Airbnb Buenos Aires 2026-06-29; listings sha256 845472c69e282ba85caf651c918701f0ae81b86e123b238f1eec8ef176e28a00; calendar sha256 610564cebd7c2224006ebc7d4d090c8949aa3fd1c299e41134113050a2ef5d38";

    public async Task<ExperimentalScenarioResult> InitializeAsync(CancellationToken ct)
    {
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var selected = await db.Properties
            .AsNoTracking()
            .OrderBy(x => x.Id)
            .Take(PropertyLimit)
            .Select(x => new { x.Id, x.SourceListingId })
            .ToListAsync(ct);

        if (selected.Count == 0)
            throw new InvalidOperationException("Primero se deben importar propiedades en Academic PMS.");

        var propertyIds = selected.Select(x => x.Id).ToArray();
        var resourceIds = selected
            .Select(x => StableGuid(ScenarioKey("resource", x.Id)))
            .ToArray();
        var rateIds = selected
            .Select(x => StableGuid(ScenarioKey("rate", x.Id)))
            .ToArray();
        var reservationIds = selected
            .Where((_, index) => index % 4 == 0)
            .Select(x => StableGuid(ScenarioKey("reservation", x.Id)))
            .ToArray();
        var maintenanceIds = selected
            .Where((_, index) => index % 4 == 1)
            .Select(x => StableGuid(ScenarioKey("maintenance", x.Id)))
            .ToArray();
        var existingResourceIds = (await db.PropertyResources.AsNoTracking()
                .Where(x => resourceIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct))
            .ToHashSet();
        var existingRateIds = (await db.PmsRates.AsNoTracking()
                .Where(x => rateIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct))
            .ToHashSet();
        var existingReservationIds = (await db.Reservations.AsNoTracking()
                .Where(x => reservationIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct))
            .ToHashSet();
        var existingMaintenanceIds = (await db.MaintenanceOrders.AsNoTracking()
                .Where(x => maintenanceIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct))
            .ToHashSet();
        var calendarRows = await db.CalendarDays
            .AsNoTracking()
            .Where(x => propertyIds.Contains(x.PropertyId))
            .OrderBy(x => x.PropertyId)
            .ThenBy(x => x.Date)
            .ToListAsync(ct);
        var calendarByProperty = calendarRows
            .GroupBy(x => x.PropertyId)
            .ToDictionary(x => x.Key, x => x.ToArray(), StringComparer.Ordinal);

        var resourceCount = 0;
        var rateCount = 0;
        var reservationCount = 0;
        var maintenanceCount = 0;
        var noUsableCalendarCount = 0;
        var now = DateTime.UtcNow;
        var eventIds = (await db.OperationalChanges
                .AsNoTracking()
                .Select(x => x.EventId)
                .ToListAsync(ct))
            .ToHashSet();
        var calendarSnapshotEventsAdded = 0;
        var calendarPropertyCount = await db.CalendarDays
            .Select(x => x.PropertyId)
            .Distinct()
            .CountAsync(ct);
        var existingCalendarEventCount = await db.OperationalChanges
            .CountAsync(x => x.ChangeKind == "CalendarSnapshotImported", ct);

        // Existing v1 databases already contain the imported calendar but did
        // not have this v2 event stream. Backfill one signal per property from
        // the stored rows; no source file is needed or re-read.
        if (existingCalendarEventCount < calendarPropertyCount)
        {
            var ranges = await db.CalendarDays
                .AsNoTracking()
                .GroupBy(x => x.PropertyId)
                .Select(group => new
                {
                    PropertyId = group.Key,
                    StartsOn = group.Min(x => x.Date),
                    LastDate = group.Max(x => x.Date)
                })
                .ToListAsync(ct);

            foreach (var range in ranges)
            {
                var eventId = StableCalendarEventId(range.PropertyId);
                if (!eventIds.Add(eventId))
                    continue;

                db.OperationalChanges.Add(new OperationalChange
                {
                    EventId = eventId,
                    PropertyId = range.PropertyId,
                    ChangeKind = "CalendarSnapshotImported",
                    StartsOn = range.StartsOn,
                    EndsOn = range.LastDate.AddDays(1),
                    OccurredAt = now
                });
                calendarSnapshotEventsAdded++;
            }
        }

        foreach (var (property, index) in selected.Select((property, index) => (property, index)))
        {
            ct.ThrowIfCancellationRequested();
            if (!calendarByProperty.TryGetValue(property.Id, out var days) || days.Length == 0)
            {
                noUsableCalendarCount++;
                continue;
            }

            var resourceKey = ScenarioKey("resource", property.Id);
            var resourceId = StableGuid(resourceKey);
            if (existingResourceIds.Add(resourceId))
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
                AddProvenance(resourceKey, "PropertyResource", resourceId.ToString(), now);
                resourceCount++;
            }

            var firstAvailable = days.FirstOrDefault(x => x.IsAvailable);
            if (firstAvailable is null)
            {
                noUsableCalendarCount++;
                continue;
            }

            var rateKey = ScenarioKey("rate", property.Id);
            var amount = SyntheticAmount(property.SourceListingId ?? property.Id);
            if (existingRateIds.Add(StableGuid(rateKey)))
            {
                var rateId = StableGuid(rateKey);
                db.PmsRates.Add(new PmsRate
                {
                    Id = rateId,
                    PropertyId = property.Id,
                    ResourceId = resourceId,
                    StartsOn = firstAvailable.Date,
                    EndsOn = firstAvailable.Date.AddDays(30),
                    NightlyAmount = amount,
                    CurrencyCode = "ARS",
                    CreatedAt = now,
                    ScenarioKey = rateKey
                });
                AddProvenance(rateKey, "PmsRate", rateId.ToString(), now);
                AddChange(property.Id, resourceId, "RateDefined", firstAvailable.Date,
                    firstAvailable.Date.AddDays(30), ScenarioKey("rate-event", property.Id));
                rateCount++;
            }

            if (index % 4 == 0)
            {
                var stay = FindAvailableStay(days);
                if (stay is not null)
                {
                    var reservationKey = ScenarioKey("reservation", property.Id);
                    var reservationId = StableGuid(reservationKey);
                    if (existingReservationIds.Add(reservationId))
                    {
                        var nights = stay.Value.EndsOn.DayNumber - stay.Value.StartsOn.DayNumber;
                        db.Reservations.Add(new Reservation
                        {
                            Id = reservationId,
                            PropertyId = property.Id,
                            ResourceId = resourceId,
                            StartsOn = stay.Value.StartsOn,
                            EndsOn = stay.Value.EndsOn,
                            Status = "Confirmed",
                            GuestCount = 2,
                            AgreedAmount = amount * nights,
                            CurrencyCode = "ARS",
                            CreatedAt = now,
                            ScenarioKey = reservationKey
                        });
                        AddProvenance(reservationKey, "Reservation", reservationId.ToString(), now);
                        AddChange(property.Id, resourceId, "ReservationCreated", stay.Value.StartsOn,
                            stay.Value.EndsOn, ScenarioKey("reservation-event", property.Id));
                        reservationCount++;
                    }
                }
            }
            else if (index % 4 == 1)
            {
                var maintenanceDay = days.FirstOrDefault(x => x.IsAvailable);
                if (maintenanceDay is not null)
                {
                    var maintenanceKey = ScenarioKey("maintenance", property.Id);
                    var maintenanceId = StableGuid(maintenanceKey);
                    if (existingMaintenanceIds.Add(maintenanceId))
                    {
                        db.MaintenanceOrders.Add(new MaintenanceOrder
                        {
                            Id = maintenanceId,
                            PropertyId = property.Id,
                            ResourceId = resourceId,
                            Title = "Mantenimiento sintético del escenario",
                            Status = "Scheduled",
                            StartsOn = maintenanceDay.Date,
                            EndsOn = maintenanceDay.Date.AddDays(1),
                            CreatedAt = now,
                            ScenarioKey = maintenanceKey
                        });
                        AddProvenance(maintenanceKey, "MaintenanceOrder", maintenanceId.ToString(), now);
                        AddChange(property.Id, resourceId, "MaintenanceScheduled", maintenanceDay.Date,
                            maintenanceDay.Date.AddDays(1), ScenarioKey("maintenance-event", property.Id));
                        maintenanceCount++;
                    }
                }
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(RuleVersion, selected.Count, calendarSnapshotEventsAdded, resourceCount, rateCount,
            reservationCount, maintenanceCount, noUsableCalendarCount);

        void AddProvenance(string scenarioKey, string entityType, string entityId, DateTime createdAt)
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

        void AddChange(
            string propertyId,
            Guid resourceId,
            string kind,
            DateOnly startsOn,
            DateOnly endsOn,
            string eventKey)
        {
            var eventId = StableGuid(eventKey);
            if (eventIds.Add(eventId))
            {
                db.OperationalChanges.Add(new OperationalChange
                {
                    EventId = eventId,
                    PropertyId = propertyId,
                    ResourceId = resourceId,
                    ChangeKind = kind,
                    StartsOn = startsOn,
                    EndsOn = endsOn,
                    OccurredAt = now
                });
            }
        }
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
            var endIndex = start + requiredNights;
            if (endIndex >= days.Count)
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

    private static string ScenarioKey(string kind, string propertyId) =>
        $"{RuleVersion}:{kind}:{propertyId}";

    private static Guid StableGuid(string value)
    {
        var hex = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(value))[..16]);
        return Guid.ParseExact(hex, "N");
    }

    private static Guid StableCalendarEventId(string propertyId) =>
        StableGuid($"inside-airbnb-calendar-v1:{propertyId}");
}
