// Copyright © Veeam Software Group GmbH.

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ReportBuilder.Service.Reports;

namespace ReportBuilder.Service.Handlers;

public class PurgeLocalDataHandler
{
    public static async Task InvokeAsync(HttpContext context)
    {
        var logger = context.RequestServices.GetRequiredService<ILogger<PurgeLocalDataHandler>>();

        await context.RequestServices.GetRequiredService<ReportStore>().PurgeAsync(context.RequestAborted);
        context.RequestServices.GetRequiredService<ReportBuilder.Service.Email.EmailSettingsStore>().Purge();
        context.RequestServices.GetRequiredService<ReportBuilder.Service.Settings.PluginSettingsStore>().Purge();
        context.RequestServices.GetRequiredService<ReportBuilder.Service.Templates.TemplateStore>().Purge();

        if (Directory.Exists(DownloadLogsHandler.ApplicationLogDirectory))
        {
            foreach (var filePath in Directory.GetFiles(DownloadLogsHandler.ApplicationLogDirectory))
            {
                try
                {
                    File.Delete(filePath);
                }
                catch (Exception deleteError)
                {
                    logger.LogWarning(deleteError, "Failed to delete file {FileName} during local data purge.", filePath);
                }
            }
        }

        context.Response.StatusCode = 200;
    }
}
