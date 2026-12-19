# The agent on a Windows device: in the background, its error log, its own repairs

From agent version 0.2.0. Package: `edgeai-agent-win-x64-<date>.zip`; start file: console, Devices > Add device, `start-agent.cmd`.
The start file belongs into the extracted package, next to `bin`. Saved next to the extracted folder instead (both in Downloads),
it uses that package.

## Start once, then it runs by itself

The first run of `start-agent.cmd` (double-click, no administrator needed):

1. writes `EdgeAI agent <device code>.cmd` into the user's Startup folder
   (`%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup`). At every sign-in it runs
   `start "" /min "<folder>\start-agent.cmd" /autostart`, which starts the agent with `--background --quiet` and closes at once
   (the part ends with `exit`: after `exit /b` the window that `start` opened would stay, one more at every sign-in);
2. runs `edgeai-agent.exe --background`: the agent starts a supervisor (`--supervise`) as a process without a window
   (`CREATE_NO_WINDOW`) and returns as soon as the agent holds its lock. The window of the start file closes by itself
   after 20 seconds;
3. the supervisor runs the agent and starts it again when it ends unexpectedly: after 10, 30, 60, 120, then 300 seconds for
   crashes in a row; after 10 minutes of running the next crash waits 10 seconds again. Exit code 0 (stopped on request,
   Windows shutting down) and 3 (another agent runs for the folder) end the supervisor; 2 (cannot start, for example no
   enrolment token) waits 300 seconds.

The agent stops when Windows shuts down or the user signs out, and starts again at the next sign-in.

| Command | What it does |
|---------|--------------|
| `start-agent.cmd` | First start, as above. Run again from a new place after moving the folder |
| `start-agent.cmd /status` | Agent and supervisor process ids, data folder, last lines of the log, whether it starts with Windows |
| `start-agent.cmd /stop` | Writes `data\stop.request`; agent and supervisor end within seconds (after 30 s they are ended by force). Starts again at the next sign-in |
| `start-agent.cmd /remove` | `/stop`, and deletes the entry in the Startup folder |
| `start-agent.cmd /console` | Runs the agent in the window, for watching it. Refused while the background agent runs |

One agent per data folder: the agent holds `data\agent.lock` (and the supervisor `data\supervisor.lock`) for as long as it runs;
Windows gives the lock up when the process ends, however it ends. A second start answers "already runs" and ends with code 3.

Files in `data`: `logs\agent-yyyyMMdd.log` (the log, also when there is no window; kept 7 days, past 20 MB a day only warnings and
errors), `logs\supervisor.log` (starts, crashes, restarts), `logs\last-crash.txt` (left by the supervisor for the next agent),
`eventlog.position` (how far the Windows event logs were read).

On Linux the start file stays in the foreground; run the agent as a systemd service (`infrastructure/edge-agent/edgeai-agent.service`),
which restarts it the same way.

## The error log of the device

The agent sends problems to `POST /api/agent/errors` (mTLS, at most 100 reports per request, every 20 seconds while there are any).
The platform keeps one open error per device, component and code in `device_errors` and counts repeats; a new error of severity
Error or Critical raises one alert. They appear in the Error Center and on the device page, tab "Error Log".

| Source | Component / code | Severity |
|--------|------------------|----------|
| Every error or critical line the agent logs | `agent.<class>` / `agent.<class>.<fingerprint of the message template>` | Error, Critical |
| Windows event logs System and Application, levels Critical and Error (read with `wevtutil` every 2 minutes, at most 50 per read, the last 24 hours at the first start; ".NET Runtime" 1000, lines other programs log, is left out) | `windows.<log>` / `windows.<log>.<source>.<event id>` | Critical entries Error, Error entries Warning |
| Disk of the data folder below 5% or 1 GB free (`Agent:DiskLowPercent`, `Agent:DiskLowMb`) | `device.disk` / `device.disk_low` | Warning, Error below 2% or 500 MB |
| CPU or memory at 95% or more for 2 minutes (`Agent:OverloadPercent`, `Agent:OverloadMinutes`) | `device.resources` / `device.overloaded` | Warning |
| The agent crashed and was started again | `agent.supervisor` / `agent.crashed` | Error |
| Damaged buffer file | `agent.buffer` / `agent.buffer_damaged` | Warning |
| Platform not reachable for 3 minutes or more | `agent.connection` / `agent.platform_unreachable` | Warning |

The original words (exception, event text, last 40 lines of the log before a crash, the programs using the most CPU and memory) are
in "In the words of the device". A platform older than the endpoint answers 404: the agent keeps the reports (at most 200) and offers
them again every 10 minutes.

## What the agent repairs by itself

`Agent:SelfHealing` (default on). Each repair is reported with what was done; the platform then closes the open error of that code
(Resolved, no person named) and the console shows "Fixed automatically".

| Problem | What the agent does |
|---------|---------------------|
| The agent stops unexpectedly | The supervisor starts it again; the new agent reports the crash with the exit code in words and the last lines of the log |
| `buffer.db` damaged (power cut, bad sector) | Checked at every start (`PRAGMA quick_check`); a damaged file is moved aside as `buffer.db.damaged-<time>` and a new one is made |
| Disk almost full | At most once an hour: removes its own log files older than two days, model versions that are neither current nor previous, downloads older than a day, damaged buffers set aside, and compacts the buffer. Fixed if the disk is then above the limit; otherwise the error stays open and says how much was freed. The recorded training data (`samples.csv`) is kept and only named |
| Device overloaded | Lowers its own process priority and gives memory back; names the five programs with the most CPU and memory. Normal priority again once CPU and memory are below 85% for 2 minutes |
| Platform not answering | After three failed heartbeats in a row it opens new connections; readings wait in the buffer. When the platform answers again after 3 minutes or more, the outage is reported with its length |

The agent never touches other programs, user files or Windows settings.

## Verified

- Agent tests `SelfHealingTests` (14): journal, error lines, uploader against 404/503/204, Windows event log (also against this PC's
  real log), crash report, damaged buffer, full disk, overload, outage, lock.
- API test `AgentErrorsApiTests`: open, count, close by the agent, crash counting, cleaning of untrusted text, 422 above 100 reports,
  401 for users and anonymous callers.
- On a Windows 11 PC with the published package: first start (Startup entry written, agent and supervisor without a window, start
  file returned), second start ("already runs"), `/status`, the agent killed (supervisor restarted it after 10 s and the new agent
  reported the crash), `/stop` (1.3 s), the Startup entry run as at sign-in, `/remove`.
