using System.Text.Json;

namespace TrackNet.Api.Users;

public sealed record ModuleRights(bool View = false, bool Edit = false, bool Delete = false);
public sealed record UserRights(ModuleRights Map, ModuleRights Vehicles, ModuleRights Users)
{
    public static UserRights Parse(string? json)
    {
        try { return JsonSerializer.Deserialize<UserRights>(json ?? "{}", JsonOptions) is { Map: not null, Vehicles: not null, Users: not null } rights ? rights : Empty; }
        catch (JsonException) { return Empty; }
    }
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public static readonly UserRights Empty = new(new(), new(), new());
    public bool Contains(UserRights other) => Contains(Map, other.Map) && Contains(Vehicles, other.Vehicles) && Contains(Users, other.Users);
    private static bool Contains(ModuleRights own, ModuleRights other) => (!other.View || own.View) && (!other.Edit || own.Edit) && (!other.Delete || own.Delete);
}
public sealed record UserView(int Id, string Username, string Firstname, string Lastname, string Email, bool Enabled, int? GroupId);
public sealed record UserEdit(string Username, string Firstname, string Lastname, string Email, bool Enabled, int? GroupId, int[] VehicleGroupIds, string? Password);
public sealed record GroupEdit(string Name, string? VehiclePattern, UserRights Rights);
public sealed class ManagementException(int status, string message, int? userId = null) : Exception(message)
{
    public int Status { get; } = status;
    public int? UserId { get; } = userId;
}
