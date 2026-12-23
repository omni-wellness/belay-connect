# Deployment

Order matters. Each step can be undone by the one that follows it in "Taking it back".

## 1. Keys

```sh
umask 077
python3 -c 'import secrets,base64;print(base64.urlsafe_b64encode(secrets.token_bytes(32)).decode().rstrip("="))'  # agent_hub_connect_signing_key
python3 -c 'import secrets;print(secrets.token_urlsafe(48))'                                                     # agent_hub_connect_gateway_token
wg genkey | tee gateway.key | wg pubkey                                                                          # the gateway's pair
python -I build/sign_update.py --new-key release.seed                                                            # on an offline computer
```

The first two are API secrets. The gateway's private key and its copy of the token go to Secrets Manager. The release
seed stays offline; its public half goes in `src/BelayConnect.Service/release.json` (list two, so one can be retired).

## 2. Database and API, still off

Deploy the API with `agent_hub_connect_enabled` false. The migration adds five tables and changes none. Every route
answers 404.

## 3. Gateway

Package `gateway/` (`tar -czf gateway.tar.gz -C gateway belay_gateway.py nftables.conf belay-*.service`), upload it,
and create the stack from `deploy/gateway.yaml` with the API Lambda's subnets, route tables and security group. The API
Lambda's own security group needs egress to `100.96.0.0/16`, TCP 7443. Point a DNS name at the address it prints and use
that name, so the address can change.

Check before going on: from the API's subnet, `7443` on an unused pool address times out rather than being refused, and
the gateway's journal shows peer lists being read once step 4 is done.

## 4. Turn it on in DEV

Set `agent_hub_connect_gateway_endpoint`, `_gateway_public_key`, `_verification_url` (the staff app's `/connect`) and
`_enabled`. Deploy the staff app.

## 5. Release build

On a clean Windows build computer, with the signing certificate in hardware:

1. `BELAY_RELEASE=1`; `fetch_components.py`, `stage.py`, `reproduce.sh`. Compare `SHA256SUMS` with a second builder's.
2. `package.ps1` with the certificate. It signs Belay's own files, then the installer, and verifies both.
3. Install on a test computer and work through the installed-computer list in [VERIFICATION](VERIFICATION.md).
4. `sign_update.py` on the offline computer; publish the installer, `SHA256SUMS`, `bom.json` and the manifest together.

## 6. A clinic

Install it. Each person who may use Belay then reads what Belay can do, presses **Connect this computer**, photographs the
code in **Capture** on their phone and taps **Accept**. That computer is theirs. An administrator chooses the clinic's allowed and
blocked programs once, under **Settings, Computers**, and may give one computer its own. Nothing is allowed until they do.
Each person can block more on their own computer, in Belay Connect. A browser can be allowed like any program; it then gives Belay every
site that is open in it.

They also choose there whether staff may watch, or take over, from Belay. It is off until they do.

**Production, with live patient data, waits for the independent review in [SECURITY-REVIEW](SECURITY-REVIEW.md).**

## Watching it

| Sign | Means | Do |
| --- | --- | --- |
| "Needs attention" on a computer | Its record does not continue from Belay's copy | Treat as an incident. Keep the computer's `receipts.jsonl*` before reconnecting it |
| Many `uncertain` receipts | A program changed its screens, or readbacks are wrong | Turn off changes for that program |
| Gateway log `peer list not applied` | API unreachable, or a bad list | Computers are cut off after two minutes by design |
| Every computer offline | Gateway or its address | The interface and address outlive the host; replace the host |

## Taking it back

- One computer: **Disconnect**. Belay refuses it at once, the gateway drops it within seconds, and it erases its keys.
- Everything: `agent_hub_connect_enabled` false. No command can be made, and computers stop accepting after five minutes.
- Belay's signing key leaked: turn off, replace the key, and connect every computer again. They trust only the old key.
- An application rollback keeps the tables. The migration refuses to remove them while receipts exist.
