// Copyright © Veeam Software Group GmbH.

using System;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NReco.Logging.File;
using Veeam.AC.Service.PluginManager;
using ReportBuilder.Service;
using ReportBuilder.Service.Api;
using ReportBuilder.Service.Email;
using ReportBuilder.Service.Handlers;
using ReportBuilder.Service.Manifest;
using ReportBuilder.Service.Metrics;
using ReportBuilder.Service.Registration;
using ReportBuilder.Service.Reports;
using ReportBuilder.Service.Vspc;

var builder = WebApplication.CreateBuilder(args);
var registryAddress = builder.Configuration.GetValue("GRPC_PLUGIN_REGISTRY_ADDRESS", string.Empty); // like "http://localhost:5017/"
var registryPort = builder.Configuration.GetValue("GRPC_PLUGIN_REGISTRY_PORT", 5017);

if (string.IsNullOrEmpty(registryAddress))
{
    registryAddress = $"http://localhost:{registryPort}";
}

var contentRootPath = builder.Environment.ContentRootPath = AppContext.BaseDirectory;
if (builder.Environment.IsDevelopment())
{
    contentRootPath = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "../../../../.."));
}

// VSPC 9.4 serves the registry over TLS with its own certificate and expects the plugin to present the certificate
// it supplies (VspcPluginCertificates); earlier versions use plain HTTP, where the handler changes nothing.
builder.Services
    .AddGrpcClient<PluginRegistry.PluginRegistryClient>(options => options.Address = new Uri(registryAddress))
    .ConfigurePrimaryHttpMessageHandler(() => VspcHttpHandlerFactory.Create(trustedCertificateHash: null, presentClientCertificate: true));

builder.Services
    .AddStartupRegistration(builder.Environment)
    .AddManifest(builder.Configuration, contentRootPath);

// The manifest is immutable for the process lifetime; share one instance with long-lived VSPC clients.
builder.Services.AddSingleton<PluginManifestService>();

builder.Services.Configure<ReportBuilderOptions>(builder.Configuration.GetSection(ReportBuilderOptions.SectionName));
var dataDirectory = builder.Configuration.GetSection(ReportBuilderOptions.SectionName).Get<ReportBuilderOptions>()?.ResolveDataDirectory()
    ?? new ReportBuilderOptions().ResolveDataDirectory();

// Before anything writes to them: reports, SMTP password keys and logs are for SYSTEM and administrators only.
var folderNotes = DataFolderSecurity.Restrict(new[] { ReportBuilderOptions.DefaultRootDirectory, dataDirectory, DownloadLogsHandler.ApplicationLogDirectory });
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddMemoryCache();

builder.Services.AddSingleton<VspcUsersAccess>();
builder.Services.AddSingleton<VspcRestClient>();
builder.Services.AddSingleton<MetricCatalog>();
builder.Services.AddSingleton<ReportStore>();
builder.Services.AddSingleton<ReportRunQueue>();
builder.Services.AddSingleton<ReportGenerator>();
builder.Services.AddSingleton<EmailSettingsStore>();
builder.Services.AddSingleton<ReportBuilder.Service.Templates.TemplateStore>();
builder.Services.AddSingleton<ReportBuilder.Service.Templates.BuiltInTemplates>();
builder.Services.AddSingleton<ReportBuilder.Service.Settings.PluginSettingsStore>();
builder.Services.AddSingleton<EmailSender>();
builder.Services.AddSingleton<ReportMailer>();

// Encrypts the SMTP password at rest. Keys live in the data directory; on Windows they are protected with machine DPAPI.
var dataProtection = builder.Services.AddDataProtection()
    // Unchanged since before the project was renamed: a new name would make stored SMTP passwords unreadable.
    .SetApplicationName("VeeamReportBuilder")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "keys")));
if (OperatingSystem.IsWindows())
{
    dataProtection.ProtectKeysWithDpapi(protectToLocalMachine: true);
}
builder.Services.AddSingleton<LocalCallerVerifier>();
builder.Services.AddScoped<PortalAdministratorFilter>();
builder.Services.AddHostedService<ReportSchedulerService>();
builder.Services.AddHostedService<ReportGenerationWorker>();

