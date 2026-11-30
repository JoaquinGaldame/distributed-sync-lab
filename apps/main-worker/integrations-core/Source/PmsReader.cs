using System.Data;
using IntegrationsCore.Contracts;
using Npgsql;

namespace IntegrationsCore.Source;

public sealed class PmsReader(NpgsqlDataSource dataSource)
{
    public async Task<PmsReadResult<PmsSnapshot>> ReadAsync(
        PublicationKey publication, DateWindow window, long? contentVersion = null,
        CancellationToken cancellationToken = default)
    {
        var result = await ReadSnapshotsAsync(
            publication.PropertyId, [publication.ChannelId], window, contentVersion, cancellationToken);
        return new(result.Value?[0], result.Issue);
    }

    public async Task<PmsReadResult<PmsCalendarSources>> ReadCalendarAsync(
        string propertyId, long otaAChannelId, long otaBChannelId, DateWindow window,
        CancellationToken cancellationToken = default)
    {
        var result = await ReadSnapshotsAsync(propertyId, [otaAChannelId, otaBChannelId], window, null, cancellationToken);
        if (result.Value is not { } sources)
            return new(null, result.Issue);
        if (sources[0].Publication.ChannelCode != "ota-a" || sources[1].Publication.ChannelCode != "ota-b")
            return new(null, new("channel_mismatch", "channel", "Los IDs deben corresponder a OTA A y OTA B, respectivamente."));
        return new(new PmsCalendarSources(sources[0], sources[1]), null);
    }

