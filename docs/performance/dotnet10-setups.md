# .NET 10 publishing setup experiment (#240)

This is the reproducible experiment protocol for [#240](https://github.com/0x8A63F77D/Lattice/issues/240),
a sub-issue of #225. Live execution status belongs in Project #1.
The experiment does not change the product's release defaults.

## Fixed toolchain and comparisons

Use SDK **10.0.404**, runtime and ILCompiler **10.0.15**. All rows publish
self-contained Release builds with `EventSourceSupport=true`, a folder layout
(`PublishSingleFile=false`), and unchanged GC/polling settings. A is the matched
comparison baseline; the phase 0 single-file release baseline remains a separate
deployment measurement.

| ID | Runtime | Optimization preference | Static PGO |
| --- | --- | --- | --- |
| A | JIT, tiered compilation, Quick JIT and Dynamic PGO | SDK Release | N/A |
| B | Native AOT | Balanced (unset preference) | Explicitly off |
| C | Native AOT | Size | Explicitly off |
| D | Native AOT | Size | On only with a verified stock profile |
| E | Native AOT | Speed | Explicitly off |
| F | Native AOT | Speed | On only with a verified stock profile |
| G, optional | ReadyToRun plus JIT Dynamic PGO | SDK Release | N/A |

The Native AOT rows override the app project's `PublishTrimmed=false` with
`PublishTrimmed=true`. They also set `PublishReadyToRun=false`. Explicit
`IlcPgoOptimize=false` is needed for E: Speed otherwise defaults it to true.
The preferences include the toolchain's associated defaults, such as Windows
Size dehydration and Speed's native sorting implementation; this experiment
compares those publishing configurations rather than one isolated JIT switch.

Native AOT rows set `TrimmerSingleWarn=false` so ILC reports individual trim and
AOT diagnostics for dependencies that use the default warning policy. This omits
the global `--singlewarn` flag. The warning-as-error gate and optimization flags
remain in force.

### Stock static-profile availability

The actual 10.0.15 NuGet package inventory contains **no `.mibc` files** in the
RID-neutral ILCompiler package or any of its Windows, Linux and macOS x64/arm64
runtime packs. The downloadable archive URLs, sizes, SHA-256 hashes and ZIP-entry
counts are retained in [ilcompiler-10.0.15-inventory.json](ilcompiler-10.0.15-inventory.json).
Reproduce the archive inspection from the repository root:

```sh
python scripts/inventory-ilcompiler-mibc.py --version 10.0.15
```

Native AOT's default profile path is the selected ILCompiler pack's `mibc/`
directory. Therefore `IlcPgoOptimize=true` by itself does not provide a static
PGO comparison on these packages. D/F remain visible report rows, marked
unavailable when the resolved profile inventory is empty. A successfully
evaluated property must not turn them into measured PGO results. The first
round neither trains a custom MIBC nor substitutes an unrelated profile.

CoreCLR's separate `tools/StandardOptimizationData.mibc` is used by the SDK's
ReadyToRun path; its presence is not evidence that Native AOT consumed it.

Primary, version-pinned implementation references:

- [SDK bundled pack versions](https://github.com/dotnet/sdk/blob/v10.0.404/src/Installer/redist-installer/targets/GenerateBundledVersions.targets).
- [Native AOT defaults and MIBC selection](https://github.com/dotnet/runtime/blob/v10.0.15/src/coreclr/nativeaot/BuildIntegration/Microsoft.NETCore.Native.targets):
  `IlcPgoOptimize`, `IlcMibcPath`, `MibcFile`, `--mibc`, `--Os` and `--Ot`.
- [ILCompiler pack resolution](https://github.com/dotnet/runtime/blob/v10.0.15/src/coreclr/nativeaot/BuildIntegration/Microsoft.DotNet.ILCompiler.SingleEntry.targets).
- [Shipping ILCompiler package contents](https://github.com/dotnet/runtime/blob/v10.0.15/src/installer/pkg/projects/Microsoft.DotNet.ILCompiler/Microsoft.DotNet.ILCompiler.pkgproj).

If a future experiment supplies a profile, retain its hash, training provenance,
the exact compiler response file and a successful compiler invocation. Reading a
profile does not prove it covers the application methods; representative-method
coverage needs separate codegen/profile evidence.

## Running the matrix

Restore the manifest tools and build the harness using the fixed SDK. Run from
the repository root. The output directory must be empty and outside source or
publish inputs; each row gets separate intermediate, publish and evidence paths.
Use a dedicated worktree and keep its product sources and build configuration
unchanged throughout a local matrix. Hosted runs use a disposable checkout;
the local runner's initial source snapshot is not a lock against concurrent edits.

```sh
export AVALONIA_TELEMETRY_OPTOUT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet tool restore
dotnet build tools/Lattice.PerfHarness -c Release -warnaserror --disable-build-servers -m:1
dotnet exec --fx-version 10.0.15 tools/Lattice.PerfHarness/bin/Release/net10.0/Lattice.PerfHarness.dll \
  setups "$PWD" linux-x64 /tmp/lattice-setups \
  --setups A,B,C,D,E,F --hosts 1 --load busy --mode screening --repeats 1
```

Windows uses `win-x64`; Apple Silicon uses `osx-arm64`. The first decision pass
is Windows; other RIDs establish candidate portability and per-platform limits.
A Linux GUI measurement needs an X11 display, for example the same Xvfb screen
used in the workflow. `--mode publish-only` audits restore, compilation and
configuration evidence without claiming startup or memory measurements.
The runner also disables Avalonia and .NET CLI build telemetry for its child
processes and records those settings in the experiment provenance.

In **Manual performance measurement**, set `setups` to a comma-separated subset
of A–G. Leave it empty to retain the phase 0 workflow. The selected workflow
commit supplies tools; `target_ref` supplies product code plus the pinned startup
instrumentation. Setup dispatches pin the SDK in their disposable measured
checkout and upload the source provenance, build/restore logs, binlogs, compiler
evidence, raw measurement files and comparison summaries. Intermediate and
published binaries are excluded from the artifact upload.

Each RID runs its selected rows and repeats sequentially. An independently
blocked build does not manufacture zeros or prevent reporting other rows.
A failed measurement or uncertain cleanup stops further measurement launches.
A table containing blocked rows is a report of those blockers, not a green
performance or compatibility verdict.

Full runs are reserved for the baseline and final candidate: one repeat and at
most two rows per dispatch. Use short screening runs first. Local startup control
measurements need at least five runs per compared configuration, with median and
range. When A is selected, screening uses at least two A repeats in that same job
to estimate noise; `--repeats 5` still means five, not six. Other rows use the
requested repeat count. A subset that omits A reports no baseline deltas, and a
separate hosted runner's A is not treated as a same-machine control. One
observation per other point only identifies trends.

## Evidence and interpretation

Use apphost hashes, source SHA, exact toolchain, evaluated properties and compiler
inputs to identify a row. Preserve first-frame and first-populated-grid timings
separately. The former is a render-loop callback; the latter is row reconciliation,
not proof that the OS compositor displayed pixels. Both include the existing
trace launch/handshake overhead. Compare only identical measurement protocols.

Memory/CPU and GC counters come from the fresh steady-state process. Do not
compare macOS's observed zero `PrivateMemorySize64` with valid Windows private
bytes: it is unavailable until #241 supplies an appropriate measurement. Record
missing counters or an uncaptured initial `get_state` peak as unavailable.

The first phase 0 CI screening baseline is retained on
[#225](https://github.com/0x8A63F77D/Lattice/issues/225#issuecomment-7274439187).
Its repeated identical-source runs showed substantial startup and early working
set variation. Adopt a configuration only after its gain exceeds the variation
under matching source, packaging, machine and workload conditions.

The existing harness does not measure UI-operation latency or GC committed
memory, and a screening run does not establish one-hour growth or a complete
application walkthrough. Those remain explicit adoption gates; successful Tasks
monitoring is not a substitute for exercising Statistics, settings and controls.

## Initial compatibility evidence

A clean-source `cfaf6dd` Linux AOT Size publish with the pinned toolchain,
`PublishTrimmed=true`, `EventSourceSupport=true`, `IlcPgoOptimize=false` and
`-warnaserror` exposed these product diagnostics:

| Location | Diagnostics | Cause |
| --- | --- | --- |
| `Lattice.Core/LatticeConfig.cs` | IL2026, IL3050 | Reflection-based JSON serialize/deserialize overloads |
| `Lattice.App/Infrastructure/UiStateStore.cs` | IL2026, IL3050 | JSON overloads and nongeneric enum converter |
| `Lattice.App/Views/BandFace.cs` | IL2075 | Runtime-type property reflection lacks trimming annotations |

The local sandbox also rejected an MSBuild task-host launch (MSB4216/MSB4027),
so it did not establish successful linking or exhaustive dependency compatibility.
The retained per-row logs distinguish product diagnostics from environment
failures. Fixes for these compatibility paths belong in separately reviewed PRs
under #225; the experiment does not suppress the warning gate to obtain numbers.
