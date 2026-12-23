# Belay Connect

Lets [Belay](https://omni-wellness.org) work in the Windows desktop programs a clinic already uses, on the clinic's own
computer, with a person in charge of it.

**Status: 0.1, not for live patient data.** It has been installed and used on one Windows 11 computer with a made-up
program and patient. It has had no independent security review. See [what has and has not been verified](docs/VERIFICATION.md) and [what a review must cover](docs/SECURITY-REVIEW.md).

## What it is

| Part | Runs as | Does |
| --- | --- | --- |
| `BelayConnect.Service` | Windows service, from boot | Holds the keys and the tunnel. Judges every command: signature, clinic, time, replay, lease, approval. Keeps the signed record |
| `BelayConnect` | The signed-in person | Tray app. Runs the controller. Judges what only the desktop can show: which program, which patient, whether somebody is typing, whether the change took |
| Hands | Child of the tray app | The app's own program once more, as a helper with no port. Carries out one action on one control through Windows accessibility. What it did is checked by the tray app's own reading, not by its word ([docs/OWN-HANDS.md](docs/OWN-HANDS.md)) |
| NOCA Computer Controller | Child of the tray app, only where an administrator chooses it instead | Built from [our fork](https://github.com/omni-wellness/NOCA) of NVIDIA's, which reads Windows faster. Carries out one action on one control through Windows accessibility. What it did is checked by the tray app's own reading, not by its word |
| `adapter/desktop_tools.py` | Belay's side | The two tools a model is given: read the screen, do steps on it |
| `gateway/` | One small Linux host in AWS | The other end of the WireGuard tunnel. Lets Belay's API reach one port on each computer and nothing else reach anything |

Belay never talks to the controller itself. NOCA has no idea of patients, allowed programs or approvals, so the only
holder of its credential is the tray app, and only while the service has let it act.

## What it does not do

- Run commands, open programs, or touch files. NOCA's terminal and browser controllers are not in the installer.
- See or type a password, code or other sign-in. Those fields are withheld and refused.
- Use command windows, system tools, password managers or remote desktops, whatever a policy says. A browser is off until an
  administrator allows it, and Belay can then use any site open in it.
- Reach the clinic's network. The tunnel carries one address each way.
- Sign or prescribe. In every mode those are left to a person, at the computer or through the live view.
- Give a model a picture. If the clinic turns the live view on, the person who asked for the work sees the allowed program's
  own windows, and nothing that overlaps them. Pictures are not kept.

How far Belay goes by itself follows the mode the person already chose in Belay: Manual, Auto (no submit) or Auto (no Rx).

## Build

.NET SDK 10.0.4xx on any system; Windows only for the installer and the Windows checks.

```sh
dotnet test tests/BelayConnect.Tests                    # the whole endpoint against a synthetic program
gateway/test-tunnel.sh                                  # a real WireGuard tunnel between two clinics, in containers
python -I build/fetch_components.py                     # WireGuardNT and NOCA, by pinned hash; NOCA's also by GitHub's attestation
python build/stage.py                                   # everything the installer will hold, with its hashes and BOM
build/reproduce.sh                                      # the same source, twice, byte for byte
python -I formal/check.py                               # its states and moves, with TLA+
```

```powershell
build\package.ps1 -Stage artifacts\stage -Version 0.1.0 -Out artifacts -Sign "/sha1","<thumbprint>","/tr","<timestamp url>"
```

[Protocol](docs/PROTOCOL.md) · [Threat model](docs/THREAT-MODEL.md) · [What is checked with TLA+](formal/README.md) · [Deployment](docs/DEPLOYMENT.md) ·
[Licences](THIRD-PARTY-NOTICES.md) · [Reporting a vulnerability](SECURITY.md)

## Licence

The source is open for anyone to read, check, change and share, for noncommercial purposes, under the
[PolyForm Noncommercial License 1.0.0](LICENSE.md).

- **Allowed:** personal study, research, security review, hobby projects, and use by charities, schools, public health
  organizations and government. Copies and changed versions keep these terms.
- **Not allowed without a licence from Omni Wellness:** selling it, building it into a commercial product or service, or using it
  in a business, a paying clinic's included.

Because of that second rule it is source-available, not "open source" as the Open Source Initiative defines it. Outside
contributions need a signed agreement first, so that Omni Wellness can go on licensing the whole both ways.

Not endorsed by NVIDIA or the WireGuard project.
