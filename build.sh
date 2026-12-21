#!/bin/bash
# Builds the UI and Service, then packs and signs the plugin .nupkg.
#
# Usage: ./build.sh [--password <password>]
#   Signs with CERT_PATH (default: sign.p12). The certificate's password comes from --password or the
#   CERT_PASSWORD environment variable; without either, the script asks for it. If the default sign.p12
#   doesn't exist yet, it is created once with create_sign_certificate.sh and reused by every later build.
set -e

PASSWORD="${CERT_PASSWORD:-}"
while [ $# -gt 0 ]; do
  case "$1" in
    -p|--password) PASSWORD="${2:?--password needs a value}"; shift 2 ;;
    -h|--help) sed -n '2,7p' "$0"; exit 0 ;;
    *) echo "Unknown option: $1 (see --help)" >&2; exit 2 ;;
  esac
done

# Settle the certificate before the long build, so a missing file or wrong password fails at once.
if [ -n "$CERT_PATH" ] && [ ! -f "$CERT_PATH" ]; then
  echo "Certificate file '$CERT_PATH' (from CERT_PATH) not found." >&2
  exit 1
fi
CERT_PATH="${CERT_PATH:-sign.p12}"

if [ ! -f "$CERT_PATH" ]; then
  echo "No signing certificate yet: creating $CERT_PATH once. Every later build reuses it."
  if [ -z "$PASSWORD" ]; then
    read -r -s -p "Password for the new certificate: " PASSWORD; echo
    read -r -s -p "Repeat the password: " CONFIRM; echo
    if [ "$PASSWORD" != "$CONFIRM" ]; then
      echo "The passwords don't match." >&2
      exit 1
    fi
  fi
  CERT_PASSWORD="$PASSWORD" ./create_sign_certificate.sh --path "$CERT_PATH"
elif [ -z "$PASSWORD" ]; then
  read -r -s -p "Password for $CERT_PATH: " PASSWORD; echo
fi

# Check the password opens the certificate (also files exported by older Windows versions, with -legacy).
if command -v openssl >/dev/null 2>&1; then
  if ! SIGN_CERT_PASSWORD="$PASSWORD" openssl pkcs12 -in "$CERT_PATH" -passin env:SIGN_CERT_PASSWORD -noout 2>/dev/null \
     && ! SIGN_CERT_PASSWORD="$PASSWORD" openssl pkcs12 -legacy -in "$CERT_PATH" -passin env:SIGN_CERT_PASSWORD -noout 2>/dev/null; then
    echo "The password doesn't open '$CERT_PATH'." >&2
    exit 1
  fi
fi

rm -rf ./src/Service/bin/
rm -rf ./content/any/any/ui-layout-config ./content/any/any/ui-content ./content/any/any/ui-script ./content/any/any/service ./content/any/any/agent

cd ./src/UI/
npm install
npm run build:production
cd ../..

cp -r ./src/UI/build/. ./content/any/any/

CONFIGURATION=Release
dotnet publish ./src/Service/ReportBuilder.Service.csproj -c:$CONFIGURATION -p:PublishProfile=FolderProfile

mkdir -p ./content/any/any/service
cp -r ./src/Service/bin/publish/. ./content/any/any/service/

mkdir -p ./build
dotnet pack ./src/Service/ReportBuilder.Service.csproj --output "./build" --no-build --no-dependencies --no-restore

# dotnet nuget sign only takes the password as an argument.
dotnet nuget sign ./build/*.nupkg --certificate-path "$CERT_PATH" --certificate-password "$PASSWORD" --timestamper http://timestamp.digicert.com --verbosity detailed
