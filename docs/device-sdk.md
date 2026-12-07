# External Vitex Device SDK

As of 2026-12-07 the shared libraries live in a separate repository:
`D:/work-now/libraries/vitex-device-sdk`, solution `Vitex.DeviceSdk.slnx`.
The previous `tracknet/libraries/vitex` folder was moved by the user and must not be
recreated as a second maintained copy.

The repository contains Protocol, Transport, Messages, Proto2/MQTT message adapters,
tests and examples. Its `docs/design.md`, `docs/messages.md` and
`docs/mqtt-messages.md` document the contracts and remaining integration boundaries.
Shared JSON storage and an MQTT collector have not been enabled in TrackNet.

## Local development

`TrackNet.Collectors.VitexProto2.csproj` references the external `Vitex.Transport`
project. Its default path assumes this checkout layout:

```text
work-now/
  tracknet/
  libraries/vitex-device-sdk/
```

For a different checkout location, override the MSBuild property:

```powershell
dotnet build TrackNet.slnx -p:VitexDeviceSdkRoot=C:/src/vitex-device-sdk
```

CI/build servers also need the SDK checkout or this override until versioned NuGet
packages are published and ProjectReference is replaced by PackageReference.
Do not publish packages or change the external repository automatically.

The SDK and TrackNet now target .NET 11. The SDK pins 11.0.100 with patch roll-forward.
Its `scripts/build-packages.ps1` builds, tests, packs all five libraries, and verifies
installation through a separate PackageReference-only consumer. The release workflow
publishes to the repository owner's GitHub Packages feed when a GitHub Release with
a `v<version>` tag is published. See the SDK's `docs/releases.md` for setup and access.
TrackNet keeps its local ProjectReference until the first package version is published.

## Verification

```powershell
dotnet test ../libraries/vitex-device-sdk/Vitex.DeviceSdk.slnx
dotnet build backend/TrackNet.Collectors.VitexProto2/TrackNet.Collectors.VitexProto2.csproj
```

Use a separate `--artifacts-path` when verifying alongside running services, to avoid
overwriting their loaded assemblies. Commit/push the SDK in its own repository;
TrackNet commits cannot include files from that checkout.
