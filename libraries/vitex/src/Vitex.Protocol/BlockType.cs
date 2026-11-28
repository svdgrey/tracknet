namespace Vitex.Protocol;

public enum BlockType : byte
{
    DeviceRegisterInfo = 1, AuthorizationResult, Imei, Iccid, QueryData, UpdateData, OnlineModeTimeouts,
    DateTime, ControllerState, PowerVoltage, UpsVoltage, Temperature, GsmRssi, GsmOperator,
    EngineResetCounter, EngineResetTyper, McuResetFlags, ValveOpeningAngle, ValveErrorFlags,
    ValveMbusErrorFlags, MeterVolumeReadingsLitres, MeterPulseDivisionValue, MeterErrorFlags,
    MeterMbusErrorFlags, PressureSensorReadingsMbar, PressureSensorErrorFlags, CommunicationType,
    StoreReadingsType, FirmwareUpdateCommand, ClearReadingsStoredInFlashCommand, DeviceRebootCommand,
    MeterMbusIdentification, RemoteEndPoint, MacAddress, TransportLayerState, ErrorsData,
    TrackerGpsNavigation, TrackerSendReason, TrackerFireAndSecuritySensorsState, TrackerMechanismsState,
    TrackerDistance, TrackerMileage, MbusSearchStartCommand
}
public enum AuthorizationResult : byte
{
    Accepted = 0, AcceptedDataRejected = 1, UnknownDeviceType = 2, MissingRegistration = 3, Denied = 4
}
public enum OperationError : byte { Failed = 1, Unsupported = 2 }
[Flags]
public enum BehaviorFlags : byte { None = 0, Online = 1, NeedTime = 2 }
public sealed record Registration(uint Uid, byte DeviceModel, ushort HardwareVersion, ushort FirmwareVersion, BehaviorFlags Behavior);
public sealed record Timeouts(ushort RequestSeconds = 30, ushort InactivitySeconds = 300);
public sealed record QueryEntry(byte Type, byte? Address = null);
public sealed record ErrorEntry(byte Type, OperationError Error, byte? Address = null);
public sealed record Navigation(float Longitude, float Latitude, ushort Altitude, ushort Angle, byte Satellites, byte? Speed);
