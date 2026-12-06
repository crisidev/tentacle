# Changelog

Every artifact (the plugin, the `tentacle` binary and the worker mod image) shares one
version. The plugin's own changelog in `build.yaml` carries the latest entry.

## 2.2.2

- Cross-vendor transcoding and trickplay take **HDR** sources (HDR10, HDR10+, HLG) to an
  AMD tentacle whose GPU tone-maps them the way Jellyfin does: the agent runs Jellyfin's
  Vulkan pipeline (VAAPI decoding, Vulkan through DRM, libplacebo) on a generated HDR10
  sample at start, and reports it (`tonemap:vulkan` in `tentacle_node_capability` and in
  its GPU log line). Jellyfin then builds the job with tone-mapping on, as the server has
  it (its VPP tone-mapping included). Tested on AMD Van Gogh and Renoir: thumbnails and
  transcodes of a 4K HDR10 film look like the server's. SDR jobs are built as before.
- Any other HDR stays on the server's vendor, for trickplay too: no tentacle is picked
  for it, so it no longer counts as `skipped:hdr` either. Before, HDR trickplay was
  rebuilt for AMD without tone-mapping, only labelling the frames BT.709, so the
  thumbnails came out washed out.
- An agent of this version reports the new GPU field to an older server, which ignores it.

## 2.2.1

- New metric `tentacle_cross_vendor_mode{mode}`: the cross-vendor mode in effect (its own
  setting, never further than `tentacle_placement_mode`).
