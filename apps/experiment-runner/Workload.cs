using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace ExperimentRunner;

internal sealed class Workload(NpgsqlDataSource database, HttpClient http, Uri pms, Scenario scenario)
{
    public async Task<(Property[] Properties, Channel[] Channels)> SelectAsync(CancellationToken token)
    {
        var channels = new List<Channel>();
        await using (var query = database.CreateCommand("""
            SELECT id, code FROM public.channels WHERE is_enabled AND code IN ('ota-a', 'ota-b') ORDER BY code
            """))
        await using (var reader = await query.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
                channels.Add(new(reader.GetInt64(0), reader.GetString(1)));
        }
        if (channels.Count != 2)
            throw new InvalidOperationException("Se requieren los canales habilitados ota-a y ota-b en el snapshot.");

        await using var sample = database.CreateCommand("""
            SELECT p.id, u.id, r.id
            FROM public.properties p
            JOIN public.property_resources u ON u.property_id = p.id AND u.is_active AND u.is_reservable
            JOIN public.pms_rates r ON r.property_id = p.id AND (r.resource_id IS NULL OR r.resource_id = u.id)
            WHERE r.starts_on <= @from AND r.ends_on >= @until
              AND r.currency_code = 'ARS' AND r.nightly_amount > 0
              AND p.room_type = ANY(@room_types)
              AND p.room_type IN ('ENTIRE_HOME', 'PRIVATE_ROOM', 'SHARED_ROOM', 'HOTEL_ROOM')
              AND char_length(btrim(p.name)) BETWEEN 1 AND 200
              AND char_length(btrim(p.neighbourhood)) BETWEEN 1 AND 100
              AND p.latitude BETWEEN -90 AND 90 AND p.longitude BETWEEN -180 AND 180
              AND p.minimum_nights BETWEEN 1 AND @max_nights
              AND NOT EXISTS (
                  SELECT 1 FROM public.property_resources x
                  WHERE x.property_id = p.id AND x.is_active AND x.is_reservable AND x.id <> u.id
              )
              AND NOT EXISTS (
                  SELECT 1 FROM public.pms_rates x
                  WHERE x.property_id = p.id AND x.id <> r.id
                    AND (x.resource_id IS NULL OR x.resource_id = u.id)
                    AND x.starts_on < @until AND x.ends_on > @from
              )
              AND (SELECT count(*) FROM public.calendar_days d
                   WHERE d.property_id = p.id AND d.date >= @from AND d.date < @until) = @until - @from
              AND NOT EXISTS (
                  SELECT 1 FROM public.publications x
                  WHERE x.property_id = p.id AND x.channel_id = ANY(@channels)
                    AND (x.external_property_id IS NOT NULL OR x.published)
              )
              AND NOT EXISTS (
                  SELECT 1 FROM public.publication_operations x
                  WHERE x.property_id = p.id AND x.channel_id = ANY(@channels)
              )
            ORDER BY md5(@seed || ':' || p.id) COLLATE "C", p.id COLLATE "C"
            LIMIT @size
            """);
        var rentalModes = scenario.OtaBProfile.EnumerateObject()
            .Single(entry => entry.Name.Equals("rentalModeByRoomType", StringComparison.OrdinalIgnoreCase)).Value;
        var maxNights = scenario.Profile.EnumerateObject()
            .FirstOrDefault(entry => entry.Name.Equals("maxNights", StringComparison.OrdinalIgnoreCase)).Value;
        sample.Parameters.AddWithValue("from", scenario.From);
        sample.Parameters.AddWithValue("until", scenario.Until);
        sample.Parameters.AddWithValue("room_types", rentalModes.EnumerateObject().Select(entry => entry.Name).ToArray());
        sample.Parameters.AddWithValue("max_nights", maxNights.ValueKind == JsonValueKind.Number ? maxNights.GetInt32() : int.MaxValue);
        sample.Parameters.AddWithValue("channels", channels.Select(channel => channel.Id).ToArray());
        sample.Parameters.AddWithValue("seed", scenario.Seed);
        sample.Parameters.AddWithValue("size", scenario.SampleSize);
        var properties = new List<Property>();
        await using var selected = await sample.ExecuteReaderAsync(token);
        while (await selected.ReadAsync(token))
            properties.Add(new(selected.GetString(0), selected.GetGuid(1), selected.GetGuid(2)));
        if (properties.Count != scenario.SampleSize)
            throw new InvalidOperationException($"La muestra pide {scenario.SampleSize} alojamientos y solo hay {properties.Count} elegibles.");
        return (properties.ToArray(), channels.ToArray());
    }

