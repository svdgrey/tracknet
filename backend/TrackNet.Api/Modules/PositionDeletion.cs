using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;
using TrackNet.Data;

namespace TrackNet.Api.Modules;

public sealed record PositionDeleteRequest(string Token, string Confirmation, bool Acknowledge);
public sealed class PositionDeletion(TrackNetDbContext db, VehicleReader vehicles, IDataProtectionProvider protection)
{
    private readonly IDataProtector protector = protection.CreateProtector("TrackNet.PositionDeletion.v1");
    private sealed record Ticket(int Actor, int Id, bool Module, int VehicleId, string Name, DateTime Expires);
    public sealed class Stats { public long Count { get; set; } public DateTime? First { get; set; } public DateTime? Last { get; set; } }
    private async Task<(int Id, string Name)> Target(int actor, int id, bool module, CancellationToken ct)
    {
        var principal = await db.Principals.AsNoTracking().Include(p => p.Group).SingleOrDefaultAsync(p => p.Id == actor && p.Enabled, ct);
        var rights = UserRights.Parse(principal?.Group?.Rights).Vehicles;
        if (principal is null || !rights.View || !rights.Delete || (module && principal.Group?.System != true))
            throw new ManagementException(403, "Недостатньо прав для видалення історії.");
        var query = vehicles.VisibleVehicles(actor);
        var matches = await (module ? query.Where(v => v.ModuleId == id) : query.Where(v => v.Id == id))
            .Select(v => new { v.Id, v.Name }).Take(2).ToArrayAsync(ct);
        if (matches.Length != 1) throw new ManagementException(409, "Оберіть транспорт: модуль не призначений або має неоднозначне призначення.");
        return (matches[0].Id, matches[0].Name);
    }
    public async Task<object> Preview(int actor, int id, bool module, CancellationToken ct)
    {
        var target = await Target(actor, id, module, ct);
        var token = protector.Protect(JsonSerializer.Serialize(new Ticket(actor, id, module, target.Id, target.Name, DateTime.UtcNow.AddMinutes(10))));
        return new { vehicleId = target.Id, name = target.Name, token };
    }
    public async Task<object> Delete(int actor, int id, bool module, PositionDeleteRequest request, CancellationToken ct)
    {
        if (request.Confirmation != "DELETE" || !request.Acknowledge) throw new ManagementException(400, "Підтвердьте наслідки та введіть DELETE.");
        Ticket ticket;
        try { ticket = JsonSerializer.Deserialize<Ticket>(protector.Unprotect(request.Token)) ?? throw new CryptographicException(); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or ArgumentException) { throw new ManagementException(409, "Повторно відкрийте підтвердження видалення."); }
        if (ticket.Actor != actor || ticket.Id != id || ticket.Module != module || ticket.Expires < DateTime.UtcNow)
            throw new ManagementException(409, "Підтвердження застаріло. Відкрийте його повторно.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Database.SetCommandTimeout(600);
        if (module) await db.Database.ExecuteSqlAsync($"SELECT id FROM public.module WHERE id={id} FOR UPDATE", ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM public.vehicle WHERE id={ticket.VehicleId} FOR UPDATE", ct);
        var target = await Target(actor, id, module, ct);
        if (target.Id != ticket.VehicleId || target.Name != ticket.Name) throw new ManagementException(409, "Транспорт або призначення змінилися. Повторіть підтвердження.");
        // Inherited monthly tables participate in DELETE; other vehicles and the tables themselves remain intact.
        var deleted = await db.Database.ExecuteSqlAsync($"DELETE FROM public.position WHERE mobile_id={target.Id}", ct);
        if (await db.Database.SqlQuery<bool>($"""SELECT to_regclass('public.tracknet_gps_io') IS NOT NULL AS "Value" """).SingleAsync(ct))
            await db.Database.ExecuteSqlAsync($"DELETE FROM public.tracknet_gps_io WHERE mobile_id={target.Id}", ct);
        if (await db.Database.SqlQuery<bool>($"""SELECT to_regclass('public.tracknet_device_inbox') IS NOT NULL AS "Value" """).SingleAsync(ct))
            await db.Database.ExecuteSqlAsync($"""
                DELETE FROM public.tracknet_device_inbox
                WHERE payload->'messages'->0->>'code' = 'gps.position'
                  AND payload->'messages'->0->'data'->>'vehicleId' = {target.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}
                """, ct);
        await db.Database.ExecuteSqlAsync($"UPDATE public.vehicle SET latitude=NULL, longitude=NULL, speed=NULL, direction=NULL, latest_pos_time=NULL WHERE id={target.Id}", ct);
        await tx.CommitAsync(ct);
        return new { deleted };
    }
}
