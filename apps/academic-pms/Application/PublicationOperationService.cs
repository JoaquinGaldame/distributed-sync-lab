using System.Data;
using AcademicPms.Domain;
using AcademicPms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AcademicPms.Application;

public sealed record PublicationOperationRequestResult(
    PublicationOperation Operation,
    Publication Publication);

public sealed record PublicationOperationCompletionResult(
    PublicationOperation Operation,
    bool IsCurrentOperation);

public sealed class PublicationOperationService(PmsDbContext db)
{
    private static readonly IReadOnlyDictionary<string, bool> PublishedByOperation =
        new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["Publish"] = true,
            ["Open"] = true,
            ["Close"] = false,
            ["Remove"] = false
        };

    private static readonly IReadOnlyDictionary<string, string> SuccessfulStateByOperation =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Publish"] = "Published",
            ["Open"] = "Published",
            ["Close"] = "Closed",
            ["Remove"] = "Removed"
        };

    public async Task<PublicationOperationRequestResult?> RequestAsync(
        string propertyId,
        long channelId,
        string operation,
        CancellationToken ct,
        bool ifUnrequested = false)
    {
        if (!PublishedByOperation.TryGetValue(operation, out var published))
            throw new ArgumentException("Operation debe ser Publish, Close, Open o Remove.", nameof(operation));

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await db.Properties.AnyAsync(x => x.Id == propertyId, ct)
            || !await db.Channels.AnyAsync(x => x.Id == channelId, ct))
            return null;

        var now = DateTime.UtcNow;

        // The unique key makes concurrent first requests safe; the following row
        // lock serializes sequence allocation and desired-state updates.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO publications (property_id, channel_id, external_property_id, published, created_at, updated_at)
            VALUES ({propertyId}, {channelId}, NULL, false, {now}, {now})
            ON CONFLICT (property_id, channel_id) DO NOTHING
            """,
            ct);

        var publication = await db.Publications
            .FromSqlInterpolated($"SELECT * FROM publications WHERE property_id = {propertyId} AND channel_id = {channelId} FOR UPDATE")
            .SingleAsync(ct);

        var latest = await db.PublicationOperations
            .Where(x => x.PropertyId == propertyId && x.ChannelId == channelId)
            .OrderByDescending(x => x.Sequence)
            .FirstOrDefaultAsync(ct);
        if (ifUnrequested && latest is not null)
        {
            await tx.CommitAsync(ct);
            return new(latest, publication);
        }

        publication.Published = published;
        publication.UpdatedAt = now;

        var operationRow = new PublicationOperation
        {
            PropertyId = propertyId,
            ChannelId = channelId,
            OperationId = Guid.NewGuid(),
            Sequence = (latest?.Sequence ?? 0) + 1,
            Operation = operation,
            Status = "Requested",
            RequestedAt = now
        };

        db.PublicationOperations.Add(operationRow);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(operationRow, publication);
    }

    public async Task<List<PublicationOperation>?> GetAsync(
        string propertyId,
        long channelId,
        CancellationToken ct)
    {
        if (!await db.Properties.AnyAsync(x => x.Id == propertyId, ct)
            || !await db.Channels.AnyAsync(x => x.Id == channelId, ct))
            return null;

        return await db.PublicationOperations
            .AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.ChannelId == channelId)
            .OrderBy(x => x.Sequence)
            .ToListAsync(ct);
    }

    public async Task<PublicationOperationCompletionResult?> CompleteAsync(
        string propertyId,
        long channelId,
        Guid operationId,
        string status,
        string? observedState,
        string? externalPropertyId,
        string? resultCode,
        string? resultMessage,
        CancellationToken ct)
    {
        if (status is not ("Succeeded" or "Failed" or "OutcomeUnknown"))
            throw new ArgumentException("Status debe ser Succeeded, Failed u OutcomeUnknown.", nameof(status));
        if (observedState is not null
            && observedState is not ("Absent" or "Published" or "Closed" or "Removed"))
            throw new ArgumentException("ObservedState no es válido.", nameof(observedState));
        if (status == "Succeeded" && observedState is null)
            throw new ArgumentException("Una operación exitosa requiere ObservedState.", nameof(observedState));
        if (externalPropertyId?.Length > 100
            || resultCode?.Length > 100
            || resultMessage?.Length > 2000)
            throw new ArgumentException("El resultado excede la longitud permitida.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        var exists = await db.PublicationOperations
            .AsNoTracking()
            .AnyAsync(x => x.OperationId == operationId
                && x.PropertyId == propertyId
                && x.ChannelId == channelId, ct);
        if (!exists)
            return null;

        var publication = await db.Publications
            .FromSqlInterpolated($"SELECT * FROM publications WHERE property_id = {propertyId} AND channel_id = {channelId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (publication is null)
            return null;

        var operation = await db.PublicationOperations.SingleAsync(
            x => x.OperationId == operationId
                && x.PropertyId == propertyId
                && x.ChannelId == channelId,
            ct);

        if (operation.Status != "Requested")
        {
            var sameResult = operation.Status == status
                && operation.ObservedState == observedState
                && operation.ExternalPropertyId == externalPropertyId
                && operation.ResultCode == resultCode
                && operation.ResultMessage == resultMessage;
            if (!sameResult)
                throw new InvalidOperationException("La operación ya tiene un resultado diferente registrado.");

            var currentSequence = await db.PublicationOperations
                .Where(x => x.PropertyId == propertyId && x.ChannelId == channelId)
                .MaxAsync(x => x.Sequence, ct);
            await tx.CommitAsync(ct);
            return new(operation, operation.Sequence == currentSequence);
        }

        if (status == "Succeeded"
            && observedState != SuccessfulStateByOperation[operation.Operation])
            throw new InvalidOperationException(
                $"El resultado exitoso de {operation.Operation} debe observar {SuccessfulStateByOperation[operation.Operation]}.");

        operation.Status = status;
        operation.ObservedState = observedState;
        operation.ExternalPropertyId = externalPropertyId;
        operation.ResultCode = resultCode;
        operation.ResultMessage = resultMessage;
        operation.CompletedAt = DateTime.UtcNow;

        var latestSequence = await db.PublicationOperations
            .Where(x => x.PropertyId == propertyId && x.ChannelId == channelId)
            .MaxAsync(x => x.Sequence, ct);
        var isCurrent = operation.Sequence == latestSequence;

        if (isCurrent && status == "Succeeded")
        {
            if (operation.Operation == "Remove")
                publication.ExternalPropertyId = null;
            else if (externalPropertyId is not null)
                publication.ExternalPropertyId = externalPropertyId;
            publication.UpdatedAt = operation.CompletedAt.Value;
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(operation, isCurrent);
    }
}
