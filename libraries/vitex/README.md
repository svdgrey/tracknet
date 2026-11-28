# Vitex.Protocol / Vitex.Transport

Independent .NET 8 libraries, newly implemented from the supplied Proto2 specification.
No dependency on TrackNet, GPS storage, EF, ASP.NET, or the old Vitex.Hardware library.
This entire directory can be moved into a new repository; no existing Git history is needed.

```powershell
dotnet test Vitex.slnx
dotnet run --project examples/MeterReader
dotnet pack src/Vitex.Protocol -c Release -o artifacts
dotnet pack src/Vitex.Transport -c Release -o artifacts
```

Use SDK 9 or newer for the `.slnx` solution (the libraries target .NET 8).
The packages are initially `0.1.0-alpha.1`; they are not published automatically.

The supplied specification is preserved in `docs/vitex-proto2-rus.md`.
See `docs/design.md` for the API, framing rules, lifecycle, compatibility decisions and limitations.
