# What has been verified, 21 December 2026

| What | How | Result |
| --- | --- | --- |
| Endpoint logic, end to end | `BelayConnect.Tests`: real agent, listener, IPC, executor and controller client; synthetic program, controller and Belay | 36 pass (22 December). On 21 December 19 safety checks were removed one at a time; every removal failed a test |
| With Belay's real API and PostgreSQL | API repository, `qa/belay/scenarios/test_belay_connect.py` with `BELAY_CONNECT_SIMULATOR`. Cognito's keys and the tunnel are stand-ins | Pass |
| **Installed on Windows 11** | One laptop, unsigned build, a made-up program and patient; Belay's real API, the gateway's real files and a real WireGuard tunnel to another computer on the same network | See below |
| The app's own states: every order of events, a crash at any point | `formal/check.py` (TLC), from the code's own table of moves | Holds; the seven runs of the code as it was, or without one guard, fail as they must. [What that does not prove](../formal/README.md) |
| One approved action under replay, reordering and crashes | `formal/belay/ConnectDesktop.tla` | Holds, 760 states |
| Who can reach whom | `gateway/test-tunnel.sh`: real WireGuard, containers | 11 pass |
| Our NOCA fork against NVIDIA's 0.0.1 on Windows 11 | both controllers in turn, same window, 6 calls each, twice | One program's windows 0.92 s to 0.04 s; a 73-node window 1.7 s to 0.64 s; the same windows and the same 73 nodes |
| Our NOCA fork's own tests | NVIDIA's suite in its Windows build job | Passed; the archive is attested to its commit, and another commit is refused |
| NOCA's real controller on Linux | a made-up record program, since removed | 12 of 12 changes verified |
| How well a model uses it | a made-up record program, since removed, before the autonomy modes were added: 12 tasks, Haiku 5.5 and Sonnet 5.5, 5 runs each | 60/60 each; one of two held-out tasks failed all 10 |
| Reproducible staging | `build/reproduce.sh`, same computer, two directories | Identical |

## The installed app again, 22 December 2026

An unsigned build of this version on the same Windows 11 laptop, with Belay's real API, the gateway's real files and a real tunnel, both on another
computer. A plain form with a made-up name and birth date, in Chrome under its own name and certificate, which an administrator had allowed.

| | Result |
| --- | --- |
| Install, an update over it, uninstall | Clean. Compared with the lists taken before, only the kept activity record remained |
| Pairing | A wrong number refused, the right one accepted, online 3 to 6 s later |
| Another person's form open | Read and write refused |
| Fill in, press, read back | Verified, 0.4 to 1.1 s each |
| Sign, delete, the address bar | Left to a person; asked for approval and then done once; refused |
| Live view | A picture in 50 to 115 ms after the first. A person took over, signed and gave it back, and Belay ending its task meanwhile did not take it from them |
| Pause, then Belay ends its task and asks for another | Refused until "Let Belay continue" |
| Stop, a restart of the service, then "Turn Belay back on" | Stopped throughout, nothing listening; then a new task |
| The mouse moved by a script | Belay held until let go on |
| Disconnected by an administrator | Said so within 20 s, and out of the tunnel |
| What was recorded | No name, birth date or typed text |

Not done here: locking the computer, sleep, a program other than Chrome, a phone.

## On Windows

| | Result |
| --- | --- |
| Install, four upgrades keeping the enrollment, uninstall | Clean. Compared with a list of services, drivers, firewall rules, routes and folders taken before: only the kept activity record remained |
| Pairing by code and number; service at boot; tray app | Work |
| Tunnel | One address, one route, packets of 1420. Port 7443 answers through it and 139, 445, 3389 and 8000 do not |
| Changes, checked against the program's own log | Verified, in 1.5 to 3 s when idle and up to 10 s with both computers busy |
| Modes | Submit left to a person in Auto (no submit), done in Auto (no Rx). Refill and signature refused in both |
| Wrong patient open | Read and write refused |
| Live view | A person signed the note from it. Password and Windows key refused |
| Live view, pictures alone (synthetic window, 1200 x 800) | A change is in a picture after 42 to 50 ms; it was 420 to 450 ms when the program had to paint itself for each. Another program on top never shows; places match after a resize; a blocked title gives none |
| Controller (NOCA `belay.2`) | 20 of 20 fields set. About 0.9 s less per action without its second reading. Nothing left in the temporary folder |
| Somebody at the computer | Ends a remote person's control and Belay's work at once; 18 of 18 changes verified after "Let Belay continue" |
| Stop | Tunnel, rules and controller gone; still stopped after the service restarts |
| The tray app killed | The controller goes with it |

Found and fixed there: the service did not start; the tunnel's packet size was never set; the live view was drawn at the
wrong scale for programs that ignore display scaling; Windows' own key press when it brings a window forward was taken for a
person's; and Belay's "started" notification, and its own window, could take the front from the program in use.

## Belay Connect's own hands

See [OWN-HANDS.md](OWN-HANDS.md): what was measured beside NOCA, and what was not measured again after the last changes.

## Known to fail

**With NOCA, a typed value can be lost or saved unchecked** although the step reads as verified: seen in a current Windows Forms
program, in 4 of 192 tries. Our own hands, now the default, leave the field first.

**A button whose result cannot be worded in advance,** such as a status that becomes "Saved 10:42 AM by…". The change is
made, reported uncertain, and changes stop until a person checks.

## Not verified

- **Locking, signing out, sleep and fast user switching.** Written and tested without Windows; not done on the laptop.
- **Updating itself.** There is no release key or signing certificate, so no update can be offered.
- **The installed app with a program other than Chrome** since these changes. **Any real clinical program,** and how it names its controls. **Windows 10.** Remote desktop sessions are not supported.
- **The live view on Windows 10,** which has no way to capture without a coloured frame: the program paints itself there, as
  before. A screen that has turned itself off, and programs that ignore display scaling, with the new capture.
- **A protected window in front,** such as Task Manager started by an administrator. Windows does not let Belay Connect bring
  the clinic's program forward past it.
- **Inside a live Hermes turn.** Model runs used the tools directly, not the Hermes loop or a workspace image.
- **`deploy/gateway.yaml`.** Written, never created. The live view has not been used across the internet.
- **A signed build,** and Smart App Control, which was off on the laptop.
