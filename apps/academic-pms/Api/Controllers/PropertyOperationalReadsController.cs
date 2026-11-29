using System.ComponentModel.DataAnnotations;
using System.Globalization;
using AcademicPms.Api.Models;
using AcademicPms.Application;
using AcademicPms.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;

namespace AcademicPms.Api.Controllers;

[ApiController]
[Route("properties/{id}")]
public sealed class PropertyOperationalReadsController(
    PmsDbContext db, ExperimentalPmsScenarioService scenarios) : ControllerBase
{
    private const int MaxCalendarDays = 366;

    [HttpGet("operational-summary")]
    public async Task<ActionResult<PropertyOperationalSummary>> GetSummary(string id, CancellationToken ct)
    {
        var row = await scenarios.PropertyEvaluations()
            .Where(x => x.PropertyId == id)
            .Select(x => new
            {
                Evaluation = x,
                Resources = db.PropertyResources.Count(resource => resource.PropertyId == x.PropertyId),
                Rates = db.PmsRates.Count(rate => rate.PropertyId == x.PropertyId),
                Reservations = db.Reservations.Count(reservation => reservation.PropertyId == x.PropertyId),
                MaintenanceOrders = db.MaintenanceOrders.Count(order => order.PropertyId == x.PropertyId)
            })
            .SingleOrDefaultAsync(ct);

        if (row is null)
            return NotFound();

        var evaluation = row.Evaluation;
        var status = (evaluation.IsImported, evaluation.PendingReason) switch
        {
            (false, _) => "notApplicable",
            (_, ScenarioPendingReason.NotEvaluated) => "pending",
            (_, ScenarioPendingReason.CalendarArrived) => "pendingReevaluation",
            _ => "evaluated"
        };

        return new PropertyOperationalSummary(id, ExperimentalPmsScenarioService.RuleVersion, status,
            evaluation.Outcome, evaluation.EvaluatedAt, row.Resources, row.Rates, row.Reservations,
            row.MaintenanceOrders);
    }

    [HttpGet("resources")]
    public Task<ActionResult<ReadPageResponse<PropertyResourceRead>>> GetResources(
        string id, CancellationToken ct,
        [FromQuery, StringLength(100)] string? after = null,
        [FromQuery, Range(1, ReadPage.MaxLimit)] int limit = ReadPage.DefaultLimit)
    {
        var scenarioKey = ExperimentalPmsScenarioService.ScenarioKey("resource", id);
        var query = db.PropertyResources.AsNoTracking().Where(x => x.PropertyId == id);
        if (after is not null)
            query = query.Where(x => string.Compare(x.ResourceKey, after) > 0);

        return ReadForPropertyAsync(id, query.OrderBy(x => x.ResourceKey)
            .Select(x => new PropertyResourceRead(x.Id, x.ParentResourceId, x.ResourceKey, x.Name, x.IsReservable,
                x.IsActive, x.CreatedAt, db.ExperimentalDataProvenance.Any(p => p.ScenarioKey == scenarioKey
                    && p.EntityType == nameof(Domain.PropertyResource) && p.EntityId == x.Id.ToString()))),
            limit, x => x.ResourceKey, ct);
    }

    [HttpGet("rates")]
    public Task<ActionResult<ReadPageResponse<PropertyRateRead>>> GetRates(
        string id, [FromQuery] OperationalDatePageQuery page, CancellationToken ct)
    {
        var query = db.PmsRates.AsNoTracking().Where(x => x.PropertyId == id);
        if (page.From is DateOnly from && page.Until is DateOnly until)
            query = query.Where(x => x.StartsOn < until && x.EndsOn > from);
        if (page.After is Guid after)
            query = query.Where(x => x.Id.CompareTo(after) > 0);

        return ReadForPropertyAsync(id, query.OrderBy(x => x.Id)
            .Select(x => new PropertyRateRead(x.Id, x.ResourceId, x.StartsOn, x.EndsOn, x.NightlyAmount,
                x.CurrencyCode, x.CreatedAt, x.ScenarioKey != null, x.ScenarioKey)),
            page.Limit, x => x.Id.ToString(), ct);
    }

    [HttpGet("reservations")]
    public Task<ActionResult<ReadPageResponse<PropertyReservationRead>>> GetReservations(
        string id, [FromQuery] OperationalDatePageQuery page, CancellationToken ct)
    {
        var query = db.Reservations.AsNoTracking().Where(x => x.PropertyId == id);
        if (page.From is DateOnly from && page.Until is DateOnly until)
            query = query.Where(x => x.StartsOn < until && x.EndsOn > from);
        if (page.After is Guid after)
            query = query.Where(x => x.Id.CompareTo(after) > 0);

        return ReadForPropertyAsync(id, query.OrderBy(x => x.Id)
            .Select(x => new PropertyReservationRead(x.Id, x.ResourceId, x.StartsOn, x.EndsOn, x.Status,
                x.GuestCount, x.AgreedAmount, x.CurrencyCode, x.CreatedAt, x.ScenarioKey != null, x.ScenarioKey)),
            page.Limit, x => x.Id.ToString(), ct);
    }

    [HttpGet("maintenance-orders")]
    public Task<ActionResult<ReadPageResponse<PropertyMaintenanceOrderRead>>> GetMaintenanceOrders(
        string id, [FromQuery] OperationalDatePageQuery page, CancellationToken ct)
    {
        var query = db.MaintenanceOrders.AsNoTracking().Where(x => x.PropertyId == id);
        if (page.From is DateOnly from && page.Until is DateOnly until)
            query = query.Where(x => x.StartsOn < until && x.EndsOn > from);
        if (page.After is Guid after)
            query = query.Where(x => x.Id.CompareTo(after) > 0);

        return ReadForPropertyAsync(id, query.OrderBy(x => x.Id)
            .Select(x => new PropertyMaintenanceOrderRead(x.Id, x.ResourceId, x.StartsOn, x.EndsOn, x.Title,
                x.Status, x.CreatedAt, x.ScenarioKey != null, x.ScenarioKey)),
            page.Limit, x => x.Id.ToString(), ct);
    }

    [HttpGet("calendar")]
    public async Task<ActionResult<PropertyObservedCalendar>> GetCalendar(
        string id, [FromQuery, BindRequired] DateOnly from, [FromQuery, BindRequired] DateOnly until,
        CancellationToken ct)
    {
        var dayCount = until.DayNumber - from.DayNumber;
        if (dayCount is < 1 or > MaxCalendarDays)
        {
            ModelState.AddModelError(nameof(until), $"El intervalo debe tener entre 1 y {MaxCalendarDays} días.");
            return ValidationProblem(ModelState);
        }

        if (!await PropertyExistsAsync(id, ct))
            return NotFound();

        var observed = await db.CalendarDays.AsNoTracking()
            .Where(x => x.PropertyId == id && x.Date >= from && x.Date < until)
            .ToDictionaryAsync(x => x.Date, ct);

        var days = new List<ObservedCalendarDay>(dayCount);
        for (var date = from; date < until; date = date.AddDays(1))
        {
            days.Add(observed.TryGetValue(date, out var day)
                ? new(date, day.IsAvailable ? "available" : "unavailable", day.MinimumNights, day.MaximumNights)
                : new(date, "unobserved", null, null));
        }

        return new PropertyObservedCalendar(id, from, until, days);
    }

    [HttpGet("operational-changes")]
    public Task<ActionResult<ReadPageResponse<PropertyOperationalChangeRead>>> GetOperationalChanges(
        string id, CancellationToken ct,
        [FromQuery, Range(0L, long.MaxValue)] long after = 0,
        [FromQuery, Range(1, ReadPage.MaxLimit)] int limit = ReadPage.DefaultLimit)
    {
        var syntheticIds = ExperimentalPmsScenarioService.SyntheticChangeIds(id);
        return ReadForPropertyAsync(id, db.OperationalChanges.AsNoTracking()
            .Where(x => x.PropertyId == id && x.Sequence > after).OrderBy(x => x.Sequence)
            .Select(x => new PropertyOperationalChangeRead(x.Sequence, x.EventId, x.ResourceId, x.ChangeKind,
                x.StartsOn, x.EndsOn, x.OccurredAt, syntheticIds.Contains(x.EventId))),
            limit, x => x.Sequence.ToString(CultureInfo.InvariantCulture), ct);
    }

    [HttpGet("experimental-provenance")]
    public Task<ActionResult<ReadPageResponse<PropertyExperimentalProvenanceRead>>> GetExperimentalProvenance(
        string id, CancellationToken ct,
        [FromQuery, Range(0L, long.MaxValue)] long after = 0,
        [FromQuery, Range(1, ReadPage.MaxLimit)] int limit = ReadPage.DefaultLimit)
    {
        var keys = ExperimentalPmsScenarioService.PropertyProvenanceKeys(id);
        return ReadForPropertyAsync(id, db.ExperimentalDataProvenance.AsNoTracking()
            .Where(x => x.Id > after && keys.Contains(x.ScenarioKey)).OrderBy(x => x.Id)
            .Select(x => new PropertyExperimentalProvenanceRead(x.Id, x.ScenarioKey, x.RuleVersion, x.Seed,
                x.SourceSnapshot, x.EntityType, x.EntityId, x.CreatedAt)),
            limit, x => x.Id.ToString(CultureInfo.InvariantCulture), ct);
    }

    private async Task<ActionResult<ReadPageResponse<T>>> ReadForPropertyAsync<T>(
        string id, IQueryable<T> query, int limit, Func<T, string> cursor, CancellationToken ct)
    {
        if (!await PropertyExistsAsync(id, ct))
            return NotFound();

        return await ReadPage.ReadAsync(query, limit, cursor, ct);
    }

    private Task<bool> PropertyExistsAsync(string id, CancellationToken ct) =>
        db.Properties.AsNoTracking().AnyAsync(x => x.Id == id, ct);
}
