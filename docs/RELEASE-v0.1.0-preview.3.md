# .NET Release Doctor v0.1.0-preview.3

This source preview adds `compare` for successive extracted FDD packages.
A report can independently show `FRAMEWORK_VERSION_CHANGED`,
`FILE_REMOVED` and `DEPENDENCY_VERSION_CHANGED`, with before and after
values and deterministic ordering in both JSON and text.

Extract the source ZIP and, with .NET SDK 10.0.404, run this synthetic example:

```powershell
dotnet run --project src/ReleaseDoctor -c Release -- demo-compare "comparison demo"
```

A complete comparison returns 0 even when it finds changes. Follow the
[comparison and upgrade guide](COMPARISON.md) for the report contract and
input limits. The `inspect` schema remains `release-doctor-report-v1`.
The previous Windows x64 and Linux x64 executable bundles remain available
from [preview.2](https://github.com/pouriajamali/dotnet-release-doctor/releases/tag/v0.1.0-preview.2).
Preview.3 distributes source only, with a signed SHA-256 checksum.

Static comparison does not run targets, resolve dependencies or determine
runtime compatibility or safety. Maintained by
[Pouria Jamali](https://github.com/pouriajamali) under [MIT](../LICENSE).
