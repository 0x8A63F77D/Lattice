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

Arguments: `<published-apphost> <0|1|10|30> <200|500|1000|2250|4500|9000|small|busy|all> <screening|full|scaling>
<empty-output-directory> [start-port=39300] [messages-per-second=2] [--hosts 0,1,10,30]`.

The harness runs one loopback FakeDaemon process with N consecutive listening ports.
All hosts use the same load and a fixed measurement password. Each small/busy host
has 200/4500 results (`small=200`, `busy=4500`). Numeric task tiers use the same generator. Projects, applications and versions scale at one set per 100
results; unique workunit/task names keep references consistent. The CPU-only shape
includes each emitter's unconditional fields: workunit resource bounds/version,
app-version CPU/flops, result plan class, active-task virtual/smoothed working set,
and the full GUI project-state fields (also used by `get_project_status`). Optional
flags, GPU fields, graphics URLs and nonempty command lines are absent for this
synthetic profile. Every workunit has two required inputs; app versions have an
executable and library. References have file/open names, with `main_program` only
on the executable. `copy_file` and `optional` are absent (false).

**Typical input-file count: 无权威数据 (no authoritative fleet distribution).**
BOINC emits the contents of a variable-length input vector; its emitter specifies
no typical count. Two inputs is a conservative synthetic assumption, not a claim
about real fleets. Fidelity takes priority over a requested byte target. The
small tier is about 0.22 MB. By owner ruling, busy increases to 4500 tasks to
reach 5 MB ±10% through real workunit/result instances. No references or text
padding were added for size. The increased row count changes grid reconciliation
(E3) load, so these numbers cannot be compared with the former 2000-task busy tier.

Source: local BOINC mirror commit `9e916855cdb9a85aecb11ce426a6784ff9a1d0d0`
(commit date 2026-11-24, inspected 2026-11-30). All links below are immutable and
were checked against that local checkout:

- [`WORKUNIT::write`](https://gitea.0x8a63f77d.com/0x8A63F77D/boinc/src/commit/9e916855cdb9a85aecb11ce426a6784ff9a1d0d0/client/client_types.cpp#L1317-L1369), [`FILE_REF::write`](https://gitea.0x8a63f77d.com/0x8A63F77D/boinc/src/commit/9e916855cdb9a85aecb11ce426a6784ff9a1d0d0/client/client_types.cpp#L1187-L1208)
- [`APP_VERSION::write`](https://gitea.0x8a63f77d.com/0x8A63F77D/boinc/src/commit/9e916855cdb9a85aecb11ce426a6784ff9a1d0d0/client/client_types.cpp#L1034-L1085), [`RESOURCE_USAGE::write`](https://gitea.0x8a63f77d.com/0x8A63F77D/boinc/src/commit/9e916855cdb9a85aecb11ce426a6784ff9a1d0d0/client/client_types.cpp#L824-L860)
- [`PROJECT::write_state`](https://gitea.0x8a63f77d.com/0x8A63F77D/boinc/src/commit/9e916855cdb9a85aecb11ce426a6784ff9a1d0d0/client/project.cpp#L370-L570), [`get_project_status`](https://gitea.0x8a63f77d.com/0x8A63F77D/boinc/src/commit/9e916855cdb9a85aecb11ce426a6784ff9a1d0d0/client/gui_rpc_server_ops.cpp#L144-L150)
- [`RESULT::write_gui`](https://gitea.0x8a63f77d.com/0x8A63F77D/boinc/src/commit/9e916855cdb9a85aecb11ce426a6784ff9a1d0d0/client/result.cpp#L340-L458), [`ACTIVE_TASK::write_gui`](https://gitea.0x8a63f77d.com/0x8A63F77D/boinc/src/commit/9e916855cdb9a85aecb11ce426a6784ff9a1d0d0/client/app.cpp#L846-L924)
- [`CLIENT_STATE::write_state_gui`](https://gitea.0x8a63f77d.com/0x8A63F77D/boinc/src/commit/9e916855cdb9a85aecb11ce426a6784ff9a1d0d0/client/cs_statefile.cpp#L979-L1056) emits no `file_info`.

| Metric (XML reply without framing byte) | small | busy |
| --- | ---: | ---: |
| UTF-8 bytes | 221,638 | 4,977,653 |
| Elements including client_state, excluding reply wrapper | 6,122 | 137,530 |
| project / app / app_version (each) | 2 | 45 |
| workunit / result (each) | 200 | 4,500 |
| active_task | 20 | 450 |
| file_ref | 404 | 9,090 |
| file_info | 0 | 0 |
| Longest text node (characters) | 34 | 34 |

Regression floors are 200,000 small bytes and 5,500/123,000 elements (roughly
10% below the observed element counts); busy bytes must be 4.5–5.5 MB. Text nodes
remain bounded at 256 characters. The previous 217,310-element busy shape used
36,000 workunit refs with universal optional/copy flags; these were synthetic size
inflation, not evidence about typical workunits. Raw per-tag counts are retained
with the phase 0 acceptance evidence. Messages grow at the configured rate while
results remain stable across polls.

Each project's 100 tasks comprise 10 running (with `active_task`), 70 ready to run
(downloaded, no `active_task`) and 20 completed/uploaded/ready to report. Global CPU
suspension is off. `get_results` honors `active_only` by selecting tasks with an
`active_task`, matching `CLIENT_STATE::write_tasks_gui` ([`write_tasks_gui`](https://gitea.0x8a63f77d.com/0x8A63F77D/boinc/src/commit/9e916855cdb9a85aecb11ce426a6784ff9a1d0d0/client/cs_statefile.cpp#L1058-L1074)); the GuiRpc client sends the numeric flag inside `get_results`.
`get_statistics` supplies 90 consecutive daily records per workload project, using
the fixture's day plus four credit fields (`PROJECT::write_statistics`); the real
Statistics projection and chart pipeline produce six visible 90-point series for
busy (45 histories total). Dates are fixed fixture dates, not current observations.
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
`finally` stops all collectors, then unconditionally scans by executable **full
path and creation time after this run began**, including when the target handle
was never discovered or the trace parent already exited. Paths resolve parent/leaf symlinks (including macOS /var and /tmp); Windows and macOS comparisons ignore case. Linux permits 10 ms before the recorded launch time for USER_HZ start-time rounding. Preflight refuses any existing Lattice/held instance lock, so the tolerance does not admit pre-run targets; do not start another instance during a run. Protected processes whose identity cannot be read are logged and skipped; failure to kill an identified target still preserves the journal. Older instances and
same-named executables at different paths are excluded. Orphans are killed before
draining inherited log pipes, and checked again before restoring originals. A
Dangling links, deleted link targets, and failed path resolution are unknown
identities: they never match and are never killed. Cleanup preserves the journal
if either the target path or a discovered process path cannot be resolved.
A cleanup/inspection failure leaves the recovery journal intact instead of restoring
files while a possible writer remains. After a kill failure, only a successful
status probe confirming exit permits restoration; a failed probe preserves the
journal and reports both errors. If the harness is killed,
first exit any remaining Lattice process; the next harness run automatically restores
the old journal **before** taking a fresh backup. Interrupted restoration is repeatable;
a missing original backup fails closed and leaves the journal for inspection.
On Windows, readonly originals are backed up without inheriting readonly on the
durably flushed copy; original attributes are journaled before temporarily making
files replaceable and restored with their bytes. Recovery accepts case differences
in the same Windows directory (Unix identity comparisons remain case-sensitive).

The startup-v3 / steady-state-v2 protocols use **two sequential app processes** with separate
PIDs, start/end timestamps and protocol strings in `result.json` (schema 2):

- `dotnet-trace` launches the app with the `Lattice-Startup` provider enabled before
  managed execution. Reported startup times use event timestamps minus the OS process
  start time. Diagnostic startup suspension/attachment is included, so these numbers
  must be compared using the same tool versions and launch protocol.
  The pinned collector terminates its launched child during normal cleanup. On
  Windows, the harness narrows each snapshot by executable name before checking
  full path and OS creation time while the child is alive. A leaf alias with a
  different resolved name requires the full scan. After observing collector exit,
  the harness checks once for a surviving child. If it cannot verify the live
  identity, it records the collector exit code and excludes the run. A first-frame
  event establishes rendering. Startup latency also requires the OS creation time.
  The collector's stopping-event option stops at `StartupSettled`, emitted after
  both individual milestones, or `ShellFirstFrame` for zero hosts. Tasks may populate
  before the shell callback; stopping at Tasks alone can lose the shell event.
  Its 60-second duration is a failure bound. Startup-v2 traces are not interchangeable
  with startup-v3 traces; repeat comparisons with the same instrumentation/protocol.
  Only the `Lattice-Startup` provider is requested, with a 16 MB buffer and rundown
  disabled. These startup times **include dotnet-trace handshake/startup suspension
  overhead**; use them only for relative comparisons under identical tool versions.
  The trace is decoded before a fresh steady-state app and fake daemon are launched.
  No counters run during startup. The collector stops normally before target cleanup.
  This preserves a complete nettrace end block; killing the target first can
  truncate the trace. Diagnostic tools have owned, redirected stdin pipes.
- `ShellFirstFrame` is the first `RequestAnimationFrame` callback requested after
  `ShellWindow.OnOpened`. This is an animation/render-loop milestone, not confirmation
  that the OS compositor presented pixels. `TasksGridFirstPopulated` is the first
  completed Tasks row reconciliation with a nonempty collection, not a rendered grid.
  Both events retain their own timestamps. `StartupSettled` is a third process-wide
  one-shot event, written only after both individual writes complete. The decoder
  requires exactly one of each event and settled after both (equal timestamps are
  allowed at the clock's resolution, but event order must still follow both).
  The disabled path does not allocate or register a render callback. No-host runs
  expect only the shell event, without Tasks or settled.
- The steady-state run launches the apphost directly, with no `dotnet-trace` and no
  startup EventPipe subscription/provider. After 30 seconds of **polling warmup**,
  sample working set and private bytes through `Process`; this is not an idle
  measurement when hosts are attached. Then attach `dotnet-counters` for 120 seconds
  (`screening`) or 600 seconds (`full`) of 1-second
  `EventCounters\System.Runtime` counters. Explicit EventCounters selection avoids
  .NET 10's preference for Meter instruments with different names.
  `dotnet-counters` itself subscribes over EventPipe and adds overhead; that overhead
  has not been quantified. There is no simultaneous trace session. If a repeated
  comparison establishes measurable counters overhead, add a separate Process-only
  control launch before interpreting gains; pre-attachment samples alone cannot
  establish its magnitude (warmup/GC changes confound that comparison).
- `screening` is one short startup run plus one two-minute steady-state polling
  window, after warmup. `full` is for the base tree and final adopted combination:
  one startup run plus a fresh process with a ten-minute counter window, kept alive
  until one hour from creation for the final memory sample. Counters exit after
  ten minutes; no trace/counters collector remains for the rest of the hour.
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

`tests/Lattice.Tests/fixtures/perf/result-runs.json` is a small **synthetic schema
fixture**, not measured performance or an issue baseline. The sibling counters
fixture exercises display units, zero values and unrelated-provider filtering.
Real `startup` measurements belong exclusively to the startup PID;
`steadyState` contains the other PID's warmup/polling/hour memory and counters.
Result assembly validates positive PIDs, start <= end, and the exact protocol for each run. The same PID is accepted only for disjoint intervals (OS PID reuse); the same actual process has the same OS creation timestamp and thus overlapping intervals, so it remains rejected. For distinct PIDs, sequential launch timestamps allow at most one second of UTC rollback; larger overlap is rejected. A clock discontinuity that reverses a run itself is invalid. Do not compare
v1 single-process numbers directly to v2 numbers.

## Native AOT measurement limits (AOT 测量限制)

Windows verification on 2026-11-29: SDK 10.0.404 / runtime and ILCompiler 10.0.15,
win-x64 Windows 10.0.26300, Visual Studio 18 Community C++ toolchain installed,
dotnet-counters/dotnet-trace 10.0.750501. A temporary `net10.0` console project
outside the repository used `PublishAot=true`, an owned/open stdin for
`Console.ReadLine()`, and a custom `Lattice-AotProbe` EventSource emitting `Tick`
every 250 ms. Every executable printed `dynamicCode=False`. No product AOT,
trimming, EventSourceSupport or runtime settings were changed by this experiment.

| Probe publish properties | counters attach | trace launching apphost |
| --- | --- | --- |
| Default `PublishAot=true` | No data/output within the 20 s bound; attempt terminated | Exit 2 after 10.35 s: target failed to connect to diagnostics port / TimeoutException |
| Plus `EventSourceSupport=true` | Exit 0; all seven required counters, three samples each | Exit 0; decoded 13 `Lattice-AotProbe/Tick` events in 3 s |
| Plus `EventSourceSupport=true;EnableEventPipe=true` | Exit 0; all seven required counters, three samples each | Exit 0; decoded 13 Tick events in 3 s |

Commands (replace `<probe>`/`<out>` with isolated temporary paths; each collection
has its own output file, and tools are run from this repo to use the pinned manifest):

```sh
dotnet publish <probe>/AotProbe.csproj -c Release -r win-x64 -o <probe>/default
dotnet publish <probe>/AotProbe.csproj -c Release -r win-x64 -p:EventSourceSupport=true -o <probe>/eventsource
dotnet publish <probe>/AotProbe.csproj -c Release -r win-x64 -p:EventSourceSupport=true -p:EnableEventPipe=true -o <probe>/eventpipe
# Start each variant directly, keep stdin open, then use its actual PID:
dotnet dotnet-counters collect --process-id <pid> --counters 'EventCounters\System.Runtime[gc-heap-size,working-set,alloc-rate,gen-0-gc-count,gen-1-gc-count,gen-2-gc-count,cpu-usage]' --refresh-interval 1 --format json --duration 00:00:00:03 --output <out>/counters.json
# Independently launch the same variant under trace:
dotnet dotnet-trace collect --providers Lattice-AotProbe:0xffffffffffffffff:4 --rundown false --duration 00:00:00:03 --show-child-io --output <out>/probe.nettrace -- <probe>/<variant>/AotProbe.exe
```

The installed `Microsoft.NETCore.Native.Windows.targets` lines 32–33 select
`eventpipe-enabled` from **EventSourceSupport**; the compiler targets contain no
`EnableEventPipe` reference. Adding that latter property produced a byte-identical
executable (SHA-256 `eb333cb4b8a2f17520ec0ecdb08f2d0226c829160a409e5efb1a827d8b0f33b8`),
so it was not an additional effective switch. This matches Microsoft's
[Native AOT diagnostics documentation](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/diagnostics):
EventPipe is optional and enabled through EventSourceSupport.

The default probe cannot use this harness's diagnostics protocol on this Windows
configuration; **Native AOT with EventSourceSupport can**, including actual custom
events and the required counters. This does not establish Avalonia/dependency AOT
compatibility, macOS/Linux behavior, or equal memory cost between diagnostics-enabled
and default AOT binaries. Record the effective property on any later measured AOT
artifact; enabling diagnostics changes that artifact and its footprint.

For default AOT or any target without diagnostic IPC, the future fallback is a
separate direct run sampling working set/private bytes with `Process`, without
counters. Startup milestones would need process-internal timestamped file/stdout
records instead of EventPipe, joined to OS process creation time. This round only
documents that fallback; it does not implement it or invent missing GC/allocation
metrics. Full commands, stdout/stderr, hashes and decoded events from this local
experiment are retained in `artifacts/round2-aot*` (ignored evidence, not test fixtures).

An instrumented phase 0 acceptance run validates the harness. It is **not** the
issue's `origin/main` before-baseline. Establish that baseline from the base tree,
record its commit and artifact hash, and use this same protocol for later comparisons.

## First-run exit investigation (2026-11-30)

The original `artifacts/screening-win-1-busy` failure was **not** a secondary
instance returning from activation. The original session transcript (run 108)
records measured PID **8788**. Re-decoding its retained, complete nettrace gives
PID 8788 `ShellFirstFrame` at `2026-11-29T12:47:47.8107356Z` and
`TasksGridFirstPopulated` at `12:47:48.1367910Z`. Counters continued from
`12:48:17` through `12:49:54` (679 counter events). The single-instance return
in `src/Lattice.App/Program.cs` occurs before Avalonia initialization; a secondary
cannot emit either UI milestone. Thus the measured process passed that guard and
later exited cleanly during polling. Exit code 0 alone does not identify a collision.

The retained trace requests only startup events, and the old failure record has
no shutdown reason or exit initiator. Those records cannot distinguish a user/UI
shutdown from diagnostic-console lifetime interaction; neither is established as
the cause. No product defect is demonstrated. This is an explicit evidence limit,
not a diagnosis of a single-instance or product bug. The v2 protocol separates
startup and steady-state lifetimes and refuses existing instances before launch.

## Task and host scaling

Numeric task tiers are `200`, `500`, `1000`, `2250`, `4500`, `9000` per host.
Legacy `small` and `busy` are exact aliases for 200 and 4500. Normal screening/full
runs accept any tier; `all` is valid only for scaling. Each ten tasks have one
running, seven ready and two completed; a partial project group preserves this mix.

| Tasks per host | UTF-8 get_state bytes | XML elements | file_ref | Projects | active_task |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 200 | 221,638 | 6,122 | 404 | 2 | 20 |
| 500 | 553,453 | 15,290 | 1,010 | 5 | 50 |
| 1000 | 1,106,478 | 30,570 | 2,020 | 10 | 100 |
| 2250 | 2,490,258 | 68,803 | 4,546 | 23 | 225 |
| 4500 | 4,977,653 | 137,530 | 9,090 | 45 | 450 |
| 9000 | 9,954,878 | 275,050 | 18,180 | 90 | 900 |

Each tier has exactly that many workunits/results, one app/version per project,
no file_info, and a longest text node of 34 characters. Tests check bytes per task
against the 4500 tier within ±3%; sizes above are measured, without the framing byte.

```sh
# Six task tiers, one host, one fresh steady-state app per tier:
dotnet run --project tools/Lattice.PerfHarness -c Release --no-build -- <apphost> 1 all scaling artifacts/scaling-tasks
# Host scaling at one fixed tier (implementation/test support; baseline runs later):
dotnet run --project tools/Lattice.PerfHarness -c Release --no-build -- <apphost> 1 busy scaling artifacts/scaling-hosts --hosts 0,1,10,30
```

Scaling uses **10 seconds of polling warmup plus 30 seconds of 1-second counters**
per point, with a fresh direct apphost and daemon, no startup trace. The two-run
screening/full protocol is unchanged. Each point preserves its schema-3 result,
raw counters, process samples and logs; `scaling-summary.json` joins host count,
task count, payload bytes/elements, polling-end working set/private bytes, sampled
steady-state GC heap max (decimal MB), summed allocation samples (bytes), actual
counter sample count and observed collection duration. Allocation sums are limited
to observed intervals, with the same initial partial-interval caveat as screening.

**Initial connection/get_state GC peak: 无法稳定采集.** The first reply can be parsed
before counters attach. Its heap max and allocation fields are explicitly null,
with this reason in the summary. The post-warmup GC max is a steady-state sample,
not the parser's transient peak; no payload-memory multiplier or first-parse latency
is inferred from it. E1 still needs an attach-before-connect protocol or a dedicated
memory profile. This round changes no product connection logic to manufacture a peak.

Task slopes group points by host count; host slopes group by task tier. Ordinary
least squares uses all successful points and records the actual number of points;
fewer than three points or zero X variance yields null. Task slopes report marginal
working-set bytes and GC-heap MB per 1000 tasks; host slopes use one host. Each point
is one observation in increasing tier order, so slopes are exploratory and include
grid/daemon-state effects, GC noise and diagnostic overhead. They do not establish
a causal parsing cost. On any failed point the matrix stops, writes the partial
summary and exits nonzero, preserving failure/journal evidence.

## Manual CI measurement

`.github/workflows/perf-measure.yml` is workflow_dispatch only, with product ref,
host count, task tier, screening/full/scaling/drain mode and optional scaling host counts.
It uses windows-latest/win-x64, ubuntu-latest/linux-x64 and macos-latest/osx-arm64.
For all six scaling tiers select `tasks=all`; a numeric tier or alias selects one
tier (useful with a host-count matrix).

The workflow checks out **product code from the requested ref** with full MinVer
history and measurement tools from the dispatched workflow commit. For screening, full and scaling it applies
only the pinned startup-v3 instrumentation patch to the base product (or verifies
that exact instrumentation is already present). The two original probes originated
in commit `68b36d595c31ebb8b67d9c92154b939f821b3837`; startup-v3 adds the settled event.
The exact patch is tracked as `startup-events.patch` beside this README, so a
squash merge need not retain the original local commit object. Its SHA-256 is
recorded in provenance along with `instrumentationOriginCommit` and the tooling
commit that supplies the complete patch. The origin commit alone does not identify
the startup-v3 patch.
It never copies current-branch product files over the base. Any patch conflict
fails closed. Tool sources, embedded daemon fixtures and the pinned tool manifest
are overlaid separately; no AOT/GC/trimming/publish properties change. Artifacts
include base/tool/probe commit IDs, the probe patch, the actual product diff,
publish/build/harness logs and every result/raw file.

These before numbers are explicitly **base ref plus identical startup instrumentation**,
not pristine uninstrumented binaries. Preserve `provenance.json` and binary hashes
when comparing later trees. The ref's product implementations remain the baseline;
no proposed optimization is overlaid. The result's conservative infrastructure
label is retained; the sidecar supplies source provenance for later baseline review.

Existing CI runs Avalonia's headless test platform; visual-tests is macOS only.
This job runs the real Linux apphost under Xvfb with X11/font dependencies. Runner
accounts are expected to have no login entry or live Lattice; the normal harness
guards still apply. Local YAML, actionlint and shell parsing plus a base-tree patch
exercise are static validation only. **未在 runner 上实跑 (not exercised on runners).**

### Stop producers and verify UI drain (#247)

Dispatch `perf-measure.yml` in `drain` mode for a nonempty fleet. Run the same tooling
commit on both product SHAs. The workflow applies `drain-probe.patch` only to the
measurement checkout and compiles its pinned `DrainProtocol.cs` into the app. Both
source assets and hashes accompany the product/tool SHAs and actual product diff
in the artifact. Normal app builds and the screening, full and scaling protocols
use their existing instrumentation.

A fresh visible Tasks process polls the usual fixture for 30 seconds of warmup and
60 configured seconds of active counters. At counter completion the harness signals
the same process to stop production. Each distinct monitor parks at its existing
`PollBeforeWait` probe, after its final message/status/snapshot callbacks. Connections,
cached snapshots, view models and grid stay alive. Every monitor must park within
120 seconds. A FIFO sentinel on the dispatcher used by HostStore must then run within
600 seconds. The harness watchdog allows 790 seconds from the stop request, including
the quiet window and reporting time. The sentinel observes the completed synchronous view-model subscribers.
The harness requires connected entries, reference identity with each monitor's final
snapshot, and the expected total number of task rows in both snapshots and the grid.

`drain-progress.json` is replaced atomically after the stop request, last producer,
UI fence and quiet window. Its phase history includes the PID, process start UTC,
parked-host count, posted/completed work, memory and grid milestones observed so far.
A timeout adds the failed stage and a current checkpoint before `drain-error.txt`
is published. Use the last completed phase to distinguish a slow producer from UI
backlog, including runs without a final result.

`drain-result.json` contains the in-process stop, last-producer, UI fence and
60-second quiet-end checkpoints. Accepted and completed HostStore posts must match
at the fence and remain unchanged through the quiet window. These counts include
the currently executing callback. A zero difference at the stop request means the
sample had no observable dispatcher backlog at that instant. The two grid milestones
record milliseconds from OS process creation and rows reconciled in the first
nonempty store notification and first complete fleet notification. These timings
come from the direct diagnostic launch, separately from the startup trace protocol.

Join `drain-process-samples.json` (1 Hz OS working set and private bytes, including
one sample just before the request) to checkpoints using the steady-state process
start UTC in `result.json`. The checkpoints also record estimated managed bytes
(`GC.GetTotalMemory(false)`) and cumulative generation-2 collections. The normal UI clock and time-driven Tasks rebuilds remain active in this window. The drain
assertion uses the FIFO fence and final UI state. Report memory changes separately,
including a flat or higher endpoint, since the runtime and OS may retain committed
memory. No phase requests a collection or trims the working set. A timed-out or
incomplete run fails and preserves the failure and available process samples.