    public async Task ApplyAsync(Phase phase, Property[] sample, Channel[] channels, CancellationToken token)
    {
        var step = phase.Step;
        if (step.Kind is "price" or "availability" or "calendar")
        {
            await MutateCalendarAsync(phase, sample, token);
            return;
        }
        foreach (var property in sample)
        {
            var path = "/properties/" + Uri.EscapeDataString(property.Id);
            if (step.PublicationCommand is { } operation)
            {
                foreach (var channel in channels)
                {
                    using var response = await http.PostAsJsonAsync(new Uri(pms, $"{path}/publications/{channel.Id}/operations"),
                        new { operation, ifUnrequested = step.Kind == "publish" }, token);
                    var result = await ReadAsync(response, HttpStatusCode.Accepted, token);
                    phase.Mutations.Add(new(property.Id, channel.Code, DateTimeOffset.UtcNow,
                        result.GetProperty("operationId").GetGuid(), result));
                }
            }
            else
            {
                using var read = await http.GetAsync(new Uri(pms, path), token);
                var current = await ReadAsync(read, HttpStatusCode.OK, token);
                var oldName = current.GetProperty("name").GetString();
                var name = step.NamePrefix + " " + property.Id;
                if (name.Length > 200 || name == oldName)
                    throw new InvalidOperationException($"La ficha de {property.Id} requiere un nombre distinto de hasta 200 caracteres.");
                using var response = await http.PutAsJsonAsync(new Uri(pms, path), new
                {
                    name,
                    price = current.GetProperty("price"),
                    roomType = current.GetProperty("roomType"),
                    neighbourhood = current.GetProperty("neighbourhood"),
                    latitude = current.GetProperty("latitude"),
                    longitude = current.GetProperty("longitude"),
                    minimumNights = current.GetProperty("minimumNights")
                }, token);
                var result = await ReadAsync(response, HttpStatusCode.OK, token);
                phase.Mutations.Add(new(property.Id, null, DateTimeOffset.UtcNow, null,
                    new { before = oldName, after = name, version = result.GetProperty("version").GetInt64() }));
            }
        }
    }

    private async Task MutateCalendarAsync(Phase phase, Property[] sample, CancellationToken token)
    {
        await using var connection = await database.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        var prices = phase.Step.Kind is "price" or "calendar";
        var availability = phase.Step.Kind is "availability" or "calendar";
        var day = scenario.From.AddDays(phase.Step.DayOffset ?? 0);
        var changes = new List<(string Property, object? Price, object? Availability)>();
        foreach (var property in sample)
        {
            var priceChange = prices ? await ChangeAsync(property, price: true) : null;
            var availabilityChange = availability ? await ChangeAsync(property, price: false) : null;
            changes.Add((property.Id, priceChange, availabilityChange));
        }
        await transaction.CommitAsync(token);
        var confirmedAt = DateTimeOffset.UtcNow;
        foreach (var change in changes)
            phase.Mutations.Add(new(change.Property, null, confirmedAt, null, new { change.Price, change.Availability }));

        async Task<object> ChangeAsync(Property property, bool price)
        {
            await using var read = new NpgsqlCommand(price
                ? "SELECT nightly_amount FROM public.pms_rates WHERE id = @rate AND property_id = @property AND currency_code = 'ARS' FOR UPDATE"
                : "SELECT is_available FROM public.calendar_days WHERE property_id = @property AND date = @day FOR UPDATE",
                connection, transaction);
            AddKeys(read);
            var before = await read.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException($"No se encontró la fila de calendario para {property.Id}.");
            object after = price ? phase.Step.Price!.Value : !(bool)before;
            if (Equals(before, after))
                throw new InvalidOperationException($"La tarifa absoluta ya existe para {property.Id}.");
            await using var update = new NpgsqlCommand(price
                ? "UPDATE public.pms_rates SET nightly_amount = @after WHERE id = @rate AND property_id = @property"
                : "UPDATE public.calendar_days SET is_available = @after WHERE property_id = @property AND date = @day",
                connection, transaction);
            AddKeys(update);
            update.Parameters.AddWithValue("after", after);
            if (await update.ExecuteNonQueryAsync(token) != 1)
                throw new InvalidOperationException($"Se esperaba exactamente una fila modificada para {property.Id}.");
            return new { before, after, rateId = price ? (Guid?)property.RateId : null,
                date = price ? null : day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };

            void AddKeys(NpgsqlCommand command)
            {
                command.Parameters.AddWithValue("property", property.Id);
                if (price)
                    command.Parameters.AddWithValue("rate", property.RateId);
                else
                    command.Parameters.AddWithValue("day", day);
            }
        }
    }

    public async Task<bool> CommandsSucceededAsync(Phase phase, CancellationToken token)
    {
        var ids = phase.Mutations.Where(mutation => mutation.OperationId.HasValue)
            .Select(mutation => mutation.OperationId!.Value).ToArray();
        if (ids.Length != phase.Mutations.Count || ids.Length == 0)
            return false;
        await using var query = database.CreateCommand("""
            SELECT count(*) FROM public.publication_operations
            WHERE operation_id = ANY(@ids) AND status = 'Succeeded'
            """);
        query.Parameters.AddWithValue("ids", ids);
        return (long)(await query.ExecuteScalarAsync(token))! == ids.Length;
    }

    public static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected, CancellationToken token)
    {
        var body = await response.Content.ReadAsStringAsync(token);
        if (response.StatusCode != expected)
            throw new InvalidOperationException($"{response.RequestMessage?.RequestUri?.AbsolutePath}: HTTP {(int)response.StatusCode}. {body}");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }
}
