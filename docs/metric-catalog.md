# Metric Catalog

The metric catalog houses all metrics available for report generation.

## Overview

The metrics come from [src/Service/Metrics/metric-catalog.json](../src/Service/Metrics/metric-catalog.json), which is embedded in the service. It's generated from the VSPC REST API specification (Portal Administrator scope) and has one section per API tag and one metric per `GET` operation: 547 metrics in 42 sections. Endpoints whose path, operation ID or summary mentions `credential`, `key` or `password` are left out, so reports can't copy credential, API key or password details into files or emails.

To change the catalog without rebuilding, put a `metric-catalog.json` with the same structure in the plugin data directory and restart the service.

Metric IDs are the specification's `operationId`s, so reports and templates keep working as long as VSPC keeps the same operation names. Metrics a VSPC version no longer offers are reported as errors in the run, and left out when a template is used.

## Regenerating metrics for a new VSPC version

1. Download the OpenAPI 3.0 specification of the new VSPC REST API version for the **Portal Administrator** role, for example `specification-3.7-PortalAdministrator-full-complexQueryParameters-OpenApi_3_0.json`.
2. Generate the catalog. This overwrites `src/Service/Metrics/metric-catalog.json` and lists the endpoints it left out, with the reason for each:

   ```bash
   python3 tools/generate_metric_catalog.py /path/to/specification-OpenApi_3_0.json
   ```

3. Optionally, check every metric against a VSPC server running that version. This makes read-only `GET` requests with `limit=1`:

   ```bash
   VSPC_URL=https://vspc.example.com VSPC_USER=... VSPC_PASS=... python3 tools/validate_catalog_live.py src/Service/Metrics/metric-catalog.json
   ```

4. Run the tests. They fail if a built-in template uses a metric that's no longer in the catalog. If so, update `src/Service/Templates/builtin-templates.json` and raise that template's `version`:

   ```bash
   dotnet test tests/Service.Tests
   ```

5. Update the metric and section counts here and in the [User Guide](user-guide.md#reports), raise the plugin version, and [build](building.md#build) the package.
