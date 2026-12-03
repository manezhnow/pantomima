#!/usr/bin/env bash
# Set up a Linux machine (a cloud agent container, a devcontainer, a fresh Ubuntu box) to build
# and test everything CI runs on Linux: Rust, the TypeScript packages, the .NET client, the GTK e2e
# suites, and compile checks of the WPF fixture and of the Windows/macOS backends.
#
#   sudo scripts/setup-linux-dev.sh      # or as root; safe to run again
#
# Ubuntu 24.04+ only. .NET comes from the Ubuntu archive (dotnet-sdk-10.0), not from
# dot.net/dotnet-install.sh: agent containers often block builds.dotnet.microsoft.com, while apt
# mirrors are reachable wherever package managers are.
set -euo pipefail

if [[ $EUID -ne 0 ]]; then
  exec sudo -E "$0" "$@"
fi

export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get install -y -qq --no-install-recommends \
  dotnet-sdk-10.0 \
  xvfb dbus dbus-x11 at-spi2-core libatk-bridge2.0-0 python3-gi gir1.2-gtk-3.0 \
  >/dev/null

# Cross-target clippy for the Windows and macOS backends (no linking, so no SDKs needed).
if command -v rustup >/dev/null; then
  rustup target add x86_64-pc-windows-msvc aarch64-apple-darwin >/dev/null 2>&1 || true
fi

# python3-gi is built for the distro Python. A newer python3 on PATH (or behind the
# alternatives link) cannot import it, so the GTK test app exits at once.
for py in /usr/bin/python3.12 /usr/bin/python3; do
  if "$py" -c 'import gi' 2>/dev/null; then
    echo "GTK test app Python: PANTOMIMA_PYTHON=$py"
    break
  fi
done

dotnet --version
