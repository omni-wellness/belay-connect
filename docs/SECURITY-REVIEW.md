# Independent review

Required before any use with live patient data. Done by people who did not write this, with the source, a signed test
build, a test clinic and [the threat model](THREAT-MODEL.md).

| Area | Questions |
| --- | --- |
| Service | Runs as LocalSystem with its default privileges. Which can be dropped with the driver still loading? Can any local user stop, replace or debug it? |
| IPC | Impersonate each side. Process-id reuse, handle duplication, a renamed or moved app, a second session, a full pipe |
| Driver use | The hand-written structure layouts against `wireguard.h`; address and route rows; removal after a crash |
| Firewall | Group Policy that overrides local rules; other security products; the state between adapter up and rules applied |
| Enrollment | Phishing a staff member, in Capture and by link; guessing the six digits; many requests at once; a cloned disk |
| Commands | Every refusal in PROTOCOL.md; a hostile gateway; a hostile controller answer |
| Desktop | Injection as the same person; programs that lie about names; two windows of one program; elevated programs |
| Live view | Overlapping and transparent windows; input races; a grant used from somewhere else; what a watching person could be tricked into |
| Autonomy | Controls whose names do not say what they do; other languages; the word lists |
| Patient check | Look-alike names, merged records, a chart that changes between the check and the action |
| Privacy | Capture the traffic and read the receipts, event log and crash dumps for patient information |
| Update | Rollback, a mirror that withholds updates, a stolen signing certificate without the release key |
| Belay's side | The signing key's storage and use; separate approval key; who can read sealed approvals |
| Build | Rebuild from source and compare; the lock files; what NOCA's package contains |

Also needed, by the clinic or its counsel: a business associate agreement covering this data path, a risk analysis, and
the retention period for receipts.
