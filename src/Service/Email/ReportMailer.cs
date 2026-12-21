using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using ReportBuilder.Service.Reports;

namespace ReportBuilder.Service.Email;

/// <summary>Emails a generated report file to the report's recipients and records the result on the run.</summary>
public sealed class ReportMailer
{
    public const string DefaultSubject = "%report% - %date%";

    private readonly EmailSender _sender;
    private readonly ReportStore _store;
    private readonly ReportBuilderOptions _options;

    public ReportMailer(EmailSender sender, ReportStore store, IOptions<ReportBuilderOptions> options)
    {
        _sender = sender;
        _store = store;
        _options = options.Value;
    }

    /// <summary>
    /// Sends the run's file to <paramref name="recipients"/> (the report's recipients when null) and saves the outcome to the run.
    /// Throws <see cref="EmailSendException"/> on failure.
    /// </summary>
    public async Task<ReportRun> SendAsync(ReportDefinition report, ReportRun run, CancellationToken ct, IReadOnlyList<string>? recipients = null)
    {
        if (run.FileName == null)
        {
            throw new EmailSendException("This run did not produce a file to send.");
        }
        var path = _store.GetRunFilePath(run);
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new EmailSendException("The generated file no longer exists.");
        }

        recipients ??= report.Email.Recipients;
        var generated = run.StartedUtc.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
        var subject = (report.Email.Subject ?? DefaultSubject)
            .Replace("%report%", report.Name, StringComparison.OrdinalIgnoreCase)
            .Replace("%date%", generated, StringComparison.OrdinalIgnoreCase);

        // Large files are not attached; mail servers commonly reject messages over 20-25 MB.
        var maxBytes = Math.Max(1, _options.MaxEmailAttachmentMegabytes) * 1024L * 1024L;
        var attach = file.Length <= maxBytes;

        var body = new StringBuilder()
            .AppendLine($"Report: {report.Name}")
            .AppendLine($"Generated: {generated}")
            .AppendLine($"Status: {run.Status}")
            .AppendLine(attach
                ? $"The report is attached ({run.FileName})."
                : $"The report is {file.Length / (1024 * 1024)} MB, which is over the {_options.MaxEmailAttachmentMegabytes} MB attachment limit. Download it from Report Builder in Veeam Service Provider Console.")
            .AppendLine();
        if (run.Messages.Count > 0)
        {
            body.AppendLine("Messages:");
            foreach (var message in run.Messages.Take(20))
            {
                body.AppendLine($"- {message}");
            }
            if (run.Messages.Count > 20)
            {
                body.AppendLine($"- ... and {run.Messages.Count - 20} more (see Generation History).");
            }
            body.AppendLine();
        }
        body.AppendLine("Sent by Report Builder for Veeam Service Provider Console.");

        var attachment = attach
            ? new EmailAttachment(path, run.FileName, run.Format == ReportFormat.Csv ? "text/csv" : "application/json")
            : null;
        await _sender.SendAsync(recipients, subject, body.ToString(), attachment, ct);

        run.EmailedUtc = DateTime.UtcNow;
        run.EmailedTo = recipients.ToList();
        await _store.SaveRunAsync(run, CancellationToken.None);
        return run;
    }
}
