using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ExperimentRunner;

internal sealed record ProxySettings(Fault[] Faults);
internal sealed record ProxyState(long WriteRevision, int ActiveWrites);
internal sealed record ProxyEntry(DateTimeOffset AtUtc, long RequestId, string Event, string Destination,
    string Method, string Path, string? FaultId, int? Status = null, int? Copy = null);

internal static class OtaProxy
{
    private static readonly JsonSerializerOptions JournalJson = new(JsonSerializerDefaults.Web);
    private static readonly string[] HopHeaders =
        ["Connection", "Keep-Alive", "Proxy-Connection", "Proxy-Authenticate", "Proxy-Authorization", "TE", "Trailer",
            "Transfer-Encoding", "Upgrade", "Host", "Expect"];

    public static async Task RunAsync(string settingsPath)
    {
        var settings = JsonSerializer.Deserialize<ProxySettings>(File.ReadAllText(settingsPath), Scenario.Json)
            ?? throw new InvalidOperationException("Falta la configuración del proxy experimental.");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://0.0.0.0:8080");
        await using var app = builder.Build();
        using var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false
        }) { Timeout = TimeSpan.FromSeconds(30) };
        var gate = new object();
        var hits = new Dictionary<string, int>(StringComparer.Ordinal);
        DateTimeOffset? epoch = null;
        long sequence = 0;
        long writeRevision = 0;
        var activeWrites = 0;

        app.Run(async context =>
        {
            var destination = context.Request.Host.Host switch
            {
                "experiment-fault-a" => "ota-a",
                "experiment-fault-b" => "ota-b",
                _ => null
            };
            if (destination is null)
            {
                if (context.Request.Path == "/arm" && HttpMethods.IsPost(context.Request.Method))
                {
                    var start = await context.Request.ReadFromJsonAsync<DateTimeOffset>(context.RequestAborted);
                    lock (gate)
                    {
                        context.Response.StatusCode = epoch.HasValue ? 409 : 204;
                        epoch ??= start;
                    }
                    return;
                }
                if (context.Request.Path == "/status" && HttpMethods.IsGet(context.Request.Method))
                {
                    ProxyState state;
                    lock (gate)
                        state = new(writeRevision, activeWrites);
                    await context.Response.WriteAsJsonAsync(state, context.RequestAborted);
                    return;
                }
                context.Response.StatusCode = 404;
                return;
            }

            var path = context.Request.Path.Value ?? "/";
            var method = context.Request.Method;
            var write = IsWrite(method, path);
            long id;
            Fault? fault;
            lock (gate)
            {
                id = ++sequence;
                var seconds = (DateTimeOffset.UtcNow - epoch)?.TotalSeconds;
                fault = settings.Faults.FirstOrDefault(rule =>
                    seconds >= rule.FromSeconds && seconds < rule.UntilSeconds &&
                    (rule.Destination is null || rule.Destination == destination) &&
                    (rule.Kind != "reorder" || write) &&
                    (rule.Method is null || rule.Method == method) &&
                    (rule.PathPrefix is null || path.StartsWith(rule.PathPrefix, StringComparison.Ordinal)) &&
                    (rule.PathSuffix is null || path.EndsWith(rule.PathSuffix, StringComparison.Ordinal)) &&
                    hits.GetValueOrDefault(rule.Id) < (rule.MaxHits ?? int.MaxValue));
                if (fault is not null)
                    hits[fault.Id] = hits.GetValueOrDefault(fault.Id) + 1;
                if (write)
                    activeWrites++;
                Record("ingress");
            }

            try
            {
                switch (fault?.Kind)
                {
                    case "unavailable":
                        context.Abort();
                        return;
                    case "http429":
                        context.Response.Headers["Retry-After"] = "1";
                        await RejectAsync(429);
                        return;
                    case "http5xx":
                        await RejectAsync(503);
                        return;
                    case "timeout":
                        await DelayAsync();
                        if (!context.RequestAborted.IsCancellationRequested)
                            await RejectAsync(504);
                        return;
                    case "latency":
                        await DelayAsync();
                        break;
                }

                using var buffer = new MemoryStream();
                await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
                var payload = buffer.ToArray();
                // Una escritura retenida puede llegar después de que el cliente agote su timeout.
                if (fault?.Kind == "reorder")
                    await Task.Delay(fault.DelayMilliseconds!.Value, app.Lifetime.ApplicationStopping);
                using var reply = await ForwardAsync(1);
                if (fault?.Kind == "duplicate")
                {
                    try
                    {
                        using var duplicate = await ForwardAsync(2);
                    }
                    catch (Exception error) when (error is HttpRequestException or IOException ||
                                                  error is OperationCanceledException && !app.Lifetime.ApplicationStopping.IsCancellationRequested)
                    {
                        Record("transport_error", copy: 2);
                    }
                }
                if (fault?.Kind == "unknown")
                {
                    Record("response_discarded", (int)reply.StatusCode);
                    context.Abort();
                    return;
                }

                context.Response.StatusCode = (int)reply.StatusCode;
                var excluded = Excluded(reply.Headers.TryGetValues("Connection", out var values)
                    ? string.Join(",", values) : "");
                foreach (var header in reply.Headers.Concat(reply.Content.Headers))
                    if (!excluded.Contains(header.Key))
                        context.Response.Headers[header.Key] = header.Value.ToArray();
                await reply.Content.CopyToAsync(context.Response.Body, context.RequestAborted);

                async Task<HttpResponseMessage> ForwardAsync(int copy)
                {
                    using var request = new HttpRequestMessage(new HttpMethod(method),
                        $"http://{destination}-simulator:8080{context.Request.Path.ToUriComponent()}{context.Request.QueryString.ToUriComponent()}");
                    var excluded = Excluded(context.Request.Headers["Connection"].ToString());
                    if (payload.Length > 0 || context.Request.ContentType is not null)
                        request.Content = new ByteArrayContent(payload);
                    foreach (var header in context.Request.Headers)
                        if (!excluded.Contains(header.Key) && !header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                            !request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()))
                            request.Content?.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
                    lock (gate)
                    {
                        if (write)
                            writeRevision++;
                        Record("forward", copy: copy);
                    }
                    // El envío ya iniciado puede terminar incluso si la estrategia deja de esperar.
                    var response = await client.SendAsync(request, app.Lifetime.ApplicationStopping);
                    Record("upstream_response", (int)response.StatusCode, copy);
                    return response;
                }
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested ||
                                                     app.Lifetime.ApplicationStopping.IsCancellationRequested)
            {
                Record("cancelled");
            }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            {
                Record("transport_error");
                if (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
                    await RejectAsync(502);
            }
            finally
            {
                lock (gate)
                {
                    if (write)
                        activeWrites--;
                    Record("finish");
                }
            }

            Task DelayAsync() => Task.Delay(fault!.DelayMilliseconds!.Value, context.RequestAborted);

            Task RejectAsync(int status)
            {
                context.Response.StatusCode = status;
                Record("proxy_response", status);
                return context.Response.WriteAsJsonAsync(new { error = "experimental_fault", faultId = fault?.Id },
                    context.RequestAborted);
            }

            void Record(string kind, int? status = null, int? copy = null) =>
                Console.WriteLine(JsonSerializer.Serialize(new ProxyEntry(DateTimeOffset.UtcNow, id, kind,
                    destination, method, path, fault?.Id, status, copy), JournalJson));
        });
        await app.RunAsync();
    }

    internal static bool IsWrite(string method, string path) =>
        method == "POST" && path != "/availability/list" || method is "PUT" or "DELETE";

    private static HashSet<string> Excluded(string connection) =>
        new(HopHeaders.Concat(connection.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)),
            StringComparer.OrdinalIgnoreCase);
}
