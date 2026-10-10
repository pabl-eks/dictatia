using MailKit.Security;
using MimeKit;
using Dictatia.Api.Identity.Application;
using Microsoft.Extensions.Options;

namespace Dictatia.Api.Identity.Infrastructure;

public sealed class MailKitEmailSender(
    IOptions<SmtpOptions> smtpOptions,
    IOptions<EmailOptions> emailOptions) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        var smtp = smtpOptions.Value;
        if (!smtp.Enabled)
        {
            throw new EmailDeliveryException("smtp_not_configured");
        }

        var email = emailOptions.Value;
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(email.FromName, email.FromAddress));
        mime.To.Add(MailboxAddress.Parse(message.Recipient));
        mime.Subject = message.Subject;
        mime.Body = new BodyBuilder
        {
            TextBody = message.TextBody,
            HtmlBody = message.HtmlBody
        }.ToMessageBody();

        using var client = new MailKit.Net.Smtp.SmtpClient();
        try
        {
            var socketOption = smtp.SecurityMode.ToUpperInvariant() switch
            {
                "SSLONCONNECT" => SecureSocketOptions.SslOnConnect,
                "NONE" => SecureSocketOptions.None,
                _ => SecureSocketOptions.StartTls
            };

            await client.ConnectAsync(smtp.Host, smtp.Port, socketOption, cancellationToken);
            if (!string.IsNullOrWhiteSpace(smtp.Username))
            {
                await client.AuthenticateAsync(smtp.Username, smtp.Password, cancellationToken);
            }

            await client.SendAsync(mime, cancellationToken);
            await client.DisconnectAsync(true, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new EmailDeliveryException("smtp_delivery_failed", exception);
        }
    }
}
