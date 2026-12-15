using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Authentication;
using TrackNet.Api.Users;
using TrackNet.Data;

namespace TrackNet.Api.Modules;

public sealed record TraceModule(int Id, string? SerialNo, string? Imei, string? DeviceName);
public interface IModuleTraceAccess
{
    Task<TraceModule> Check(CurrentUser actor, int moduleId, CancellationToken ct);
}
public sealed class ModuleTraceAccess(IUserDirectory directory, TrackNetDbContext db) : IModuleTraceAccess
{
    public async Task<TraceModule> Check(CurrentUser actor, int moduleId, CancellationToken ct)
    {
        var user = await directory.FindEnabledAsync(actor.Id, ct);
        if (user == null || user.SessionVersion != actor.SessionVersion) throw new ManagementException(401, "Сесію завершено.");
        var rights = UserRights.Parse(user.Rights.GetRawText()).Modules;
        if (!rights.View || !rights.Edit || !await db.Principals.AnyAsync(p => p.Id == actor.Id && p.Enabled && p.Group != null && p.Group.System, ct))
            throw new ManagementException(403, "Трасування доступне адміністратору з правом редагування модулів.");
        // JSON projection also works with an old module table without device_name.
        return await db.Database.SqlQuery<TraceModule>($"""
            SELECT id AS "Id", serial_no AS "SerialNo", imei AS "Imei", to_jsonb(m)->>'device_name' AS "DeviceName"
            FROM public.module m WHERE id={moduleId}
            """).SingleOrDefaultAsync(ct) ?? throw new ManagementException(404, "Модуль не знайдено.");
    }
}

/// <summary>Live collector fan-in. Bounded transient buffers; no stored trace or replay.</summary>
public sealed class ModuleTraceRelay(HttpClient client, IConfiguration config)
{
    public const int MaxLine = 512 * 1024;
    public string[] Collectors => (config.GetSection("Connections:Collectors").Get<string[]>() ?? []).Distinct().ToArray();
    public bool Configured => Collectors.Length > 0 && !string.IsNullOrWhiteSpace(config["Connections:Key"]);

    public async Task Follow(int moduleId, Func<string, string, CancellationToken, Task> emit,
        Func<CancellationToken, Task> authorize, CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var queue = Channel.CreateBounded<(string name, string json)>(new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait });
        var work = Collectors.Select((url, index) => ReadCollector(url, index + 1, moduleId, queue.Writer, lifetime.Token)).ToArray();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        var tick = timer.WaitForNextTickAsync(ct).AsTask();
        var ready = queue.Reader.WaitToReadAsync(ct).AsTask();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.WhenAny(ready, tick);
                // Check session, fresh rights, system group and module on every delivered batch,
                // also when the device is silent. No concurrent use of the scoped DbContext.
                await authorize(ct);
                if (ready.IsCompleted)
                {
                    if (!await ready) break;
                    // Bound each batch so a busy device cannot starve the access/heartbeat check.
                    for (var batch = 0; batch < 8 && queue.Reader.TryRead(out var item); batch++)
                        await emit(item.name, item.json, ct);
                    ready = queue.Reader.WaitToReadAsync(ct).AsTask();
                }
                if (tick.IsCompleted)
                {
                    if (!await tick) break;
                    await emit("heartbeat", "{}", ct);
                    tick = timer.WaitForNextTickAsync(ct).AsTask();
                }
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            foreach (var task in work) try { await task; } catch (OperationCanceledException) { }
        }
    }

    private async Task ReadCollector(string url, int index, int moduleId, ChannelWriter<(string, string)> queue, CancellationToken ct)
    {
        bool? available = null;
        void Status(bool connected)
        {
            if (available == connected) return;
            available = connected;
            if (!queue.TryWrite(("collector", JsonSerializer.Serialize(new { collector = index, connected, time = DateTimeOffset.UtcNow }))))
                queue.TryComplete(new IOException("Trace relay overflow; packets were missed."));
        }
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url.TrimEnd('/') + $"/internal/trace/{moduleId}");
                request.Headers.Add("X-Collector-Key", config["Connections:Key"]);
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connect.CancelAfter(TimeSpan.FromSeconds(5));
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connect.Token);
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var lines = new BoundedTraceReader(reader);
                Status(true);
                while (!ct.IsCancellationRequested)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    idle.CancelAfter(TimeSpan.FromSeconds(20));
                    var line = await lines.Read(idle.Token);
                    if (line == null) throw new EndOfStreamException();
                    if (line.Length == 0) continue;
                    using var document = JsonDocument.Parse(line);
                    if (document.RootElement.GetProperty("moduleId").GetInt32() != moduleId) throw new InvalidDataException("Wrong trace target.");
                    if (!queue.TryWrite(("packet", line)))
                    { queue.TryComplete(new IOException("Trace relay overflow; packets were missed.")); return; }
                }
            }
            catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
            { Status(false); }
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
    }

}

