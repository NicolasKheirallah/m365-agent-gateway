#!/usr/bin/env bash
# Install pinned developer/verification tools into git-ignored .tools/:
#   - Open Policy Agent 1.23.3 (policy tests and OPA parity)
#   - Helm 3.19.0 (chart lint/render verification; no cluster required)
# Downloads are version-pinned and verified against the vendor-published SHA-256.
# Override discovery with OPA_BINARY / HELM_BINARY as documented in DEVELOPMENT.md.
set -euo pipefail

OPA_VERSION="${OPA_VERSION:-1.23.3}"
HELM_VERSION="${HELM_VERSION:-3.19.0}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TARGET_DIR="$ROOT/.tools"
mkdir -p "$TARGET_DIR"

sha256_file() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | awk '{print $1}'
  elif command -v shasum >/dev/null 2>&1; then
    shasum -a 256 "$1" | awk '{print $1}'
  else
    echo "No SHA-256 utility (sha256sum or shasum) is available." >&2
    exit 1
  fi
}

verify_checksum() {
  local file="$1" expected="$2" label="$3"
  local actual
  actual="$(sha256_file "$file")"
  if [[ -z "$expected" || "$actual" != "$expected" ]]; then
    echo "SHA-256 verification failed for $label." >&2
    exit 1
  fi
  echo "SHA-256 verified: $label"
}

os="$(uname -s | tr '[:upper:]' '[:lower:]')"
arch="$(uname -m)"

# ------------------------------------------------------------------ OPA
OPA_TARGET="$TARGET_DIR/opa"
if [[ -x "$OPA_TARGET" ]] && "$OPA_TARGET" version 2>/dev/null | grep -q "Version: $OPA_VERSION"; then
  echo "OPA $OPA_VERSION already present at $OPA_TARGET"
else
  case "$os/$arch" in
    linux/x86_64) opa_asset="linux_amd64_static" ;;
    linux/aarch64 | linux/arm64) opa_asset="linux_arm64_static" ;;
    darwin/x86_64) opa_asset="darwin_amd64_static" ;;
    darwin/arm64) opa_asset="darwin_arm64_static" ;;
    *) echo "Unsupported OPA platform $os/$arch. Install OPA $OPA_VERSION manually and set OPA_BINARY." >&2; exit 1 ;;
  esac
  opa_url="https://github.com/open-policy-agent/opa/releases/download/v${OPA_VERSION}/opa_${opa_asset}"
  opa_tmp="$(mktemp "$TARGET_DIR/opa.download.XXXXXX")"
  opa_sum="$(mktemp "$TARGET_DIR/opa.sha256.XXXXXX")"
  trap 'rm -f "$opa_tmp" "$opa_sum"' EXIT
  echo "Downloading OPA $OPA_VERSION from $opa_url"
  curl -fsSL "$opa_url" -o "$opa_tmp"
  curl -fsSL "${opa_url}.sha256" -o "$opa_sum"
  verify_checksum "$opa_tmp" "$(awk 'NR==1 {print $1}' "$opa_sum")" "OPA $OPA_VERSION"
  chmod 0755 "$opa_tmp"
  mv "$opa_tmp" "$OPA_TARGET"
  rm -f "$opa_sum"
  trap - EXIT
  "$OPA_TARGET" version | head -n 2
fi

# ------------------------------------------------------------------ Helm
HELM_TARGET="$TARGET_DIR/helm"
if [[ -x "$HELM_TARGET" ]] && "$HELM_TARGET" version --short 2>/dev/null | grep -q "v${HELM_VERSION}"; then
  echo "Helm $HELM_VERSION already present at $HELM_TARGET"
else
  case "$os/$arch" in
    linux/x86_64) helm_os="linux-amd64" ;;
    linux/aarch64 | linux/arm64) helm_os="linux-arm64" ;;
    darwin/x86_64) helm_os="darwin-amd64" ;;
    darwin/arm64) helm_os="darwin-arm64" ;;
    *) echo "Unsupported Helm platform $os/$arch. Install Helm $HELM_VERSION manually and set HELM_BINARY." >&2; exit 1 ;;
  esac
  helm_asset="helm-v${HELM_VERSION}-${helm_os}.tar.gz"
  helm_base="https://get.helm.sh/${helm_asset}"
  helm_work="$(mktemp -d "${TMPDIR:-/tmp}/m365-helm.XXXXXX")"
  trap 'rm -rf "$helm_work"' EXIT
  echo "Downloading Helm $HELM_VERSION from $helm_base"
  curl -fsSL "${helm_base}.sha256sum" -o "$helm_work/helm.sha256"
  curl -fsSL "$helm_base" -o "$helm_work/$helm_asset"
  verify_checksum "$helm_work/$helm_asset" "$(awk 'NR==1 {print $1}' "$helm_work/helm.sha256")" "Helm $HELM_VERSION"
  tar -xzf "$helm_work/$helm_asset" -C "$helm_work"
  install -m 0755 "$helm_work/${helm_os}/helm" "$HELM_TARGET"
  rm -rf "$helm_work"
  trap - EXIT
  "$HELM_TARGET" version --short
fi

echo "Pinned verification tools are ready in $TARGET_DIR."
