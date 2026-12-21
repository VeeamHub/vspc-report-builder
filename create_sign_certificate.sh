#!/bin/bash
# Copyright (c) Veeam Software Group GmbH.
#
# Linux/macOS equivalent of create_sign_certificate.ps1: creates a self-signed
# code-signing certificate and exports it to ./sign.p12 for build.sh.
# Run it once and sign every release with the same certificate: the catalog
# lists the certificate's fingerprint, so a new certificate needs a catalog change.
# For testing only; sign production plugins with a certificate from a trusted CA.
#
# Usage: ./create_sign_certificate.sh [--password <password>] [--path <file>]
#   The password can also come from the CERT_PASSWORD environment variable;
#   without either, the script asks for it. It is never stored in this script.

set -euo pipefail

CERT_PATH="sign.p12"
PASSWORD="${CERT_PASSWORD:-}"

while [ $# -gt 0 ]; do
  case "$1" in
    -p|--password) PASSWORD="${2:?--password needs a value}"; shift 2 ;;
    -o|--path) CERT_PATH="${2:?--path needs a value}"; shift 2 ;;
    -h|--help) sed -n '2,13p' "$0"; exit 0 ;;
    *) echo "Unknown option: $1 (see --help)" >&2; exit 2 ;;
  esac
done

if [ -e "$CERT_PATH" ]; then
  echo "'$CERT_PATH' already exists; the signing certificate is created only once." >&2
  echo "Keep using it. To replace it on purpose, move it away first and list the new fingerprint in the catalog." >&2
  exit 1
fi

if [ -z "$PASSWORD" ]; then
  read -r -s -p "Password for the new certificate: " PASSWORD; echo
  read -r -s -p "Repeat the password: " CONFIRM; echo
  if [ "$PASSWORD" != "$CONFIRM" ]; then
    echo "The passwords don't match." >&2
    exit 1
  fi
fi
if [ "${#PASSWORD}" -lt 12 ] || [ "$PASSWORD" = "CertificatePassword123" ]; then
  echo "Choose a password of at least 12 characters (and not the old default)." >&2
  exit 1
fi

WORK_DIR="$(mktemp -d)"
trap 'rm -rf "$WORK_DIR"' EXIT

# Start validity one day in the past: a signing timestamp that lands in the same second as
# notBefore is treated as outside the validity period (NU3037) and the package is rejected.
utc_date() { date -u -v"$1" +%Y%m%d%H%M%SZ 2>/dev/null || date -u -d "$2" +%Y%m%d%H%M%SZ; }
NOT_BEFORE="$(utc_date -1d '1 day ago')"
NOT_AFTER="$(utc_date +1y '1 year')"

# Requires OpenSSL 3.4+ for -not_before/-not_after.
openssl req -x509 -newkey rsa:2048 -sha256 -nodes -quiet \
  -not_before "$NOT_BEFORE" -not_after "$NOT_AFTER" \
  -subj "/CN=Chris Arceneaux/OU=Veeam Community Plugins" \
  -addext "basicConstraints=critical,CA:FALSE" \
  -addext "keyUsage=critical,digitalSignature" \
  -addext "extendedKeyUsage=codeSigning" \
  -keyout "$WORK_DIR/key.pem" -out "$WORK_DIR/cert.pem"

# The password goes to openssl through the environment, not the command line, so it doesn't show in process lists.
(umask 077 && SIGN_CERT_PASSWORD="$PASSWORD" openssl pkcs12 -export -name "Veeam Community Plugins" \
  -inkey "$WORK_DIR/key.pem" -in "$WORK_DIR/cert.pem" \
  -out "$CERT_PATH" -passout env:SIGN_CERT_PASSWORD)

echo "Certificate has been created: $CERT_PATH"
echo "SHA-256 fingerprint (for the catalog's signingCertificates):"
openssl x509 -in "$WORK_DIR/cert.pem" -noout -fingerprint -sha256 | cut -d= -f2 | tr -d ':'