- A check that does not apply to a tentacle (the server's hardware test on one with no GPU
  or another vendor's GPU) is marked as not tested instead of failed: the plugin's page
  shows it as such, the verification log line no longer lists it as a failure, and
  `tentacle_node_check` leaves it out (it was an optional check at 0, which dashboards
  showed as failing for good).
- New alerts: `TentacleCrossVendorNotRebuilding` (jobs picked for another vendor's GPU for
  6h and none rebuilt, the usual sign that a Jellyfin upgrade changed its command lines)
  and `TentacleCrossVendorRefused`.
- The Grafana board has a Cross-vendor row (decisions over time and over the range, by
  outcome), the cross-vendor mode beside the placement mode, job durations by kind and
  node, and each tentacle's GPU in the nodes table.

## 2.2.0

Tried first as 2.2.0-beta1, a pre-release. A beta install carries the same plugin
version as this release (2.2.0.1, 2.2.0.0 for Jellyfin 10.11), so Jellyfin does not
replace it: install 2.2.0 by hand once, then it updates itself as before.

- Cross-vendor transcoding covers **trickplay** too (same Off / Shadow / Active setting):
  a trickplay job may run on a tentacle with another vendor's GPU, within its background
  slots. Jellyfin builds and starts trickplay inside its media encoder, so the plugin
  predicts the command line (the same `EncodingHelper` calls, with the server's settings
  and with the tentacle's), and the broker runs the rebuild only for a shim that brings
  exactly the prediction, output directory aside. Anything else runs as Jellyfin built
  it; a tentacle gone by then means the server's own command line runs.
- `tentacle_cross_vendor_total` has a `kind` label (`Transcode`, `Trickplay`).
- On AMD tentacles (VAAPI has no JPEG encoder there) Jellyfin's trickplay rebuild
  decodes and scales on the GPU and encodes the JPEG tiles on the CPU, so it is slower
  than an Intel tentacle's (about 2× in a first trial), at background priority.

## 2.1.0

Tried first as 2.1.0-beta1, a pre-release. A beta install carries the same plugin
version as this release (2.1.0.1, 2.1.0.0 for Jellyfin 10.11), so Jellyfin does not
replace it: install 2.1.0 by hand once, then it updates itself as before.

- Experimental, Jellyfin 12.1+, Off by default: **cross-vendor transcoding**, with its
  own Off / Shadow / Active setting that never goes further than "Where jobs run" (the
  lesser of the two applies, and the dashboard says which one limits it). In Shadow the
  rebuilt command line is recorded while the job runs as Jellyfin built it, placed by
  the usual rules, even when jobs otherwise run for real. A tentacle
  whose GPU is another vendor's than the server's (AMD or NVIDIA for an Intel server) is
  tested with its own hardware type (VAAPI, NVENC), and playback transcodes of SDR
  sources may go there: the plugin rebuilds the transcode with Jellyfin's own
  `EncodingHelper` for that GPU, and only when every GPU-dependent part of the command
  line Jellyfin built is found exactly as expected. Anything else stays as built. New metric
  `tentacle_cross_vendor_total`, placement reason `cross-vendor:<vendor>-<api>`.
  Trickplay, extraction, audio analysis and HDR sources keep the same-vendor rule.
  A tentacle's GPU facts are untrusted input there: malformed ones are dropped (the
  tentacle stays CPU-only), a rebuilt command line must equal Jellyfin's except for the
  GPU's options, and the broker refuses a shim whose command line is not the recorded
  rebuild. The tentacle's VAAPI render node is always named in its command line:
  Jellyfin only writes it when that device file exists on the server.
- Unknown placement modes (a number posted to the configuration API) count as Off.
- Releases can be pre-releases (`X.Y.Z-suffix`): assembly and plugin versions take the
  numeric part, the zips, images and reported version the full one.

## 2.0.3

- Jellyfin's installed-plugins list shows the build's full version, as the catalog does:
  `X.Y.Z.1` for Jellyfin 12.1+, `X.Y.Z.0` for 10.11. It reads the DLL's assembly
  version, which was `X.Y.Z.0` in both builds, so the 12 build showed as `.0`.
  Cosmetic: the right build was installed and updated either way.

## 2.0.2

- The plugin is installed with automatic updates on: Jellyfin's **Update Plugins**
  scheduled task installs new releases, which take effect after Jellyfin restarts.
  Until now every install carried `autoUpdate: false` in its `meta.json`, so the task
  skipped Tentacle and each update was a manual install. Moving to 2.0.2 is the last
  manual one (Dashboard → Plugins, Tentacle, version 2.0.2).

## 2.0.1

- Fix: after Jellyfin's own restart (Dashboard → Restart, or a plugin update), the
  metrics stayed at the previous broker's final state: `tentacle_broker_up 0` and every
  tentacle `Disconnected`, so TentacleBrokerDown and TentacleNodeDown fired while jobs
  ran fine. Jellyfin restarts in-process and the old broker's collect callback, which
  prometheus-net cannot remove, ran last on every scrape. A stopped broker now stays
  quiet. Restarting the container was the workaround.

## 2.0.0

- The server needs only the plugin: no more server mod. The plugin ships the shim for
  amd64 and arm64, installs it into `<data>/tentacle/bin` when Jellyfin starts, and
  puts it in front of Jellyfin's ffmpeg, so any Jellyfin on Linux works (the
  official image, LinuxServer's, distro packages). Pointing `JELLYFIN_FFMPEG`
  (`FFMPEG_PATH` in the LinuxServer image) at the shim is the supported alternative;
  when neither works, the dashboard says why and every job runs on the server.
- Jellyfin 10.11 support: the plugin is also built for 10.11 (net9.0). The repository
  lists both builds, `X.Y.Z.1` for Jellyfin 12.1 and later and `X.Y.Z.0` for 10.11, and
  Jellyfin installs the one it can load. Tested on 10.11.11, 12.1 and 12.2.
- A Jellyfin plugin repository: every release carries `manifest.json`; add
  `https://github.com/crisidev/tentacle/releases/latest/download/manifest.json`.
- The shim socket defaults to `<data>/tentacle/broker.sock` (it was
  `/run/tentacle/broker.sock`, which only the server mod created).
- The dashboard's server card shows the shim and the real ffmpeg.
- Breaking: `crisidev/tentacle:server-*` is no longer published; tentacles keep
  `crisidev/tentacle:worker-*`. To upgrade, see docs/installation.md.

## 1.0.0

First public release, on GitHub. Changes since 0.12.0:

- Documentation: a new README, and `docs/` with installation (Docker Compose,
  Kubernetes), configuration, observability, security, troubleshooting and
  architecture; `CONTRIBUTING.md` and `SECURITY.md`.
- Examples: `examples/compose/` and `examples/kubernetes/`.
- The server's card on the dashboard shows its version as "Agent", like the tentacles'.
- Security: a job inherits only the agent's locale, `PATH` and GPU driver variables
  (before, everything but `TENTACLE_*`), so other credentials in a tentacle's
  environment stay out of its reach. Driver names a job carries from the server
  (`LIBVA_DRIVER_NAME`, `LIBVA_DRIVER_NAME_JELLYFIN`) must be bare words: libva puts
  them in a file name, so `../` could have loaded a library from a shared directory.
- Security: when it proves a shared directory, the agent (which is not confined itself)
  resolves symlinks and `..` first, so a server could no longer make it create its reply
  file outside `TENTACLE_ROOTS`, or check whether any file exists through a "sample"
  outside the directory. Paths with `.` or `..` segments never count as shared.
- Security: the shim socket refuses a connection whose uid it cannot read, instead of
  accepting it.
- Security: removed `/tentacle/v1/status` from the agent port: it served the job history
  (users, items, command lines) to anything holding the agent token.
- The dashboard and the agent's log say what each tentacle's kernel confines: files
  from Linux 5.13, TCP listen from 6.7, signals from 6.12.
- CI on GitHub Actions. Releases go to GitHub Releases, with the images on Docker Hub
  (`crisidev/tentacle:server-X.Y.Z`, `crisidev/tentacle:worker-X.Y.Z`).

## 0.12.0

New metric tentacle_server_info{name,role}: this server's name and whether it takes jobs
(worker), only what no tentacle can (backup) or never. The bundled Grafana board treats
the server as a node: named "<name> (server)" in every by-node panel, in "Nodes now" with
its role and slots, and counted in "Nodes taking jobs"; "Transcodes on tentacles" becomes
each node's share ("Transcodes by node"), and slots used are a share of each node's slots.

## 0.11.2

The server's card shows Ready when it takes jobs (Backup only, No transcoding otherwise),
like a tentacle's state.

## 0.11.1

Every node card shows its weight (TENTACLE_WEIGHT for tentacles, the setting for the
server in worker mode).

## 0.11.0

Ties in placement rotate: when nodes are equally loaded (relative to their weight), the
job goes to the one that took a job least recently, the server included. Before, the
server always lost ties and among tentacles the first name always won. The server's card
shows what its GPU can encode and decode, measured like a tentacle's shortly after
Jellyfin starts, and its background slots.

## 0.10.0

The Jellyfin server is a node on the dashboard, next to the tentacles: its own card
(marked "Jellyfin server", with its machine, GPU setting and slot meter), and its name
instead of "this server" in the job lists. Set TENTACLE_NODE_NAME on the server to name it
(the hostname otherwise). New "This server runs jobs" setting: as a backup (as before), as
a worker (competing by load, the former "Jobs this server takes itself"), or never when a
tentacle could. In the last mode a job waits up to 10 s for a tentacle, then is refused:
Jellyfin reports a playback error, the job shows as Refused, and node="none" in the
metrics.

## 0.9.0

Security. Tentacles confine their jobs with Landlock to the directories in TENTACLE_ROOTS
(set it on every tentacle: the server decides each command line, and ffmpeg alone can read
and write any file the worker's user can). The dashboard shows "Jobs confined" per
tentacle. Jobs no longer inherit the agent's TENTACLE_* settings (the token). An agent
refuses a ws:// broker URL unless TENTACLE_ALLOW_PLAIN_WS=true, and always with a
fingerprint or CA file set, instead of sending the token in cleartext. The server reads a
tentacle's verification reply without following links and only its first 128 bytes: a
tentacle could otherwise exhaust its memory or block a thread.

## 0.8.1

New metric tentacle_running_job_start_time_seconds: one series per running ffmpeg job with
its user, app, item, kind and node, for Grafana tables of who is transcoding what where
(the Jellyfin / Overview board). User, app and item are only in it with "Name viewers in
metrics" on (off by default: whoever reads /metrics would see who watches what).

## 0.8.0

This server can take jobs itself: "Jobs this server takes itself" gives it slots, and it
then competes with the tentacles by load, (load + cost) / weight, losing ties; background
jobs get at most half its slots. Every job that could have gone to a tentacle but runs
here counts towards its load. 0 slots (the default) keeps the old behaviour: only what no
tentacle can take. Shown on the dashboard ("This server", job reason "this server was the
least busy") and as tentacle_node_slots{node="local"}. TentaclesUnused now counts only
transcodes that fell back to the server, not ones it won on load. Raspberry Pi tentacles
name their board.

## 0.7.0

Hardware detection and several GPUs per host. Each agent finds its GPUs (vendor, PCI id,
kernel driver, model) and measures what each can do with short hardware encodes (H.264,
HEVC, HEVC 10-bit, AV1) and decodes (also VP9), and registers one tentacle per GPU
(host/renderD129 when a host has several; jobs are pointed at that tentacle's render
node), or a CPU-only tentacle when it finds none. The server's GPU self-test only runs
where it can pass: a tentacle without a GPU or with another vendor's skips it and is not
degraded; it takes the jobs that use no hardware. Hardware jobs only go to a GPU of the
vendor their command line names (h264_qsv, driver=iHD...). TENTACLE_MAX_JOBS=0 makes a
detect-only tentacle that reports and never takes a job; TENTACLE_GPUS picks devices. The
dashboard shows each tentacle's machine, GPU and capabilities; metrics gain
tentacle_node_capability and GPU labels on tentacle_node_info. The mod images are multi-
arch (amd64 and arm64).

## 0.6.0

Jobs are matched to who and what they are for: the Jellyfin user, app and device of a
playback transcode, and the library item of every job (dashboard, job API, tentacle_job
log line). Redesigned dashboard page: summary, running jobs, one block per tentacle with
its checks, jobs in plain words, grouped settings, phone layout; "Check again" shows its
progress; the token section explains an environment-managed token instead of showing a
dead control. Only directories ffmpeg can use are checked: Collections and playlist
folders are skipped, and optional directories missing on the server (concat) are neither
checked nor created.

## 0.5.0

M5. TLS on the agent port by default (self-signed and pinned by fingerprint, or
certificate files reloaded on renewal with a CA file on the agents); token rotation with
an overlap window, sessions dropped when their token retires, token files re-read on
reconnect; fuzzed decoders (nulls in messages now rejected); soak test with chaos; fixed a
pipe leak per job in the agent.

## 0.4.0

M3. Prometheus metrics in Jellyfin's own /metrics (tentacle_jobs_total,
tentacle_placements_total, job durations, running jobs, node state, slots, checks,
versions, broker up); one logfmt tentacle_job line per job; alert rules with promtool
tests and a Grafana board in deploy/; agent env snippet on the dashboard page.

## 0.3.0

M2. Tentacles prove what they share (nonce round-trip for writable roots, stat for
libraries) and run a hardware self-test from the encoding settings; states
Ready/Degraded/Incompatible/Draining/CoolingDown; ffmpeg version gate; subtitle and
attachment extraction, trickplay and analysis placed remotely (background capped and
niced); cooldown after repeated failures; drain on SIGTERM; real exit codes for local
jobs; shim socket restricted to the server's uid.

## 0.2.0

M1. Broker in the plugin (own Kestrel: unix socket for shims, :8097 for agents), placement
Disabled/Shadow/Active, playback transcodes run on the least loaded tentacle that shares
every path, local exec otherwise; worker agent with heartbeat, reconnect and kill-on-
disconnect; dashboard with tentacles and recent jobs.

## 0.1.0

M0 scaffold. Plugin loads with a dashboard page, the shim passes ffmpeg/ffprobe through,
worker agent stub, LinuxServer mod (server/worker).
