using TrackNet.Api.Modules;
using TrackNet.Api.Reports;
using TrackNet.Api.Users;
using TrackNet.Api.Vehicles;

namespace TrackNet.Api;

// Wire shapes for endpoints that project anonymous objects. Do not expose database entities.
internal sealed record SystemStatus(string Name, string Runtime, string? Database, string Stage);
internal sealed record SavedId(int Id);
internal sealed record NamedItem(int Id, string Name);
internal sealed record VersionedName(string? Name, string Version);
internal sealed record PositionPreview(int VehicleId, string Name, string Token);
internal sealed record PositionCount(int Deleted);
internal sealed record SavedRouteCard(int Id, string Name, string Data, string Version);
internal sealed record ZoneCard(int Id, string Name, string Shapes, string Version);
internal sealed record GroupOption(int Id, string Name, bool System, string? VehiclePattern, UserRights Rights);
internal sealed record ManagementOptions(GroupOption[] Groups, NamedItem[] VehicleGroups);
internal sealed record CatalogInfo(int Id, string Name, string Locale, string? LocalizedName);
internal sealed record CatalogDirectory(bool CanManage, CatalogInfo[] Items);
internal sealed record CatalogChoice(int Id, string Name, string Kind);
internal sealed record VehicleCard(VehicleFields Data, string Version, bool CanManageAssignments,
    VehicleGroupRow[] Groups, NamedItem[] Modules, CatalogChoice[] Catalogs);
internal sealed record ModuleCard(ModuleFields Data, string Version, bool State, DateTime? SwitchTime,
    DateTime? UpdateTime, string? Firmware, decimal? Type, NamedItem[] Vehicles);
internal sealed record ModuleItem(int Id, string? SerialNo, string? Imei, string? Manufacturer,
    string? DeviceName, bool AcceptData, bool State, DateTime? SwitchTime, DateTime? UpdateTime,
    string? Version, decimal? Type, NamedItem[] Vehicles);
internal sealed record ModuleDirectory(bool CanManage, ModuleItem[] Items);
internal sealed record HistoricalAddress(string? Address);
internal sealed record VehicleAddress(decimal? Latitude, decimal? Longitude, string? Address);
internal sealed record VehicleMembership(int VehicleId, int GroupId);
internal sealed record MapZone(int Id, string Name, string? Shapes);
internal sealed record MapVehicle(int Id, string Name, string? LicenseNo, decimal? Latitude, decimal? Longitude,
    int? Direction, int? Speed, DateTime? LatestPosTime, int ImageId, int? ImageViewId,
    bool? ModuleState, DateTime? ModuleUpdateTime, string?[] SearchValues, string DisplayName,
    Monitoring.AntiSpoofStatus? AntiSpoof, TrackNet.Data.GpsIssue? GpsIssue);
internal sealed record MonitoringSnapshot(MapVehicle[] Vehicles, VehicleGroupRow[] Groups,
    VehicleMembership[] Memberships, MapZone[] Geozones);
internal sealed record JobStatus(Guid Id, ReportRequest Request, string Status, DateTime CreatedAt,
    DateTime UpdatedAt, int Completed, int Total, string Stage, string? Error, string? FileName,
    long FileSize, int Progress);
