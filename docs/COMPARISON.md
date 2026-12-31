# Compare two extracted releases

Use `compare` when reviewing successive builds of the same trusted-origin,
framework-dependent .NET application. Supply the baseline first and the current
package second. Select the same relative entry DLL and target RID for both.

```powershell
dotnet run --project src/ReleaseDoctor -c Release -- compare "baseline" "current" "comparison report" --entry App.dll --rid win-x64
```

Use `linux-x64` if both packages target supported Linux x64. The inputs must
be disjoint extracted directories. The report directory must be new and outside
both inputs. Use a new report directory when repeating a comparison.

## Read the result

| Result | Exit | Meaning |
| --- | --- | --- |
| `identical` | 0 | The selected declarations and file inventory are identical. |
| `changed` | 0 | The comparison completed and found differences for review. |
| `incomplete` | 1 | An input, path, metadata, snapshot, or report failure prevented a complete comparison. |

Read `complete`, `outcome` and `reason` together with the actual process exit.
The JSON schema `release-doctor-comparison-v1` is printed to standard output
and saved in `summary.json` when the output directory has been acquired. Open
`report.txt` for the readable counterpart. Check the exit and `complete` before
using either file. On a report-write failure the process reports that failure
on standard output. The JSON and text pair is not guaranteed to survive a
power loss together.

Each item in `changes` has `category`, `name`, `code`, `before` and `after`.
An absent value is JSON `null`. Both reports use stable ordering and omit
timestamps and input directory paths. Metadata files may appear both as a
semantic change and as a file hash change.

| Example code | Observation |
| --- | --- |
| `FRAMEWORK_VERSION_CHANGED` | A declared shared framework version changed in the paired runtime configuration. |
| `FILE_REMOVED` | A relative file path exists only in the baseline. The baseline value is its SHA-256. |
| `DEPENDENCY_VERSION_CHANGED` | The selected target in the paired deps manifests declares a different version of the same library identity. |

Frameworks, selected-target libraries and files also have separate added and
removed codes. A roll-forward policy change or a selected deps-target change
gets its own code. File inventory compares SHA-256 at each exact relative path,
so a rename appears as removal and addition. Changes limited to formatting can
change a file hash without changing its parsed declarations. Unsupported paths,
malformed or duplicate JSON and ambiguous dependency identities make the result
incomplete. Input-specific errors can identify `baseline` or `current`. No
partial list of changes is published as a complete result.

## Upgrade from preview.2

Install SDK 10.0.404 and obtain the signed preview.3 source release. Use
`demo-compare` to try the synthetic example before comparing your own builds.
The frozen preview.2 executable bundles remain available for their existing
`inspect` and `demo` commands. Preview.3 adds a separate comparison report
schema. Existing `inspect` output still uses `release-doctor-report-v1`, and
its Python consumer remains available for that schema.

Comparison includes known frameworks, the selected deps target's library names
and versions, and file content. It does not compare the resolved dependency
graph, PE/API compatibility, installed runtimes or startup, or authenticate the
packages. Continue to use `inspect` for entry and native-header diagnostics.
No target code is loaded or executed. Limits and trusted-origin requirements
follow the [inspection contract](CONTRACT.md).

## Local comparison tests

From a fresh source directory, using Python 3.12+ for the CLI test harness:

```powershell
dotnet build src/ReleaseDoctor -c Release
python -B tests/test_comparison.py (Get-Command dotnet).Source src/ReleaseDoctor/bin/Release/net10.0/doctor.dll
```

The tests use small synthetic inputs. They verify identical inputs, separate
framework, file and dependency changes, malformed JSON, invalid paths, report
overwrite refusal, and byte-identical reports on repeated comparisons.
