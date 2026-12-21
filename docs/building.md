# Building

How to build, sign and develop the Report Builder plugin.

- [Building](#building)
  - [Build](#build)
    - [Prerequisites](#prerequisites)
    - [Building the package](#building-the-package)
    - [Reproducible builds](#reproducible-builds)
    - [Package ID](#package-id)
  - [Development](#development)
  - [Project layout](#project-layout)

## Build

### Prerequisites

- .NET SDK 10.0.403 or a later 10.0.4xx patch (pinned in `global.json`; the service targets .NET 8).
- Node.js 20.12+ and npm 10.5+.
- A code-signing certificate saved as `sign.p12`.

The certificate is not in git; everything else the build needs is, including the Veeam UI packages in `npm_packages/` (Veeam's proprietary UI Kit, licensed separately under `npm_packages/LICENSE.txt`, not the MIT License). npm downloads the remaining packages from the registry at the versions in `package-lock.json`.

To create a self-signed test certificate, run `create_sign_certificate.ps1` on Windows or `./create_sign_certificate.sh` on macOS/Linux (needs OpenSSL 3.4+). VSPC accepts self-signed certificates without importing them on the server. The certificate must be a code-signing end-entity certificate with a critical `basicConstraints` extension set to `CA:FALSE`, which `create_sign_certificate.sh` adds. A certificate without that extension fails with "invalid package signature". `dotnet nuget verify` reports any self-signed certificate as untrusted (NU3018), which is expected.

### Building the package

```bash
./build.sh          # or build.bat on Windows
```

The signed package is written to `./build/ReportBuilder.<version>.nupkg`. Upload it in **VSPC > Configuration > Plugins > Catalog**. You can override the signing certificate with the `CERT_PATH` and `CERT_PASSWORD` environment variables.

### Reproducible builds

Building the same commit on another machine gives a package whose files are byte-identical to the original, except `.signature.p7s`, which holds your own signature and its timestamp. `.gitattributes` checks text files out with LF on every OS, and the service project maps its build folder to a fixed path (`PathMap`) so the binaries don't record where the repository was cloned.

### Package ID

The package ID (`<id>` in `ReportBuilder.nuspec`) must not start with `Veeam`. VSPC treats such packages as official Veeam packages and only accepts them if they're signed by Veeam Software Group GmbH. Otherwise it fails with "invalid package signature", and the server's `PluginLibrary.log` shows `NU3003 ... not in allowed subject list for Veeam packages`.

## Development

```bash
# service (port 33261), auth bypass for local UI work
cd src/Service
ASPNETCORE_ENVIRONMENT=Development REPORT_BUILDER_ROOT=/tmp/rb \
ReportBuilder__DisableAuthorizationInDevelopment=true dotnet run

# tests
dotnet test tests/Service.Tests

# UI
cd src/UI && npm install && npm run start
```

Without a VSPC server, plugin registration retries in the background and metric collection fails. Those failures are recorded in each run's details. See [Configuration](configuration.md) for the settings used here.

## Project layout

```
content/any/any/
  plugin.manifest.xml          # plugin id a1022f7c296c4a2d8a17835022125846, port 33261
  rest-specification/api.yml   # endpoints the VSPC UI proxy forwards to the service
docs/                          # documentation
src/Service/                   # .NET 8 plugin service
  Api/                         # minimal API endpoints + Portal Administrator filter
  Metrics/                     # metric catalog (hierarchy) + loader
  Templates/                   # template store
  Reports/                     # models, file store, schedule calculator, generator, CSV/JSON writer,
                               # scheduler + generation background services
  Vspc/                        # VSPC REST (API key) and Users gRPC clients
  Manifest/, Registration/     # from template: manifest parsing, plugin registration
src/UI/                        # React UI (VSPC shared components)
  src/views/pages/ReportsPage/ # report list, editor, metric picker, schedule editor, run history
  src/views/pages/TemplatesPage/ # template list, import/export
tests/Service.Tests/           # xUnit tests (schedule calculation, output writers)
tools/                         # metric catalog generator and validator, VSPC connection diagnostics
```
