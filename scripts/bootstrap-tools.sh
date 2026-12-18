#!/usr/bin/env bash
# Download the pinned OPA binary used by Rego policy checks and OPA parity tests.
# The binary is placed in .tools/ (git-ignored). Set OPA_BINARY to override discovery.
set -euo pipefail

OPA_VERSION="${OPA_VERSION:-1.23.3}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TARGET_DIR="$ROOT/.tools"
TARGET="$TARGET_DIR/opa"

if [[ -x "$TARGET" ]] && "$TARGET" version 2>/dev/null | grep -q "Version: $OPA_VERSION"; then
  echo "OPA $OPA_VERSION already present at $TARGET"
  exit 0
fi

os="$(uname -s | tr '[:upper:]' '[:lower:]')"
arch="$(uname -m)"
case "$os/$arch" in
  linux/x86_64) asset="linux_amd64_static" ;;
  linux/aarch64 | linux/arm64) asset="linux_arm64_static" ;;
  darwin/x86_64) asset="darwin_amd64_static" ;;
  darwin/arm64) asset="darwin_arm64_static" ;;
  *)
    echo "Unsupported platform $os/$arch. Download OPA $OPA_VERSION manually and set OPA_BINARY." >&2
    exit 1
    ;;
esac

url="https://github.com/open-policy-agent/opa/releases/download/v${OPA_VERSION}/opa_${asset}"
mkdir -p "$TARGET_DIR"
tmp="$(mktemp "$TARGET_DIR/opa.download.XXXXXX")"
trap 'rm -f "$tmp"' EXIT
echo "Downloading OPA $OPA_VERSION from $url"
curl -fsSL "$url" -o "$tmp"
chmod 0755 "$tmp"
mv "$tmp" "$TARGET"
trap - EXIT
"$TARGET" version | head -n 2
echo "Installed $TARGET. Production CI should verify a pinned checksum for this download; see DEVELOPMENT.md."
