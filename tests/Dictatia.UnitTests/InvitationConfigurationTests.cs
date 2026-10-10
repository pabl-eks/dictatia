using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.Extensions.Options;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class InvitationConfigurationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public void Invitation_lifetime_rejects_values_outside_the_documented_range(int lifetimeDays)
    {
        var options = new InvitationOptions { LifetimeDays = lifetimeDays };

        Assert.False(Validator.TryValidateObject(options, new ValidationContext(options), new List<ValidationResult>(), validateAllProperties: true));
    }

    [Theory]
    [InlineData(0, 5, 60)]
    [InlineData(15, 0, 60)]
    [InlineData(15, 5, 0)]
    public void Email_verification_options_reject_values_outside_the_documented_ranges(int lifetimeMinutes, int maxAttempts, int intervalSeconds)
    {
        var options = new EmailVerificationOptions
        {
            CodeLifetimeMinutes = lifetimeMinutes,
            MaxAttempts = maxAttempts,
            MinimumRequestIntervalSeconds = intervalSeconds
        };

        Assert.False(Validator.TryValidateObject(options, new ValidationContext(options), new List<ValidationResult>(), validateAllProperties: true));
    }

    [Fact]
    public void Password_recovery_options_use_the_approved_defaults()
    {
        var options = new PasswordRecoveryOptions();

        Assert.Equal(15, options.CodeLifetimeMinutes);
        Assert.Equal(5, options.MaxAttempts);
        Assert.Equal(60, options.MinimumRequestIntervalSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(61)]
    public void Password_recovery_code_lifetime_rejects_values_outside_the_documented_range(int lifetimeMinutes)
    {
        var options = new PasswordRecoveryOptions { CodeLifetimeMinutes = lifetimeMinutes };

        Assert.False(Validator.TryValidateObject(options, new ValidationContext(options), new List<ValidationResult>(), validateAllProperties: true));
    }

    [Fact]
    public async Task MailKit_sender_fails_closed_when_smtp_is_disabled()
    {
        var sender = new MailKitEmailSender(
            Options.Create(new SmtpOptions { Enabled = false }),
            Options.Create(new EmailOptions { FromAddress = "noreply@example.test" }));

        var exception = await Assert.ThrowsAsync<EmailDeliveryException>(() => sender.SendAsync(
            new EmailMessage("member@example.test", "Subject", "Text", "<p>HTML</p>"),
            CancellationToken.None));

        Assert.Equal("smtp_not_configured", exception.FailureCode);
    }

    [Fact]
    public async Task MailKit_sender_composes_a_multipart_message_through_a_local_smtp_server()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var messageData = new StringBuilder();
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            await using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 localhost");
            while (await reader.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase) || line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("250 localhost");
                }
                else if (line.StartsWith("MAIL FROM:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("250 OK");
                }
                else if (line.Equals("DATA", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                    while (await reader.ReadLineAsync() is { } dataLine && dataLine != ".")
                    {
                        messageData.AppendLine(dataLine);
                    }

                    await writer.WriteLineAsync("250 OK");
                }
                else if (line.Equals("QUIT", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("221 Bye");
                    break;
                }
                else
                {
                    await writer.WriteLineAsync("250 OK");
                }
            }
        });

        var sender = new MailKitEmailSender(
            Options.Create(new SmtpOptions { Enabled = true, Host = "127.0.0.1", Port = port, SecurityMode = "None" }),
            Options.Create(new EmailOptions { FromAddress = "noreply@example.test", FromName = "Dictatia" }));

        await sender.SendAsync(new EmailMessage("member@example.test", "Dictatia verification code", "Use verification code 123456", "<p>Use verification code <strong>123456</strong></p>"), CancellationToken.None);
        await serverTask;

        Assert.Contains("multipart/alternative", messageData.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("123456", messageData.ToString(), StringComparison.Ordinal);
        Assert.Contains("member@example.test", messageData.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
