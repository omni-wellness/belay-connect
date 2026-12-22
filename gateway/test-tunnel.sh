#!/usr/bin/env bash
# The gateway's own files, a real WireGuard tunnel and two clinics' computers, in disposable containers.
# Proves who can reach what: the claims in docs/THREAT-MODEL.md under "Tunnel".
set -euo pipefail
cd "$(dirname "$0")"
run="belay-tunnel-$$-$RANDOM"; image="belay-connect-tunnel-test:$(cat Dockerfile.test | shasum -a 256 | cut -c1-12)"
labels=(--label "com.omni.owner=$run" --label com.omni.disposable=true --label "com.omni.created=$(date -u +%Y-%m-%dT%H:%M:%SZ)")
work="$(mktemp -d)"
clean() {
  docker ps -aq --filter "label=com.omni.owner=$run" | xargs docker rm -fv >/dev/null 2>&1 || true
  docker network ls -q --filter "label=com.omni.owner=$run" | xargs docker network rm >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap clean EXIT INT TERM
docker image inspect "$image" >/dev/null 2>&1 || docker build -q --label com.omni.disposable=true -t "$image" -f Dockerfile.test . >/dev/null

net() { docker network create "${labels[@]}" --subnet "$2" "${@:3}" "$run-$1" >/dev/null; }
# Docker drops routed packets on an --internal network, and the API's packets to a computer are routed ones.
net cloud 172.30.241.0/24; net street 172.30.242.0/24 --internal
box() { # name network address
  docker run -d "${labels[@]}" --name "$run-$1" --network "$run-$2" --ip "$3" --cap-add NET_ADMIN --sysctl net.ipv4.ip_forward="${4:-0}" \
    -v "$work:/work" -v "$PWD:/gateway:ro" "$image" sleep 900 >/dev/null
}
in_() { local name=$1; shift; docker exec -i "$run-$name" sh -euc "$*"; }

keys() { docker run --rm "$image" sh -c 'k=$(wg genkey); echo "$k $(echo $k | wg pubkey)"'; }
read -r gw_key gw_pub <<<"$(keys)"; read -r a_key a_pub <<<"$(keys)"; read -r b_key b_pub <<<"$(keys)"
box gateway cloud 172.30.241.2 1; docker network connect --ip 172.30.242.2 "$run-street" "$run-gateway"
box api cloud 172.30.241.10; box one street 172.30.242.11; box two street 172.30.242.12

# Belay's side: the peer list over TLS, and something listening that no computer should ever reach.
echo gateway-secret > "$work/token"; echo "$gw_key" > "$work/gw.key"
list() { printf '{"peers":[%s]}' "$1" > "$work/peers.new"; mv "$work/peers.new" "$work/peers"; }
A="{\"public_key\":\"$a_pub\",\"address\":\"100.96.1.1\"}"; B="{\"public_key\":\"$b_pub\",\"address\":\"100.96.1.2\"}"
list "$A,$B"
in_ api 'cd /work; openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 2 -keyout api.key -out api.pem -subj /CN=api -addext subjectAltName=IP:172.30.241.10 2>/dev/null'
cat > "$work/api.py" <<'P'
import http.server, ssl
class H(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        ok = self.path == "/gateway/peers" and self.headers["authorization"] == "Bearer gateway-secret"
        body = open("/work/peers", "rb").read() if ok else b""
        self.send_response(200 if ok else 404); self.end_headers(); self.wfile.write(body)
    def log_message(self, *a): pass
s = http.server.ThreadingHTTPServer(("0.0.0.0", 443), H)
c = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); c.load_cert_chain("/work/api.pem", "/work/api.key")
s.socket = c.wrap_socket(s.socket, server_side=True); s.serve_forever()
P
docker exec -d "$run-api" python3 /work/api.py

in_ gateway "sed -e 's#__API_NETWORKS__#172.30.241.0/24#' -e 's#__POOL__#100.96.0.0/16#' /gateway/nftables.conf > /tmp/n; nft -f /tmp/n
  ip link add belay0 type wireguard; wg set belay0 listen-port 51820 private-key /work/gw.key
  ip address add 100.96.0.1/32 dev belay0; ip link set belay0 mtu 1420 up; ip route add 100.96.0.0/16 dev belay0"
docker exec -d -e BELAY_API=https://172.30.241.10 -e BELAY_TOKEN_FILE=/work/token -e BELAY_POOL=100.96.0.0/16 -e BELAY_GATEWAY_ADDRESS=100.96.0.1 \
  -e SSL_CERT_FILE=/work/api.pem "$run-gateway" sh -c 'python3 -I /gateway/belay_gateway.py > /work/gateway.log 2>&1'
in_ api 'ip route add 100.96.0.0/16 via 172.30.241.2'

computer() { # name key address
  echo "$2" > "$work/$1.key"
  # As Belay Connect sets it up on Windows: one address, one route, one peer allowed one address.
  in_ "$1" "ip link add belay0 type wireguard; wg set belay0 private-key /work/$1.key peer $gw_pub endpoint 172.30.242.2:51820 allowed-ips 100.96.0.1/32 persistent-keepalive 1
    ip address add $3/32 dev belay0; ip link set belay0 up; ip route add 100.96.0.1/32 dev belay0"
  for port in 7443 8000; do docker exec -d "$run-$1" sh -c "while true; do echo $1:$port | nc -l -p $port; done"; done
}
computer one "$a_key" 100.96.1.1; computer two "$b_key" 100.96.1.2
docker exec -d "$run-gateway" sh -c 'while true; do echo gateway | nc -l -p 9000; done'

failed=0
check() { # what, expected (yes|no), box, address, port
  local got=no; in_ "$3" "timeout 3 nc -w 2 $4 $5 </dev/null | grep -q ." 2>/dev/null && got=yes
  [ "$got" = "$2" ] && echo "pass  $1" || { echo "FAIL  $1 (reached: $got)"; failed=1; }
}
for _ in $(seq 30); do in_ api 'timeout 2 nc -w 1 100.96.1.1 7443 </dev/null | grep -q .' 2>/dev/null && break; sleep 1; done
check "Belay reaches the command port of a clinic's computer"        yes api 100.96.1.1 7443
check "and of another clinic's, through the same gateway"            yes api 100.96.1.2 7443
check "Belay cannot reach any other port on it, the controller's included" no api 100.96.1.1 8000

# Now as an attacker who controls computer one: route everything into the tunnel and try.
in_ one "wg set belay0 peer $gw_pub allowed-ips 0.0.0.0/0; ip route add 100.96.0.0/16 dev belay0; ip route add 172.30.241.0/24 dev belay0"
check "a computer cannot reach another clinic's computer"             no one 100.96.1.2 7443
check "nor Belay's network"                                           no one 172.30.241.10 443
check "nor anything on the gateway"                                   no one 100.96.0.1 9000
in_ one 'ip address add 100.96.1.2/32 dev belay0; ip address del 100.96.1.1/32 dev belay0'
check "taking another computer's address does not receive its commands" yes api 100.96.1.2 7443
said="$(in_ api 'timeout 3 nc -w 2 100.96.1.2 7443 </dev/null' || true)"
[ "$said" = two:7443 ] && echo "pass  they still go to the right one" || { echo "FAIL  answered by '$said'"; failed=1; }
in_ one 'ip address add 100.96.1.1/32 dev belay0; ip address del 100.96.1.2/32 dev belay0'

list "$B"; sleep 6
check "a revoked computer is cut off within seconds"                  no api 100.96.1.1 7443
check "and nobody else is"                                            yes api 100.96.1.2 7443
printf '{"peers":[%s,{"public_key":"AAAA","address":"100.96.1.9"}]}' "$A" > "$work/peers"; sleep 5
check "a malformed list is refused whole"                             no api 100.96.1.1 7443
grep -q "peer list not applied" "$work/gateway.log" || { echo "FAIL  the refusal was not logged"; failed=1; }
echo "$([ $failed = 0 ] && echo passed || echo FAILED)"; exit $failed