builder.Services.AddLogging(loggingBuilder =>
{
    // The file name is re-evaluated per log entry, so logs roll over daily; each file is also capped in size.
    loggingBuilder.AddFile(Path.Combine(DownloadLogsHandler.ApplicationLogDirectory, "app_{0:yyyy}-{0:MM}-{0:dd}.log"), fileLoggerOptions =>
    {
        fileLoggerOptions.FormatLogFileName = fileName => string.Format(fileName, DateTime.UtcNow);
        fileLoggerOptions.FileSizeLimitBytes = 20 * 1024 * 1024;
        fileLoggerOptions.MaxRollingFiles = 5;
    });
});

var app = builder.Build();

// What VSPC passed for connecting back to it, so a failed registration can be diagnosed from the log alone.
app.Logger.LogInformation("Plugin registry address: {Address}", registryAddress);
foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>()
             .Where(n => n.StartsWith("VSPC_", StringComparison.OrdinalIgnoreCase) || n.StartsWith("GRPC_", StringComparison.OrdinalIgnoreCase))
             .OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
{
    var sensitive = name.Contains("KEY", StringComparison.OrdinalIgnoreCase) || name.Contains("SECRET", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("PASSWORD", StringComparison.OrdinalIgnoreCase) || name.Contains("TOKEN", StringComparison.OrdinalIgnoreCase);
    app.Logger.LogInformation("Environment {Name} = {Value}", name, sensitive ? "(set, not logged)" : Environment.GetEnvironmentVariable(name));
}
VspcHttpHandlerFactory.Diagnostics = message => app.Logger.LogInformation("VSPC TLS: {Message}", message);
foreach (var note in VspcPluginCertificates.Current.Notes)
{
    app.Logger.LogInformation("VSPC certificates: {Note}", note);
}

foreach (var note in folderNotes)
{
    app.Logger.LogInformation("Data folders: {Note}", note);
}

var securityOptions = app.Services.GetRequiredService<IOptions<ReportBuilderOptions>>().Value;
if (securityOptions.AllowedRemoteAddresses.Length > 0)
{
    app.Logger.LogWarning(
        "ReportBuilder:AllowedRemoteAddresses lets {Addresses} call the API over unencrypted HTTP. The VSPC user header crosses the network in clear text and can be read or forged there. Use it only on a trusted, isolated network.",
        string.Join(", ", securityOptions.AllowedRemoteAddresses));
}
if (!securityOptions.RequirePrivilegedLocalCaller)
{
    app.Logger.LogWarning("ReportBuilder:RequirePrivilegedLocalCaller is off: any program on this server can act as a VSPC user by sending the X-User-Uid header.");
}

// Validate the metric catalog at startup rather than on first request.
app.Services.GetRequiredService<MetricCatalog>();

// The service listens on all interfaces (as the VSPC template does), so API calls are only accepted from this host.
app.UseMiddleware<SameHostApiMiddleware>();

// Endpoints called by VSPC itself (not exposed through the UI proxy).
// The docs describe an empty body, but the VSPC template and working sample plugins return "OK"/"READY"; keep that.
app.MapGet("/api/v1/healthcheck", () => "OK");
app.MapGet("/api/v1/readiness", () => "READY");
app.MapGet("/api/v1/logs", DownloadLogsHandler.InvokeAsync);
app.MapDelete("/api/v1/localdata", PurgeLocalDataHandler.InvokeAsync);

// Plugin API used by the Report Builder UI (Portal Administrators only).
app.MapReportBuilderApi();

// Serve Plugin's files from "content" folder at root "/content/"; these files are declared in the manifest and requested by VSPC.
app.UseStaticFiles(new StaticFileOptions
{
    RequestPath = "/content",
    FileProvider = new PhysicalFileProvider(Path.Combine(contentRootPath, "content")),
    ContentTypeProvider = new StaticFileExtensionContentTypeProvider(),
});

var uiContentPath = Path.Combine(contentRootPath, "content", "any", "any", "ui-content");
Directory.CreateDirectory(uiContentPath);
var uiStaticFileOptions = new StaticFileOptions
{
    RequestPath = "",
    FileProvider = new PhysicalFileProvider(uiContentPath),
    ContentTypeProvider = new StaticFileExtensionContentTypeProvider(),
};
app.UseStaticFiles(uiStaticFileOptions);

// Redirect all unknown non-API requests to /index.html.
app.MapWhen(context => !context.Request.Path.StartsWithSegments("/api"), spaApp =>
    spaApp.UseSpa(spa =>
    {
        spa.Options.DefaultPage = "/index.html";
        spa.Options.DefaultPageStaticFileOptions = uiStaticFileOptions;
    }));

app.Run();
