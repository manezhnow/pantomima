#!/usr/bin/env bash
# Run a command inside a throwaway headless Linux desktop: Xvfb, a D-Bus session
# and the AT-SPI bus. Used by CI and for local runs of the Linux backend tests.
#
#   scripts/with-linux-desktop.sh cargo test -p pantomima-backend-linux --test gtk
#
# Needs: xvfb, dbus, at-spi2-core (and python3-gi gir1.2-gtk-3.0 for the test app).
set -euo pipefail

if [[ -z "${PANTOMIMA_INSIDE_DESKTOP:-}" ]]; then
  export PANTOMIMA_INSIDE_DESKTOP=1
  exec dbus-run-session -- "$0" "$@"
fi

display=":${PANTOMIMA_DISPLAY:-99}"
Xvfb "$display" -screen 0 1280x800x24 -nolisten tcp >/dev/null 2>&1 &
xvfb_pid=$!
launcher=""
for candidate in /usr/libexec/at-spi-bus-launcher /usr/lib/at-spi2-core/at-spi-bus-launcher; do
  [[ -x "$candidate" ]] && launcher="$candidate" && break
done
if [[ -z "$launcher" ]]; then
  echo "at-spi-bus-launcher not found; install at-spi2-core" >&2
  exit 1
fi
export DISPLAY="$display"
"$launcher" --launch-immediately >/dev/null 2>&1 &
launcher_pid=$!
trap 'kill $launcher_pid $xvfb_pid 2>/dev/null || true' EXIT
sleep 1
"$@"