    private async Task<PmsReadResult<PmsSnapshot[]>> ReadSnapshotsAsync(
        string propertyId, IReadOnlyList<long> channelIds, DateWindow window, long? contentVersion,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction))
            await readOnly.ExecuteNonQueryAsync(cancellationToken);

        var content = await ReadContent(connection, transaction, propertyId, contentVersion, cancellationToken);
        if (content is null)
            return Missing<PmsSnapshot[]>(contentVersion.HasValue ? "content_version_not_found" : "property_not_found", "property");

        var channels = new List<PmsPublication>(channelIds.Count);
        foreach (var channelId in channelIds)
        {
            var channel = await ReadPublication(connection, transaction, new(propertyId, channelId), cancellationToken);
            if (channel is null)
                return Missing<PmsSnapshot[]>("channel_not_found", "channel");
            channels.Add(channel);
        }

        var resources = await ReadRows(connection, transaction, """
            SELECT id, resource_key, name
            FROM public.property_resources
            WHERE property_id = @property AND is_reservable AND is_active
            ORDER BY resource_key
            """, propertyId,
            r => new PmsResource(r.GetGuid(0), r.GetString(1), r.GetString(2)), cancellationToken);

        var rates = await ReadRows(connection, transaction, """
            SELECT id, resource_id, starts_on, ends_on, nightly_amount, currency_code
            FROM public.pms_rates
            WHERE property_id = @property AND starts_on < @until AND ends_on > @from
              AND (resource_id IS NULL OR resource_id = @resource)
            ORDER BY starts_on, ends_on, id
            """, propertyId,
            r => new PmsRate(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1),
                r.GetFieldValue<DateOnly>(2), r.GetFieldValue<DateOnly>(3), r.GetDecimal(4), r.GetString(5)),
            cancellationToken, parameters =>
            {
                AddWindow(parameters, window);
                parameters.AddWithValue("resource", NpgsqlTypes.NpgsqlDbType.Uuid,
                    resources.Count == 1 ? resources[0].Id : DBNull.Value);
            });

        var days = await ReadRows(connection, transaction, """
            SELECT date, is_available
            FROM public.calendar_days
            WHERE property_id = @property AND date >= @from AND date < @until
            ORDER BY date
            """, propertyId,
            r => new ObservedCalendarDay(r.GetFieldValue<DateOnly>(0), r.GetBoolean(1)), cancellationToken,
            parameters => AddWindow(parameters, window));

        await transaction.CommitAsync(cancellationToken);
        return new(channels.Select(channel => new PmsSnapshot(content, channel, window, resources, rates, days)).ToArray(),
            null);
    }

    public async Task<PmsReadResult<PmsPublication>> ReadPublicationAsync(
        PublicationKey publication, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var result = await ReadPublication(connection, null, publication, cancellationToken);
        return result is null ? Missing<PmsPublication>("channel_not_found", "channel") : new(result, null);
    }

    public async Task<PmsReadResult<PmsPublicationCommand>> ReadPublicationCommandAsync(
        Guid operationId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT property_id, channel_id, sequence, operation, status, observed_state, external_property_id, operation_id
            FROM public.publication_operations WHERE operation_id = @operation
            """, connection);
        command.Parameters.AddWithValue("operation", operationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return Missing<PmsPublicationCommand>("publication_operation_not_found", "operationId");
        return new(ReadCommand(reader), null);
    }

    public async Task<PmsPublicationCommand?> ReadLatestPublicationCommandAsync(
        PublicationKey publication, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT property_id, channel_id, sequence, operation, status, observed_state, external_property_id, operation_id
            FROM public.publication_operations
            WHERE property_id = @property AND channel_id = @channel
            ORDER BY sequence DESC LIMIT 1
            """, connection);
        command.Parameters.AddWithValue("property", publication.PropertyId);
        command.Parameters.AddWithValue("channel", publication.ChannelId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadCommand(reader) : null;
    }

    private static PmsPublicationCommand ReadCommand(NpgsqlDataReader reader) =>
        new(new(reader.GetString(0), reader.GetInt64(1)), reader.GetGuid(7), reader.GetInt64(2),
            Enum.Parse<PublicationIntent>(reader.GetString(3)), reader.GetString(4), NullableString(reader, 5), NullableString(reader, 6));

    private static async Task<PmsContent?> ReadContent(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string propertyId,
        long? version, CancellationToken cancellationToken)
    {
        var rows = await ReadRows(connection, transaction, version.HasValue ? """
            SELECT property_id, version, sequence, event_id, state_name, state_room_type,
                   state_neighbourhood, state_latitude, state_longitude, state_minimum_nights
            FROM public.property_changes WHERE property_id = @property AND version = @version
            """ : """
            SELECT id, version, NULL::bigint, NULL::uuid, name, room_type,
                   neighbourhood, latitude, longitude, minimum_nights
            FROM public.properties WHERE id = @property
            """, propertyId, r => new PmsContent(r.GetString(0), r.GetInt64(1),
                r.IsDBNull(2) ? null : r.GetInt64(2), r.IsDBNull(3) ? null : r.GetGuid(3),
                r.GetString(4), NullableString(r, 5), NullableString(r, 6),
                r.IsDBNull(7) ? null : r.GetDecimal(7), r.IsDBNull(8) ? null : r.GetDecimal(8),
                r.IsDBNull(9) ? null : r.GetInt32(9)), cancellationToken,
            version is long value ? parameters => parameters.AddWithValue("version", value) : null);
        return rows.SingleOrDefault();
    }

    private static async Task<PmsPublication?> ReadPublication(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, PublicationKey key, CancellationToken cancellationToken)
    {
        var rows = await ReadRows(connection, transaction, """
            SELECT c.code, c.is_enabled, p.published, p.external_property_id
            FROM public.channels c
            LEFT JOIN public.publications p ON p.channel_id = c.id AND p.property_id = @property
            WHERE c.id = @channel
            """, key.PropertyId, r => new PmsPublication(key, r.GetString(0), r.GetBoolean(1),
                r.IsDBNull(2) ? null : r.GetBoolean(2), NullableString(r, 3)), cancellationToken,
            parameters => parameters.AddWithValue("channel", key.ChannelId));
        return rows.SingleOrDefault();
    }

    private static async Task<List<T>> ReadRows<T>(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, string propertyId,
        Func<NpgsqlDataReader, T> map, CancellationToken cancellationToken, Action<NpgsqlParameterCollection>? configure = null)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("property", propertyId);
        configure?.Invoke(command.Parameters);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<T>();
        while (await reader.ReadAsync(cancellationToken))
            result.Add(map(reader));
        return result;
    }

    private static void AddWindow(NpgsqlParameterCollection parameters, DateWindow window)
    {
        parameters.AddWithValue("from", window.From);
        parameters.AddWithValue("until", window.Until);
    }

    private static string? NullableString(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static PmsReadResult<T> Missing<T>(string code, string field) where T : class =>
        new(null, new(code, field, "El registro solicitado no existe en el PMS."));
}
