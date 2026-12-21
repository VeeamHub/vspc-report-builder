# Configuration

Service settings, where the plugin keeps its data, and how it protects that data.

- [Configuration](#configuration)
  - [Settings](#settings)
  - [Data and logs](#data-and-logs)
  - [Security](#security)
    - [Access control](#access-control)
    - [Email encryption](#email-encryption)

## Settings

Settings live in `src/Service/appsettings.json`, under `ReportBuilder`.

| Key | Default | Description |
|-----|---------|-------------|
| `ReportBuilder:DataDirectory` | `%ProgramData%\VeeamReportBuilder\Data` | Report definitions, run history, and generated files. |
| `ReportBuilder:SchedulerIntervalSeconds` | `30` | How often due schedules are checked. |
| `ReportBuilder:MaxRowsPerMetric` | `100000` | Row cap for each metric. Truncation is recorded in the output. |
| `ReportBuilder:MaxRequestsPerMetric` | `1000` | Cap on per-item calls for a metric with path parameters, applied at each level of the source chain. |
| `ReportBuilder:MaxParallelRequests` | `4` | Concurrent per-item calls to the VSPC REST API. |
| `ReportBuilder:DisableAuthorizationInDevelopment` | `false` | Skips the role check **only** when `ASPNETCORE_ENVIRONMENT=Development`. |
| `ReportBuilder:MaxEmailAttachmentMegabytes` | `20` | Larger files are not attached to report emails. |
| `ReportBuilder:DevelopmentVspcRestUrl` | none | Only used when `ASPNETCORE_ENVIRONMENT=Development`: a stand-in VSPC REST API (for example `http://localhost:3600/api/v3`) for local testing without a VSPC server. |
| `ReportBuilder:AllowedRemoteAddresses` | `[]` | Extra IP addresses allowed to call `/api/*`, on top of this machine's own addresses. These calls use plain HTTP, so the VSPC user header can be read or forged on the network; use only on a trusted, isolated network. The service logs a warning at startup when this is set. |
| `ReportBuilder:RequirePrivilegedLocalCaller` | `true` | See [Access control](#access-control). Turn this off only if VSPC runs under an account that is not SYSTEM, a built-in service account or a local administrator. |

## Data and logs

Data is stored in `%ProgramData%\VeeamReportBuilder\Data` (or `DataDirectory`), and logs in `%ProgramData%\VeeamReportBuilder\Logs`. To use a different root folder (for example on non-Windows dev machines), set `REPORT_BUILDER_ROOT`.

At startup on Windows the service limits `%ProgramData%\VeeamReportBuilder` (and `DataDirectory`, if it's elsewhere) to SYSTEM and the local Administrators group, removing inherited permissions such as Users. The folder holds report output, run history, logs and the Data Protection keys that decrypt stored SMTP passwords. It's skipped, with a note in the log, if the service runs as an account that is neither SYSTEM nor an administrator.

## Security

### Access control

Only Portal Administrators can use the plugin. The service identifies the signed-in user from the `X-User-Uid` header that the VSPC portal adds, and checks their role with VSPC on every request.

API calls from other machines are refused unless their address is listed in `AllowedRemoteAddresses`.

### Email encryption

The Settings page warns when the SMTP TLS mode can send mail unencrypted: `none`, `startTlsWhenAvailable`, or `auto` on any port other than 465 (MailKit's `auto` uses STARTTLS only when the server offers it). Each such send is also logged as a warning.
