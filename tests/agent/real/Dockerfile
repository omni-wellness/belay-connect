FROM debian:trixie-slim
RUN apt-get update -qq && apt-get install -y -qq --no-install-recommends python3 python3-venv python3-gi gir1.2-gtk-3.0 gir1.2-atspi-2.0 at-spi2-core dbus dbus-x11 xvfb openbox openssl ca-certificates curl procps xauth >/dev/null && rm -rf /var/lib/apt/lists/*
COPY controllers/computer_controller/requirements.txt /r.txt
RUN python3 -m venv --system-site-packages /v && (/v/bin/pip install -q -r /r.txt || (sed -i 's/^Pillow.*/Pillow/;s/^google-re2.*/google-re2/' /r.txt && /v/bin/pip install -q -r /r.txt))
COPY controllers /c
COPY app.py start.sh /
RUN useradd -m u && mkdir -p /c/logs && chown -R u /c/logs
USER u
CMD ["bash","/start.sh"]
