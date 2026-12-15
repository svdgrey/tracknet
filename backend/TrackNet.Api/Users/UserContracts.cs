using System.Text.Json;

namespace TrackNet.Api.Users;

public sealed record ModuleRights(bool View = false, bool Edit = false, bool Delete = false);
public sealed record UserRights(ModuleRights Map, ModuleRights Vehicles, ModuleRights Users)
{
    public ModuleRights Reports { get; init; } = new();
    public ModuleRights Modules { get; init; } = new();
    public ModuleRights Geozones { get; init; } = new();
    public ModuleRights Routes { get; init; } = new();
    public bool Valid() => Map != null && Vehicles != null && Users != null &&
        Reports != null && Modules != null && Geozones != null && Routes != null;

    public static UserRights Parse(string? json, bool system = false)
    {
        try
        {
            var rights = JsonSerializer.Deserialize<UserRights>(json ?? "{}", JsonOptions);
            if (rights is null || !rights.Valid()) return Empty;
            using var document = JsonDocument.Parse(json!);
            var root = document.RootElement;
            // Preserve the old effective permissions until a legacy group is saved.
            return rights with
            {
                Reports = root.TryGetProperty("reports", out _) ? rights.Reports :
                    new(rights.Map.View, rights.Map.View, rights.Map.View),
                Modules = root.TryGetProperty("modules", out _) ? rights.Modules :
                    new(rights.Vehicles.View, system && rights.Vehicles.Edit, system && rights.Vehicles.Delete),
                Geozones = root.TryGetProperty("geozones", out _) ? rights.Geozones : rights.Map,
                Routes = root.TryGetProperty("routes", out _) ? rights.Routes : rights.Map
            };
        }
        catch (JsonException) { return Empty; }
    }
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public static readonly UserRights Empty = new(new(), new(), new());
    public bool Contains(UserRights other) => Valid() && other.Valid() && Contains(Reports, other.Reports) &&
        Contains(Modules, other.Modules) && Contains(Geozones, other.Geozones) && Contains(Routes, other.Routes) &&
        Contains(Map, other.Map) && Contains(Vehicles, other.Vehicles) && Contains(Users, other.Users);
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

internal static class ModulePolicies
{
    public static void AddModulePolicies(this IServiceCollection services)
    {
        services.AddAuthorization(options =>
        {
            Register("reports", r => r.Reports);
            Register("modules", r => r.Modules);
            Register("routes", r => r.Routes);
            Register("geozones", r => r.Geozones);

            void Register(string module, Func<UserRights, ModuleRights> select)
            {
                foreach (var action in new[] { "read", "edit", "delete" })
                    options.AddPolicy($"{module}.{action}", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
                    {
                        if (context.Resource is not HttpContext http ||
                            http.Items[typeof(Authentication.CurrentUser)] is not Authentication.CurrentUser user ||
                            module == "reports" && user.Username == "guest") return false;
                        var rights = select(UserRights.Parse(user.Rights.GetRawText()));
                        return rights.View && (action == "read" || (action == "edit" ? rights.Edit : rights.Delete));
                    }));
            }
        });
    }
}
