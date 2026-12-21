// Copyright © Veeam Software Group GmbH.

using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ReportBuilder.Service.Handlers;

public class DownloadLogsHandler
{
    public static readonly string ApplicationLogDirectory = Path.Combine(ReportBuilderOptions.DefaultRootDirectory, "Logs");

    public static async Task InvokeAsync(HttpContext context)
    {
        context.Response.StatusCode = 200;
        context.Response.ContentType = "application/zip";
        // VSPC requires the file name in Content-Disposition.
        context.Response.Headers.ContentDisposition = $"attachment; filename=\"ReportBuilder_logs_{DateTime.UtcNow:yyyyMMdd_HHmmss}.zip\"";

        // ZipArchive performs synchronous writes on dispose, so buffer before copying to the response.
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (Directory.Exists(ApplicationLogDirectory))
            {
                var logger = context.RequestServices.GetRequiredService<ILogger<DownloadLogsHandler>>();
                var notBeforeDate = DateTime.UtcNow - TimeSpan.FromDays(30);
                foreach (var filePath in Directory.GetFiles(ApplicationLogDirectory, "*.log"))
                {
                    if (File.GetLastWriteTimeUtc(filePath) < notBeforeDate)
                    {
                        continue;
                    }

                    try
                    {
                        await using var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true);
                        var fileEntry = archive.CreateEntry(Path.GetFileName(filePath));
                        await using var entryStream = fileEntry.Open();
                        await fileStream.CopyToAsync(entryStream);
                    }
                    catch (Exception readError)
                    {
                        logger.LogWarning(readError, "Failed to read log file {FileName} due to an IO error.", filePath);
                    }
                }
            }
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(context.Response.Body);
    }
}
