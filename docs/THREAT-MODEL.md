# Threat model

What is protected: patient information in the clinic's programs; the correctness of what is written there; the clinic's
network; the sign-ins of its staff; the record of what was done.

Trusted: Windows, its administrators, and the hardware; WireGuardNT's signed build and our fork's attested build of NOCA, as pinned; the holder of
Belay's signing key. **Not trusted:** the model, the network, the gateway, other clinics, other programs on the
computer, and whatever a command says about itself.

## Boundaries and what holds them

| Threat | Held by | Checked by |
| --- | --- | --- |
| **Enrollment.** Somebody gets a staff member to accept the attacker's computer | Six digits derived from that computer's keys. A link asks for them to be typed. Capture reads them off the screen it photographs and shows them to compare, so a picture of the attacker's code still fails only if the person looks. What limits the harm: the computer serves that one person's Belay, and has no programs until an administrator adds them | `test_belay_connect.py` |
| Belay uses or reads what the clinic or the person has blocked | The computer applies both lists to every reading and step: programs by file name, and any window, section, control or table row by the words in its name, with all inside it. An unknown kind of block stops everything. The person's list is kept on the computer and nobody in Belay can lift it. Not covered: words that appear only as drawn text or inside a field's value, and the live picture, which leaves out blocked programs and windows but not a blocked section | `BelayConnect.Tests`, `test_belay_connect.py` |
| An allowed browser is used on a site nobody meant | It is off until an administrator allows it, and they are told that every site is then in reach. The address bar can be put on the list of what is never used. Not covered: links, and pages already open. Blocked words in a page's title or names still hold | `BelayConnect.Tests`, and Chrome on Windows |
| A state nobody wrote down, or two things at once, leaves Belay with more leave than a person gave | One value, one table of moves, one lock; the table is checked in every order of events | `formal/`, `BelayConnect.Tests` |
| A colleague's Belay uses somebody else's computer | A computer is its pairer's alone; to anybody else's Belay it does not exist | `test_belay_connect.py` |
| A stolen device code is redeemed elsewhere | Redeeming needs the enrolled private key and the challenge, once | `test_belay_connect.py`, `Flows` |
| **Tenancy.** A command for one clinic is replayed to another | Endpoint and clinic inside the signature; one key pair per computer | `Flows.Another_clinic…` |
| One clinic's administrator reaches another's computer | Every lookup is by clinic and id together | `test_belay_connect.py` |
| **Tunnel.** A clinic's computer reaches another's, or Belay's network | One allowed address per peer; the gateway drops anything a computer starts | `gateway/test-tunnel.sh` |
| The tunnel exposes the computer's file sharing or remote desktop | Windows Firewall: one port, from the gateway only | On Windows: 7443 answers; 139, 445, 3389 and 8000 do not |
| The gateway is taken over | It holds no command key. It can drop traffic and see TLS, not issue commands | Design |
| The gateway loses touch with Belay and keeps a revoked computer | After two minutes without a list it removes every peer. The computer itself stops after five | Design; the computer's side in `TrustedClock` |
| **Commands.** Replay, reordering, an old command after a restart | Rising numbers, a stored high-water mark, Belay's own time | `Flows.A_replayed…`, `formal/belay/ConnectDesktop.tla` |
| Two runs use the desktop at once | One lease, on both sides | `Flows`, `test_belay_connect.py` |
| **IPC.** Another program poses as the tray app or as the service | Each end asks Windows who the other process is, before a byte is read; no network callers; first instance only | On Windows: a network logon is refused and the real pair connects; impersonation is for the review |
| **The wrong patient** | The clinic's own checks, in its order: values from Belay's own record and not from the model, read where the clinic says they are shown, before and after. Something shown that differs always refuses; a condition can only skip a check, or allow for one that is not shown. At least one must match. **How strong that is, the clinic decides:** a single check by first initial would pass many patients, and the settings page only warns | `Flows.Nothing_reaches…`, `Flows.The_chart_is_checked…`, `test_belay_connect.py` |
| **The wrong control** | Exact name, exactly one match, whole window read | `Flows.Nothing_reaches…` |
| **The model signs, prescribes or goes further than the person allowed** | The person's autonomy mode, applied by the computer to the control itself; signatures and prescriptions are never Belay's | `Flows.Each_mode…`, `test_belay_connect.py`, on Windows |
| **A model poses as the person** in the live view | Pictures and input need a grant the API makes only on the signed-in owner's own request; the workspace's channel cannot reach those routes | `Flows.A_person_watches…`, `test_belay_connect.py` |
| **The live view shows something else,** or input lands elsewhere | Each window of the allowed program is pictured by itself; a click must land on that program, and keys that lead out of it are refused | On Windows, another program's window on top included; transparent windows are for the review |
| A change is assumed | Readback by this app's own reading, not the controller's; "uncertain" stops everything until a person checks | `Flows.An_unproved…` |
| **A person and Belay act at once** | Any input holds the run; only that person resumes it | `Flows.A_person…` |
| Belay works on a locked or empty computer | Locking ends the lease; the controller is ended too | `Flows.A_person…` |
| **Sign-ins are collected** | Protected fields withheld, sign-in fields refused by name, no key or mouse hooks (Windows is asked only *when* input last happened) | `Flows.Only_what…` |
| **Too much leaves the computer** | Only allowed programs; values off until the clinic allows them; names it keeps private; no picture for a model | `Flows.Only_what…` |
| **The record is rewritten** | Signed chain here, add-only copy at Belay | `Flows.An_edited…`, `test_belay_connect.py` |
| **A bad or old update** | Release key compiled in, rising sequence, expiry, hash, publisher, a person's yes | `Flows.An_edited…` |
| A dependency is swapped | Pinned hashes checked at build and again before load; lock files; GitHub's attestation that our fork's workflow built NOCA from the pinned commit | `build/`, `BelayConnect.Windows.Tests` |

## What this does not stop

These are accepted for now, and a reviewer should disagree where they see fit.

1. **A Windows administrator, or malware running as one,** can do anything the service can.
2. **Malware running as the signed-in person** can already read that person's screen and use their programs. It could
   also inject into the tray app and act within what the clinic allowed, while a lease is active. The service still
   requires Belay's signature, a lease and approvals, so it cannot start work or approve it.
3. **NOCA is a packed Python program** that unpacks to the person's temporary folder when it starts. Its installed file is
   checked; the unpacked copy is not. Its executable carries no Authenticode signature, only
   GitHub's attestation. It is a fork, so fixes NVIDIA publishes reach us only when we merge them and build again.
   It also does not leave a field before it presses a button, so some programs save what was there before. Belay Connect's own
   hands (OWN-HANDS.md) have neither problem and are the default. This holds where an administrator has chosen NOCA.
4. **Belay's signing key** can command every computer, within each one's policy. It is one key for commands, approvals and
   answers in 0.1. The protocol lets each use have its own; approvals should, before production.
5. **Names are what the program tells Windows.** A program that labels a "Sign" button "OK" needs that button listed under
   "Also ask for approval before".
6. **Moments when input is not told apart.** Bringing a window forward and passing on a remote click make input of their own,
   and for some tens of milliseconds a person's would be taken for it. An action that overlaps input is otherwise reported
   uncertain, never verified.
7. **The live view shows the whole program,** fields the clinic keeps private from Belay included. It goes only to the person
   whose work it is. It is not a recording, and nothing stops them photographing their own screen.
8. **The clinic's identifiers** must be right in Belay. A patient whose record lacks something the clinic checks by cannot be
   worked on.
