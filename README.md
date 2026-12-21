# Report Builder — VSPC Community Plugin

A Veeam Service Provider Console (VSPC) plugin for building custom reports from VSPC REST API data.

- Build reports from hundreds of VSPC REST API metrics, scoped to selected companies and resellers.
- Schedule them or run them on demand, and email the results.
- Start from built-in templates or save your own.

Only users with the **Portal Administrator** role can open and use the plugin.

## 🚀 Quick start

> [!TIP]
> Install this plugin and more using the [Plugin Manager](https://github.com/VeeamHub/veeam-custom-plugins)!

1. Download `ReportBuilder.<version>.nupkg` from this repository's [releases](https://github.com/VeeamHub/vspc-report-builder/releases).
2. Upload it in **VSPC > Configuration > Catalog > Upload Custom Plugin**.
3. Wait 10 seconds
4. Refresh browser until the new plugin shows a status of `Configured`
5. Click on the newly installed Report Builder box

## 📗 Documentation

- [User Guide](docs/user-guide.md): opening the plugin, reports, templates, settings, and limitations.
- [Configuration](docs/configuration.md): service settings, data and log folders, and security.
- [Metric Catalog](docs/metric-catalog.md): where the metrics come from and how to regenerate them for a new VSPC version.
- [Building](docs/building.md): prerequisites, building and signing the package, local development, and the project layout.

## ✍ Contributions

We welcome contributions from the community! We encourage you to create [issues](https://github.com/VeeamHub/vspc-report-builder/issues/new/choose) for Bugs & Feature Requests and submit Pull Requests. For more detailed information, refer to our [Contributing Guide](CONTRIBUTING.md).

## 🤝🏾 License

* [MIT License](LICENSE)
* The Veeam UI packages in [`npm_packages/`](npm_packages) are Veeam's proprietary UI Kit and are not covered by the MIT License. They are licensed separately under [`npm_packages/LICENSE.txt`](npm_packages/LICENSE.txt).

## 🤔 Questions

If you have any questions or something is unclear, please don't hesitate to [create an issue](https://github.com/VeeamHub/vspc-report-builder/issues/new/choose) and let us know!
