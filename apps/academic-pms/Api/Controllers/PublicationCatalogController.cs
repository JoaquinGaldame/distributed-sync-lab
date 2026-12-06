using System.Data;
using AcademicPms.Api.Models;
using AcademicPms.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AcademicPms.Api.Controllers;

[ApiController]
[Route("publications")]
public sealed class PublicationCatalogController(PmsDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PublicationCatalogPage<PublicationCatalogItem>>> ListPublications(
        [FromQuery] PublicationListQuery filter, CancellationToken ct)
    {
        var query = from publication in db.Publications.AsNoTracking()
                    join property in db.Properties.AsNoTracking() on publication.PropertyId equals property.Id
                    join channel in db.Channels.AsNoTracking() on publication.ChannelId equals channel.Id
                    select new { Publication = publication, PropertyName = property.Name, Channel = channel };

        if (filter.PropertyId is not null)
            query = query.Where(x => x.Publication.PropertyId == filter.PropertyId);
        if (filter.ChannelId.HasValue)
            query = query.Where(x => x.Publication.ChannelId == filter.ChannelId.Value);
        if (filter.Published.HasValue)
            query = query.Where(x => x.Publication.Published == filter.Published.Value);
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var search = filter.Search.Trim();
            var pattern = SearchPattern(search);
            query = query.Where(x => x.Publication.PropertyId == search
                || EF.Functions.ILike(x.PropertyName, pattern, "\\")
                || EF.Functions.ILike(x.Channel.Name, pattern, "\\")
                || EF.Functions.ILike(x.Channel.Code, pattern, "\\")
                || (x.Publication.ExternalPropertyId != null
                    && EF.Functions.ILike(x.Publication.ExternalPropertyId, pattern, "\\")));
        }

        var ordered = query.OrderByDescending(x => x.Publication.UpdatedAt)
            .ThenBy(x => x.Publication.PropertyId).ThenBy(x => x.Publication.ChannelId)
            .Select(x => new PublicationCatalogItem(
                x.Publication.PropertyId, x.PropertyName, x.Channel.Id, x.Channel.Name, x.Channel.Code,
                x.Channel.IsEnabled, x.Publication.ExternalPropertyId, x.Publication.Published,
                x.Publication.CreatedAt, x.Publication.UpdatedAt));

        return Ok(await ReadPageAsync(ordered, filter.Page, filter.Limit, ct));
    }

    [HttpGet("/publication-operations")]
    public async Task<ActionResult<PublicationCatalogPage<PublicationOperationCatalogItem>>> ListOperations(
        [FromQuery] PublicationOperationListQuery filter, CancellationToken ct)
    {
        var query = from operation in db.PublicationOperations.AsNoTracking()
                    join property in db.Properties.AsNoTracking() on operation.PropertyId equals property.Id
                    join channel in db.Channels.AsNoTracking() on operation.ChannelId equals channel.Id
                    select new { Operation = operation, PropertyName = property.Name, Channel = channel };

        if (filter.PropertyId is not null)
            query = query.Where(x => x.Operation.PropertyId == filter.PropertyId);
        if (filter.ChannelId.HasValue)
            query = query.Where(x => x.Operation.ChannelId == filter.ChannelId.Value);
        if (filter.Operation is not null)
            query = query.Where(x => x.Operation.Operation == filter.Operation);
        if (filter.Status is not null)
            query = query.Where(x => x.Operation.Status == filter.Status);
        if (filter.From is DateOnly from && filter.Until is DateOnly until)
        {
            var startsAt = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var endsAt = until.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(x => x.Operation.RequestedAt >= startsAt && x.Operation.RequestedAt < endsAt);
        }
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var search = filter.Search.Trim();
            var pattern = SearchPattern(search);
            var hasOperationId = Guid.TryParse(search, out var operationId);
            query = query.Where(x => x.Operation.PropertyId == search
                || (hasOperationId && x.Operation.OperationId == operationId)
                || EF.Functions.ILike(x.PropertyName, pattern, "\\")
                || EF.Functions.ILike(x.Channel.Name, pattern, "\\")
                || EF.Functions.ILike(x.Channel.Code, pattern, "\\")
                || (x.Operation.ExternalPropertyId != null && EF.Functions.ILike(x.Operation.ExternalPropertyId, pattern, "\\"))
                || (x.Operation.ResultCode != null && EF.Functions.ILike(x.Operation.ResultCode, pattern, "\\"))
                || (x.Operation.ResultMessage != null && EF.Functions.ILike(x.Operation.ResultMessage, pattern, "\\")));
        }

        var ordered = query.OrderByDescending(x => x.Operation.RequestedAt).ThenByDescending(x => x.Operation.Id)
            .Select(x => new PublicationOperationCatalogItem(
                x.Operation.PropertyId, x.PropertyName, x.Channel.Id, x.Channel.Name, x.Channel.Code,
                x.Operation.OperationId, x.Operation.Sequence, x.Operation.Operation, x.Operation.Status,
                x.Operation.ObservedState, x.Operation.ExternalPropertyId, x.Operation.ResultCode,
                x.Operation.ResultMessage, x.Operation.RequestedAt, x.Operation.CompletedAt));

        return Ok(await ReadPageAsync(ordered, filter.Page, filter.Limit, ct));
    }

    private async Task<PublicationCatalogPage<T>> ReadPageAsync<T>(IQueryable<T> query, int page, int limit, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var totalItems = await query.CountAsync(ct);
        var totalPages = (int)Math.Ceiling((double)totalItems / limit);
        var currentPage = Math.Min(page, Math.Max(totalPages, 1));
        var items = await query.Skip((currentPage - 1) * limit).Take(limit).ToListAsync(ct);
        await transaction.CommitAsync(ct);
        return new(items, currentPage, limit, totalItems, totalPages);
    }

    private static string SearchPattern(string search) =>
        $"%{search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
}