/// <summary>Streaming NDJSON with a hard size limit, including for an unterminated line.</summary>
public sealed class BoundedTraceReader(StreamReader reader)
{
    private readonly char[] buffer = new char[4096];
    private int position;
    private int count;
    public async Task<string?> Read(CancellationToken ct)
    {
        var line = new StringBuilder();
        while (true)
        {
            if (position == count)
            {
                count = await reader.ReadAsync(buffer, ct); position = 0;
                if (count == 0)
                {
                    if (line.Length > 0) throw new InvalidDataException("Incomplete trace event.");
                    return null;
                }
            }
            var end = Array.IndexOf(buffer, '\n', position, count - position);
            var take = (end < 0 ? count : end) - position;
            if (line.Length + take > ModuleTraceRelay.MaxLine) throw new InvalidDataException("Trace event is too large.");
            line.Append(buffer, position, take); position += take;
            if (end >= 0) { position++; return line.ToString().TrimEnd('\r'); }
        }
    }
}

public static class ModuleTraceEndpoints
{
    private static readonly SemaphoreSlim Windows = new(16);
    public static void MapModuleTrace(this WebApplication app)
    {
        var group = app.MapGroup("/api/modules/{id:int}/trace").RequireAuthorization("modules.read", "modules.edit");
        group.MapGet("", async (int id, IModuleTraceAccess access, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try { return Results.Ok(await access.Check(Actor(http), id, http.RequestAborted)); }
            catch (ManagementException ex) { return Results.Json(new { message = ex.Message }, statusCode: ex.Status); }
        })
            .WithTags("Module diagnostics").Produces<TraceModule>();
        group.MapGet("/events", async (int id, IModuleTraceAccess access, ModuleTraceRelay relay,
            IOptionsMonitor<CookieAuthenticationOptions> cookies, HttpContext http) =>
        {
            var ct = http.RequestAborted;
            var actor = Actor(http);
            var authentication = await http.AuthenticateAsync();
            var options = cookies.Get(AuthenticationExtensions.CookieScheme);
            var cookie = options.CookieManager.GetRequestCookie(http, options.Cookie.Name!);
            var sessionKey = cookie == null ? null : options.TicketDataFormat.Unprotect(cookie)?.Principal
                .FindFirst("Microsoft.AspNetCore.Authentication.Cookies-SessionId")?.Value;
            async Task Authorize(CancellationToken token)
            {
                // AuthenticateAsync caches its result for a request. A long-lived stream must
                // independently notice logout/removal of the server-side ticket.
                if (sessionKey == null || options.SessionStore == null ||
                    await options.SessionStore.RetrieveAsync(sessionKey, http, token) == null)
                    throw new ManagementException(401, "Сесію завершено.");
                if (authentication.Properties?.ExpiresUtc is { } expires && expires <= DateTimeOffset.UtcNow)
                    throw new ManagementException(401, "Сесію завершено.");
                await access.Check(actor, id, token);
            }
            try { await Authorize(ct); }
            catch (ManagementException ex) { http.Response.StatusCode = ex.Status; return; }
            if (!relay.Configured) { http.Response.StatusCode = 503; return; }
            if (!await Windows.WaitAsync(0, ct)) { http.Response.StatusCode = 429; return; }
            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            async Task Emit(string name, string json, CancellationToken token)
            {
                await http.Response.WriteAsync($"event: {name}\ndata: {json}\n\n", token);
                await http.Response.Body.FlushAsync(token);
            }
            try
            {
                await Emit("ready", "{}", ct);
                await relay.Follow(id, Emit, Authorize, ct);
            }
            catch (ManagementException)
            { await Emit("denied", "{}", ct); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ChannelClosedException)
            { http.Abort(); }
            finally { Windows.Release(); }
        })
            .WithTags("Module diagnostics").Produces(200).Produces(429).Produces(503);
    }
    private static CurrentUser Actor(HttpContext http) => (CurrentUser)http.Items[typeof(CurrentUser)]!;
}
