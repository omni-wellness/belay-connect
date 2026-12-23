# Protocol, version 1

Shared test vectors: `contracts/vectors.json`, written by Belay's API code and checked here.

## Signatures

Everything that carries authority is an envelope:

```json
{"key_id": "k1-<first 32 hex of sha256(public key)>", "payload": "<base64url bytes>", "signature": "<base64url Ed25519>"}
```

The signature is over a purpose string ending in a zero byte, then the payload bytes exactly as sent. Nothing is
re-encoded to verify, and a signature for one purpose never verifies for another. Purposes are
`belay-connect/{command,approval,desired,enrollment,device-request,result,receipt,update}/v1`.

Decoding is strict: unknown, repeated or missing members are refused. Times are Unix milliseconds.

## Connecting a computer (RFC 8628)

| Step | Who | What |
| --- | --- | --- |
| 1 | Computer | Makes three keys: Ed25519 (identity), X25519 (tunnel), P-256 (TLS) |
| 2 | Computer | `POST device/authorize` (form): `client_id=belay-connect`, `scope=connect.enroll`, `enrollment=<envelope of its public keys>` |
| 3 | Belay | Standard device-code answer plus a random `challenge`, chosen after the keys were committed to |
| 4 | Both | Six digits = `sha256("…/verification-code/v1\0", device key, tunnel key, certificate, challenge)`, first 8 bytes mod 10^6 |
| 5 | Staff member | Signed in to Belay, photographs the code in Capture, compares the six digits and taps Accept. The code carries them after `#`, so the phone sends back what it read off that screen. Opening the link instead asks for them to be typed. Five wrong tries deny it. The computer is then theirs: no colleague's Belay finds it |
| 6 | Computer | `POST device/token` with the RFC 8628 grant and `proof=<envelope of the device code's hash and the challenge>` |
| 7 | Belay | Once only: endpoint id, clinic, tunnel address, gateway, and the keys that may sign commands |

The request lasts ten minutes. `access_token` is an identifier; no bearer token authorizes anything.

## Sync

Every 15 seconds the computer sends `POST device/sync`, signed: a nonce, its state, its unsent receipts and, when asked
for, new keys signed by both the old key and the new. The answer is signed, repeats the nonce, and carries Belay's
time, the status, the policy and how far the record was kept. The computer judges commands by that time carried forward
on its own monotonic counter, never by its clock; after five minutes without an answer it accepts nothing.

## Commands

`POST https://<tunnel address>:7443/v1/commands`, over TLS with the certificate registered at step 2.

```json
{"v": 1, "endpoint_id": "…", "organization_id": "…", "lease_id": "…", "seq": 4, "nonce": "…",
 "issued_at": 0, "expires_at": 0, "command": {"kind": "act", "act": {…}}, "approval": null}
```

| Kind | Needs | Does |
| --- | --- | --- |
| `lease.acquire` | nobody else's lease; the person's yes, if the policy asks | Takes the desktop for one run, with scopes and one patient |
| `lease.renew`, `lease.release` | the lease | Ending it does not lift what a person at the computer holds: no new one starts until they say so, or its time would have been up. While somebody uses the program from Belay it is refused |
| `observe.windows` | `desktop.observe` | Lists windows of allowed programs only |
| `observe.window` | `desktop.observe` | One window's controls, cut to the egress rule; with `find`, only matching rows; with `patient`, only on that patient's chart |
| `act` | `desktop.act` | One action on one control, then a readback |
| `view.frame` | a person's grant; live view on | One picture of the allowed program's own windows. Spends no number |
| `person.begin`, `person.input`, `person.end` | a person's grant; live view set to control | A person takes the program, uses it, gives it back |

An `act` names its control by role, exact name and optionally the section it is in. It must match exactly one control.
It also says what must be true afterwards (`readback`), which must not already be true: `value_equals`, `exists`, `absent`,
`asks` (the program has opened a question or a form in front of the control that was used) or `has_state` (selected, expanded,
collapsed, checked, unchecked). A verified change answers with what is new on the screen.

The tray app matches its own window to the controller's by process, title and bounds, and two alike are refused. It returns the first 200 controls of a window without calling that truncated, so the rest
are paged from the same snapshot before anything is judged.

Checks, in order. On the service: signature, clinic and endpoint, time, sequence, lease, hold, scope, program, patient
of the lease, whose step it is, approval. On the desktop: stop, lock, program by its publisher's certificate, allowed action, sign-in
fields, denied controls, approval again, whole window read, patient identifiers, exactly one control, enabled, person's
input. The window is read twice before the action: by the
tray app itself, then by the controller, which must agree. For the tray app's, a step that follows within 1.5 seconds uses
the reading that confirmed the one before it, unless a person has touched the computer since. Then the window is brought forward, the action made, and the
window read again by the tray app, patient identifiers included. The clinic's lists of what to ask before and what never to use go by a control's
name alone, whatever the command calls its kind.

| Outcome | Means |
| --- | --- |
| `ok` | Read or lease done |
| `verified` | The change was made and seen |
| `refused` | Nothing was done; `code` says why |
| `uncertain` | It may have been done. No further action is accepted, across restarts, until a person here says they checked |

## Whose step it is

Each `act` carries Belay's autonomy mode for that person, read when the step is sent. The computer applies it to the
control's own name and group. A mode it does not know is Manual.

| Control | Manual | Auto, no submit | Auto, no Rx |
| --- | --- | --- | --- |
| Signature, prescription | person | person | person |
| Order, approve, authorize, discharge | approval | person | approval |
| Delete, void, cancel, merge; a button with no name; the clinic's own list | approval | approval | approval |
| Submit, send, pay, file, print, export | approval | person | Belay |
| Any other change | approval | Belay | Belay |
| Moving about: tabs, opening and closing sections, focus | Belay | Belay | Belay |

`person` answers `person_only` and no approval changes it.

## A person, from Belay

A grant is an envelope (`belay-connect/person/v1`) that Belay's API makes only on a signed-in person's own request. It names
them, the lease and an expiry, and travels with each picture and each input. The computer shows their name.

Input is a click, a scroll, plain text or a named key: never Ctrl, Alt or the Windows key. A click must land where the same
program is really in front; typing must be going to it, and not to a sign-in field. A picture older than five seconds, or
of a window that has since moved, is refused. Any input at the computer ends it at once, and only a person there gives the
program back after that.

## Approval

An approval is an envelope over one action's digest, for one endpoint, used once. The digest covers the program, control,
action, exact text, patient and readback.

## Receipts

Each receipt is signed and holds the hash of the one before. It has closed words, ids and counts: never a name, a
value, a window title or typed text. Belay keeps a copy it can add to and not change. A gap or a different past
suspends the computer.

## Updates

A signed manifest: version, a sequence number that only rises, the installer's address, size, SHA-256 and publisher, and
an expiry. A person presses Install. The file is checked against all of it, and the sequence is then remembered.
