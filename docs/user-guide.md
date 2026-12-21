# User Guide

What Report Builder does and how to use it. To build the package yourself, see [Building](building.md).

- [User Guide](#user-guide)
  - [Accessing the plugin](#accessing-the-plugin)
  - [Reports](#reports)
  - [Templates](#templates)
  - [Settings](#settings)
  - [Notes and limitations](#notes-and-limitations)

## Accessing the plugin

1. Download `ReportBuilder.<version>.nupkg` from this repository's [releases](https://github.com/VeeamHub/vspc-report-builder/releases).
2. Upload it in **VSPC > Configuration > Catalog > Upload Custom Plugin**.
3. Wait 10 seconds
4. Refresh browser until the new plugin shows a status of `Configured`
5. Click on the newly installed Report Builder box

Only users with the **Portal Administrator** role can open and use the plugin. The UI is registered for that role only, and the service checks the role on every request, so other users can't open the plugin or call its API.

## Reports

- Build reports from any of the **547** VSPC REST API metrics, in the order you choose. Metrics that need an ID in the URL (for example a company's sites) are read once for each item they depend on. See [Metric catalog](metric-catalog.md).
- Limit a report to selected companies and resellers. Rows that can't be tied to a selected organization are left out, so a scoped report can be sent to the customer it describes.
- Output as JSON or CSV, keeping a set number of generated files per report.
- Schedule reports hourly, daily, weekly or monthly in any time zone, or run them on demand.
- Email reports after scheduled runs, or send any generated file manually.
- Review each run's status, timestamped log and output in its history.

## Templates

- Save a report's name, description and ordered metrics as a template, and start new reports from it.
- Edit, import, export and delete templates. Versions go up with each change, and imports ask before overwriting a template with the same name.
- 12 read-only built-in templates for daily operations, billing and capacity, infrastructure coverage and security audits.

## Settings

- Send email through the SMTP server configured in VSPC, or through a separate server. Passwords are stored encrypted.
- A warning appears when the SMTP TLS mode can send mail unencrypted. See [Configuration](configuration.md#email-encryption).
- Choose how much detail run logs record (Error, Warning, Information or Debug).

## Notes and limitations

- Reports are stored on the plugin host and downloaded through the portal. Files larger than 50 MB must be retrieved from the data directory.
- Report generation runs one report at a time. A schedule that comes due while the same report is still generating is skipped and logged.
- The default catalog targets VSPC REST API v3. If an endpoint isn't available in your VSPC version, it shows up as a per-metric error. Adjust the [catalog override](metric-catalog.md) to match your version.
