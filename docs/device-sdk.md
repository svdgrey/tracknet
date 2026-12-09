# External Vitex Device SDK

Current working tree (2026-12-09): TrackNet references `Vitex.Transport` alpha.2,
`Vitex.Messages` and `Vitex.Automate` **0.1.0-alpha.3**; `Vitex.Protocol` is transitive.
Alpha.3 was published on 2026-12-09: [release](https://github.com/svdgrey/vitex-device-sdk/releases/tag/v0.1.0-alpha.3).
The release workflow passed 82 tests and confirmed all six package uploads.
A local empty-cache restore returned HTTP 401; local NuGet credentials need valid package read access.
TrackNet uses PackageReference, not an SDK
checkout or external ProjectReference; `VitexDeviceSdkRoot` has been removed.

The SDK repository is https://github.com/svdgrey/vitex-device-sdk, solution
`Vitex.DeviceSdk.slnx`. Its independent development checkout is currently
`D:/work-now/libraries/vitex-device-sdk`. Do not recreate the old
`tracknet/libraries/vitex` folder as a second maintained copy.

`Vitex.Messages` supplies the shared JSON contract and `DeviceMessageManager`.
TrackNet provides a PostgreSQL inbox/outbox and collector adapters, described in
[device-messaging.md](device-messaging.md). All four GPS collectors store shared
GPS events; Legacy dispatches `configuration.read`, Proto2 dispatches `time.read`.
The SDK also supplies Proto2/MQTT message adapters, but TrackNet has no MQTT
collector and does not use `Vitex.Protocol.Messages` for GPS projection.
The SDK's `docs/design.md`, `docs/messages.md`, `docs/message-delivery.md` and
`docs/mqtt-messages.md` describe these separate boundaries.

The SDK now also contains `Vitex.Automate`: separate Automate v1.9 framing/session,
registration and raw STATUS mapping, plus an adapter to the same durable manager.
See its `docs/automate.md` and [the final PDF review](automate-v1.9-review.md).
All 82 SDK tests pass; six packages were locally verified as `0.1.0-alpha.3`.
The subsequent release workflow published all six packages. TrackNet now has an opt-in
[Automate collector](automate-collector.md), TCP 5031 / internal HTTP 5191,
module registration and PostgreSQL messaging. GPS Legacy/Proto2 decoding remains unchanged.

## Package source and authentication

The root `NuGet.Config` maps `Vitex.*` to the `vitexSdk` source at
`https://nuget.pkg.github.com/svdgrey/index.json`. Other dependencies use nuget.org.
The source name is intentionally different from any user-level `github` source.
Never commit tokens or packageSourceCredentials to this repository.

For local restores, use a GitHub PAT classic with `read:packages` and access to
the SDK packages. Configure credentials in the user NuGet configuration, not the
repository configuration. On Windows with PowerShell 7:

```powershell
$sdkToken = Read-Host 'GitHub PAT (classic, read:packages)' -MaskInput
try {
    dotnet nuget add source 'https://nuget.pkg.github.com/svdgrey/index.json' --name vitexSdk --username svdgrey --password $sdkToken --configfile "$env:APPDATA\NuGet\NuGet.Config"
} finally {
    Remove-Variable sdkToken
}
```

If `vitexSdk` already exists, use `dotnet nuget update source vitexSdk` with the
same credentials and `--configfile` instead. Windows encrypts the stored password
by default. Do not use `--store-password-in-clear-text` or paste tokens into chat.

CI can supply the secret environment variable
`NuGetPackageSourceCredentials_vitexSdk` with value
`Username=ACCOUNT;Password=TOKEN;ValidAuthenticationTypes=Basic`.
A workflow GITHUB_TOKEN needs `packages: read` and the TrackNet repository must
have read access to the SDK packages. Otherwise use a suitably scoped PAT secret.
There is no need to check out the SDK in TrackNet CI.

## Verification and updates

Both TrackNet and the SDK target .NET 11. From the TrackNet root:

```powershell
dotnet restore TrackNet.slnx --artifacts-path .local/sdk-nuget
dotnet build TrackNet.slnx --artifacts-path .local/sdk-nuget --no-restore
dotnet test tests/TrackNet.Api.Tests/TrackNet.Api.Tests.csproj --artifacts-path .local/sdk-nuget --no-build --no-restore
```

The separate artifacts path avoids overwriting assemblies of running services.
Database integration tests require their documented opt-in test configuration;
do not enable writes to a live database just to verify a package update.

Verified on 2026-12-07 with SDK packages 0.1.0-alpha.1: restore into a separate
package cache downloaded both Transport and Protocol from GitHub Packages
(confirmed by their `.nupkg.metadata`). The complete TrackNet solution built with
zero warnings/errors. TrackNet tests: 296 passed, 30 database-dependent tests
skipped, zero failures. No external SDK ProjectReference remained in the build.

Verified locally on 2026-12-09 with alpha.2: SDK 58 tests passed; all five packages
packed and passed the package smoke check. TrackNet: 328 passed and 40 database
tests skipped in the general run; a separate focused PostgreSQL/TCP run passed
55 tests without skips. These runs overlap and must not be added as unique tests.
The database run used an isolated temporary PostgreSQL 17, subsequently removed.
Local package validation does not prove a GitHub Packages restore of alpha.2.

To update the SDK, publish and verify a new SDK release first, then update the
PackageReference versions in `TrackNet.Collectors.VitexProto2.csproj` and
`TrackNet.Gps.csproj` and run the
TrackNet checks. SDK tests and release workflows remain in the SDK repository.
Do not fall back to locally packed SDK artifacts to claim that a published-package
restore succeeded. If the repository is moved to vitex-nova, update the feed only
after the packages are available there and consumers have access.
