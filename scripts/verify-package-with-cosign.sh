#!/usr/bin/env bash
# Verifies an .edgepkg signature with Sigstore cosign, independently of the platform's own verifier.
#
# The package carries manifest.json (the signed bytes), manifest.sig (base64 ASN.1 DER ECDSA P-256/SHA-256
# signature) and signature.json (key id). The platform publishes its public keys at
# GET /api/system/signing-keys (PEM). This is exactly what `cosign sign-blob --key` produces, so:
#
#   ./scripts/verify-package-with-cosign.sh <package.edgepkg> <signing-public-key.pem>
#
# Requires: cosign (https://github.com/sigstore/cosign/releases) and unzip.
set -euo pipefail

PACKAGE="${1:?package path}"
PUBKEY="${2:?public key PEM}"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

unzip -q -o "$PACKAGE" manifest.json manifest.sig signature.json -d "$WORK"
echo "Key id in package: $(sed -n 's/.*"keyId":"\([^"]*\)".*/\1/p' "$WORK/signature.json")"

# cosign accepts a base64 signature file for --signature.
cosign verify-blob --key "$PUBKEY" --signature "$WORK/manifest.sig" "$WORK/manifest.json" --insecure-ignore-tlog=true
echo "cosign: manifest signature VERIFIED"

# Also confirm every file hash listed in the manifest (cosign only covers the manifest bytes).
unzip -q -o "$PACKAGE" -d "$WORK/all"
grep -o '"path":"[^"]*","sha256":"[0-9a-f]*"' "$WORK/manifest.json" | while IFS= read -r entry; do
  path="$(echo "$entry" | sed -n 's/.*"path":"\([^"]*\)".*/\1/p')"
  expected="$(echo "$entry" | sed -n 's/.*"sha256":"\([0-9a-f]*\)".*/\1/p')"
  actual="$(sha256sum "$WORK/all/$path" | cut -d' ' -f1)"
  if [ "$expected" != "$actual" ]; then
    echo "HASH MISMATCH for $path" >&2
    exit 1
  fi
  echo "sha256 ok: $path"
done
