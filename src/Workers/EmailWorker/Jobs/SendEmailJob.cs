using EmailWorker.Services;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Text.Json;

namespace EmailWorker.Jobs;

/// <summary>
/// Generic email sending job that supports SMTP with configurable providers.
/// Supports HTML/text emails, attachments, CC/BCC, and multiple SMTP configurations.
/// </summary>
public class SendEmailJob(IEmailSender emailSender) : IAsyncJobWithResult<EmailJobData, string>
{
    private readonly IEmailSender _emailSender = emailSender;

    public async Task<string> ExecuteAsync(IJobContext context)
    {
        // 1. Get typed job data
        var jobData = context.GetData<EmailJobData>() ?? throw new PermanentJobException("EmailJobData is required but was null");

        // 2. Validate required fields
        if (jobData.To == null || jobData.To.Count == 0)
            throw new PermanentJobException("At least one recipient email address is required (To)");

        if (string.IsNullOrWhiteSpace(jobData.Subject))
            throw new PermanentJobException("Email subject is required");

        if (string.IsNullOrWhiteSpace(jobData.Body))
            throw new PermanentJobException("Email body is required");

        // 3. Validate configuration exists
        if (!string.IsNullOrEmpty(jobData.ConfigName) && !_emailSender.ConfigurationExists(jobData.ConfigName))
        {
            var available = string.Join(", ", _emailSender.GetAvailableConfigNames());
            throw new PermanentJobException($"SMTP configuration '{jobData.ConfigName}' not found. Available: {available}");
        }

        // 4. Attachments given as stored files are downloaded into the message.
        await LoadStoredAttachmentsAsync(context, jobData.Attachments);

        // 5. Log email details
        var logData = new Dictionary<string, object>
        {
            { "ConfigName", jobData.ConfigName ?? "Default" },
            { "To", jobData.To },
            { "Cc", jobData.Cc },
            { "BccCount", jobData.Bcc?.Count ?? 0 },
            { "Subject", jobData.Subject },
            { "IsHtml", jobData.IsHtml },
            { "AttachmentCount", jobData.Attachments?.Count ?? 0 }
        };

        context.LogInformation($"📧 Sending email via '{jobData.ConfigName ?? "Default"}' configuration", logData);

        // 6. Send the email
        var result = await _emailSender.SendEmailAsync(jobData.ConfigName, jobData, context.CancellationToken);

        // 7. Handle result
        if (!result.Success)
        {
            // Check if it's a transient error (retry) or permanent error (no retry)
            if (IsTransientError(result.ErrorMessage))
            {
                context.LogWarning($"Transient email error (will retry): {result.ErrorMessage}");
                throw new InvalidOperationException(result.ErrorMessage, result.Exception); // Will trigger retry
            }
            else
            {
                context.LogError($"Permanent email error: {result.ErrorMessage}");
                throw new PermanentJobException(result.ErrorMessage, result.Exception); // No retry
            }
        }

        context.LogInformation($"✅ Email sent successfully!");

        // 7. Return result JSON
        return JsonSerializer.Serialize(new
        {
            Success = true,
            result.MessageId,
            result.RecipientCount,
            result.DurationMs,
            jobData.To,
            jobData.Subject
        });
    }

    /// <summary>
    /// Determines if an error is transient (should be retried) or permanent.
    /// </summary>
    private static bool IsTransientError(string errorMessage)
    {
        if (string.IsNullOrEmpty(errorMessage))
            return false;

        var message = errorMessage.ToLowerInvariant();

        // Transient errors - worth retrying
        return message.Contains("timeout") ||
               message.Contains("connection") ||
               message.Contains("network") ||
               message.Contains("temporarily") ||
               message.Contains("try again") ||
               message.Contains("service unavailable") ||
               message.Contains("too many connections") ||
               message.Contains("rate limit");
    }

    /// <summary>The largest stored file the worker attaches; mail servers refuse larger messages anyway.</summary>
    internal const long MaxStoredAttachmentBytes = 25L * 1024 * 1024;

    /// <summary>
    /// Fills <see cref="EmailAttachment.ContentBase64"/> of every attachment given as a stored file, and checks that
    /// every attachment has content and a name.
    /// </summary>
    internal static async Task LoadStoredAttachmentsAsync(IJobContext context, List<EmailAttachment> attachments)
    {
        if (attachments is null)
            return;

        foreach (var attachment in attachments)
        {
            var reference = attachment.File?.Trim();

            if (string.IsNullOrEmpty(reference))
            {
                if (string.IsNullOrWhiteSpace(attachment.ContentBase64))
                    throw new PermanentJobException($"Attachment '{attachment.FileName}' has no content: give ContentBase64 or File.");

                if (string.IsNullOrWhiteSpace(attachment.FileName))
                    throw new PermanentJobException("Every attachment needs a FileName.");

                continue;
            }

            if (!MilvaionFileRef.TryParse(reference, out var parsed))
                throw new PermanentJobException($"Attachment file '{reference}' is not a file ref (milvaion://...). An expression such as {{{{ steps.export.result.ref }}}} gives one.");

            if (!context.Files.IsAvailable)
                throw new PermanentJobException("This worker cannot read stored files: set Worker:Files (or the HTTP gateway settings) to attach them.");

            await using var source = await context.Files.DownloadAsync(reference, context.CancellationToken);
            using var buffer = new MemoryStream();

            var chunk = new byte[81920];
            int read;

            while ((read = await source.ReadAsync(chunk, context.CancellationToken)) > 0)
            {
                if (buffer.Length + read > MaxStoredAttachmentBytes)
                    throw new PermanentJobException($"Attachment '{parsed.Name}' is larger than {MaxStoredAttachmentBytes / 1024 / 1024} MB.");

                buffer.Write(chunk, 0, read);
            }

            attachment.ContentBase64 = Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);

            if (string.IsNullOrWhiteSpace(attachment.FileName))
                attachment.FileName = parsed.Name;

            context.LogInformation($"📎 Attached stored file '{attachment.FileName}' ({buffer.Length} bytes)");
        }
    }
}
