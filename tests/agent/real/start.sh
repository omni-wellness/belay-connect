export DISPLAY=:1 GTK_MODULES=gail:atk-bridge NO_AT_BRIDGE=0
Xvfb :1 -screen 0 1400x1000x24 >/dev/null 2>&1 & sleep 1
exec dbus-run-session -- bash -c '
/usr/libexec/at-spi-bus-launcher --launch-immediately & sleep 1
gsettings set org.gnome.desktop.interface toolkit-accessibility true 2>/dev/null
openbox & sleep 1; python3 /app.py ${ROWS:-40} & sleep 2
cd /tmp; openssl req -x509 -newkey rsa:2048 -noenc -days 2 -keyout k.pem -out c.pem -subj /CN=localhost -addext subjectAltName=DNS:localhost,IP:127.0.0.1 2>/dev/null
printf "obs\tcomputer.observe.semantic\nact\tcomputer.observe.semantic,computer.act.semantic\n" > t
export NOCA_SERVICE_TLS_CERT_FILE=/tmp/c.pem NOCA_SERVICE_TLS_KEY_FILE=/tmp/k.pem NOCA_SERVICE_AUTH_TOKEN_FILE=/tmp/t PYTHONPATH=/c COMPUTER_INTERACTION_HOST=0.0.0.0
cd /c && exec /v/bin/python -m computer_controller.run_server'
