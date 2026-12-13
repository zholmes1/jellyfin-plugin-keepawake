#!/bin/bash
# One-time setup for the plugin's "Keep awake with the lid closed" setting.
#
# Installs /etc/sudoers.d/jellyfin-keepawake, which lets your user run exactly these two
# commands as root without a password, and nothing else:
#   /usr/bin/pmset -a disablesleep 1
#   /usr/bin/pmset -a disablesleep 0
#
#   ./setup-lid-closed.sh            install (asks for your password once)
#   ./setup-lid-closed.sh --remove   uninstall
#
# Set JELLYFIN_USER if Jellyfin runs as a different user than you.
set -euo pipefail

RULE_FILE=/etc/sudoers.d/jellyfin-keepawake
JF_USER="${JELLYFIN_USER:-$(id -un)}"

if [[ "${1:-}" == "--remove" ]]; then
  sudo /usr/bin/pmset -a disablesleep 0
  sudo rm -f "$RULE_FILE"
  echo "Removed $RULE_FILE and turned macOS sleep back on."
  exit 0
fi

tmp="$(mktemp)"
trap 'rm -f "$tmp"' EXIT
printf '%s ALL=(root) NOPASSWD: /usr/bin/pmset -a disablesleep 1, /usr/bin/pmset -a disablesleep 0\n' "$JF_USER" > "$tmp"

# Validate before installing. A malformed file in sudoers.d would break sudo entirely.
/usr/sbin/visudo -cqf "$tmp"
sudo install -m 0440 -o root -g wheel "$tmp" "$RULE_FILE"

# Prove the rule works without a password and that this macOS accepts the setting.
sudo -k
if ! sudo -n /usr/bin/pmset -a disablesleep 1; then
  echo "The rule was installed but sudo still asks for a password. Check that /etc/sudoers includes sudoers.d." >&2
  exit 1
fi
if ! pmset -g | grep -q 'SleepDisabled[[:space:]]*1'; then
  sudo -n /usr/bin/pmset -a disablesleep 0 || true
  echo "pmset did not accept 'disablesleep' on this macOS version." >&2
  exit 1
fi
sudo -n /usr/bin/pmset -a disablesleep 0

echo "Done. Jellyfin (running as $JF_USER) can now keep the Mac awake with the lid closed."
echo "Turn on \"Keep awake with the lid closed\" in Dashboard > Plugins > macOS Keep Awake."
