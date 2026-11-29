# Phase 0 performance measurements (#225)

These tools build measurement infrastructure only. They do not enable trimming, AOT,
ReadyToRun, change GC settings, or optimize polling. Run the commands from the repository
root using .NET 10. Diagnostic tool versions are pinned in `.config/dotnet-tools.json`;
the existing Stryker entry is preserved.

```sh
dotnet tool restore
dotnet build Lattice.sln -c Release -warnaserror
dotnet publish src/Lattice.App -c Release -r win-x64
dotnet run --project tools/Lattice.PerfHarness -c Release --no-build -- src/Lattice.App/bin/Release/net10.0/win-x64/publish/Lattice.exe 1 busy screening artifacts/screening-win-1-busy
```

On macOS/Linux, publish for the local RID and pass the native `Lattice` apphost
inside the published directory (or macOS bundle). Launcher scripts, `dotnet Lattice.dll`,
and the outer AppImage wrapper are not supported measurement targets. Other OSes have
not yet been exercised by the phase 0 Windows acceptance run.

Arguments: `<published-apphost> <0|1|10|30> <small|busy> <screening|full>
<empty-output-directory> [start-port=39300] [messages-per-second=2]`.

The harness runs one loopback FakeDaemon process with N consecutive listening ports.
All hosts use the same load and a fixed measurement password. Each small/busy host
has 200/2000 results and about 0.5/5 decimal MB of `get_state` XML. Projects,
applications and versions scale at one set per 100 results; unique workunit/task
names keep all references consistent. Each workunit has 18 input `file_ref`s;
each app version has an executable and a library reference. Each reference has a
short `file_name`/`open_name`, `copy_file`, and (for inputs) `optional`; only the
executable has `main_program`. Counts control size, with no long text padding.
These are synthetic file counts, not an observed fleet distribution. Shapes come
from the protocol test fixtures and BOINC's emitter. Results are
stable across polls; messages grow at the requested rate. This is a reproducible
synthetic workload, not a claim about the distribution of a real BOINC fleet.
BOINC `get_state` does not contain `file_info`: see
[`CLIENT_STATE::write_state_gui`, cs_statefile.cpp lines 952–1025](https://github.com/BOINC/boinc/blob/master/client/cs_statefile.cpp#L952-L1025).
References are emitted by `APP_VERSION::write` and `WORKUNIT::write` through
[`FILE_REF::write`, client_types.cpp lines 1134–1153](https://github.com/BOINC/boinc/blob/master/client/client_types.cpp#L1134-L1153)
(source checked 2026-11-29). Measured small/busy state replies are 512,022/5,116,368
UTF-8 bytes, 21,740/217,310 elements (excluding the reply wrapper), with maximum text
length 34. Tests require 15,000/150,000 elements, below those measured counts, and
text nodes no longer than 256 characters. Both sizes are within ±10% of 0.5/5 MB.
There are 3,604/36,040 `file_ref`s and zero `file_info`s. The original 150,000
busy-element floor remains conservative after introducing the mixed task states.

Each project's 100 tasks comprise 10 running (with `active_task`), 70 ready to run
(downloaded, no `active_task`) and 20 completed/uploaded/ready to report. Global CPU
suspension is off. `get_results` honors `active_only` by selecting tasks with an
`active_task`, matching `CLIENT_STATE::write_tasks_gui` (cs_statefile.cpp lines
1028–1042); the GuiRpc client sends the numeric flag inside `get_results`.
`get_statistics` supplies 90 consecutive daily records per workload project, using
the fixture's day plus four credit fields (`PROJECT::write_statistics`); the real
Statistics projection and chart pipeline produce six visible 90-point series for
busy (20 histories total). Dates are fixed fixture dates, not current observations.
Each project has three fixture-shaped transfers with matching project URLs/names
and project-local endpoints. This enables chart data paths; the measurement's
default visible page is still Tasks, so this does not measure an interactive
Statistics page walkthrough.

Standalone daemon and manual real-client smoke:

```sh
dotnet run --project tools/Lattice.FakeDaemon -c Release --no-build -- 39300 1 busy lattice-perf 2
# In a second shell:
dotnet run --project tools/Lattice.SmokeTest -c Release --no-build -- 127.0.0.1 39300 --password=lattice-perf
```

Each request/reply ends in byte `0x03`. Auth uses per-connection nonces and
MD5(nonce + UTF-8 password); empty-password loopback reads also work. Measurement
peers implement auth, version exchange and all read-only polling RPCs, and reject
unsupported operations with an XML error. They do not simulate control operations.

The harness refuses an already running Lattice (including a tray-resident apphost),
serializes concurrent harnesses with an OS file lock, and refuses an existing
start-at-login registration: the app's normal path-healing would otherwise repoint
that registration to the measured binary. Use a separate OS test account when the
normal installation must stay running or registered. Do not launch another Lattice
while a measurement is active.

Configuration paths are the normal product paths: `<ApplicationData>/Lattice/config.json`
and its sibling `ui-state.json`. No environment variable overrides are introduced.
Before replacement, both original byte sequences (or absence) are durably journaled
under `<temp>/Lattice.PerfHarness-<config-path-hash>/originals`, printed at launch.
The journal's `ready.json` is committed only after both backups are complete.
`finally` stops the target before restoring originals. If the harness is killed,
first exit any remaining Lattice process; the next harness run automatically restores
the old journal **before** taking a fresh backup. Interrupted restoration is repeatable;
a missing original backup fails closed and leaves the journal for inspection.

The measurement protocol is fixed for comparisons:

- `dotnet-trace` launches the app with the `Lattice-Startup` provider enabled before
  managed execution. Reported startup times use event timestamps minus the OS process
  start time. Diagnostic startup suspension/attachment is included, so these numbers
  must be compared using the same tool versions and launch protocol.
  The collector stops normally at 3 minutes (`screening`) or 61 minutes (`full`),
  after the last measurement, before the harness terminates any surviving target.
  This preserves a complete nettrace end block; killing the target first can
  truncate the trace. Diagnostic tools have owned, redirected stdin pipes.
- `ShellFirstFrame` is the first `RequestAnimationFrame` callback requested after
  `ShellWindow.OnOpened`. This is an animation/render-loop milestone, not confirmation
  that the OS compositor presented pixels. `TasksGridFirstPopulated` is the first
  completed Tasks row reconciliation with a nonempty collection, not a rendered grid.
  Both events are process-wide and emit at most once; the disabled path does not
  allocate or register a render callback. No-host runs expect no Tasks event.
- At 30 seconds from process start, sample working set and private bytes through
  `Process`. Collect 120 seconds (`screening`) or 600 seconds (`full`) of 1-second
  `EventCounters\System.Runtime` counters. Explicit EventCounters selection avoids
  .NET 10's preference for Meter instruments with different names.
- Preserve `gc-heap-size`, `working-set`, `alloc-rate`, gen0/1/2 collection counts and
  `cpu-usage` in `counters.json`, with display units intact. `result.json` contains
  first/last/mean/min/max/sum and sample counts. Rate counters use a 1-second interval;
  sums of their samples represent counts/allocated bytes over the observed samples,
  not an extrapolation to unobserved time. The initial counter sample can cover less
  than an interval. Mean allocation and CPU rates describe the collection window.
- `process-samples.json` independently records working set/private bytes each second
  during polling. Process CPU is normalized by logical CPU count. A full run keeps
  polling the same process until one hour from its creation, then records memory.
  No forced GC is requested. Fleet CPU from the fake daemon belongs to a separate process.
- `result.json` also records UTC date, OS, architecture, runtime, host/load/message
  rate, tool versions, executable SHA-256 and size, and total publish-directory size.
  Raw trace/counters and stdout/stderr logs remain beside it. Missing startup events
  or any required counter cause failure, not fabricated zeros. A failure inside the
  run writes `failure.json` with the failed stage.

An instrumented phase 0 acceptance run validates the harness. It is **not** the
issue's `origin/main` before-baseline. Establish that baseline from the base tree,
record its commit and artifact hash, and use this same protocol for later comparisons.
