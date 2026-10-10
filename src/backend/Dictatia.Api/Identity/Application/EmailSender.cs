namespace Dictatia.Api.Identity.Application;

public sealed record EmailMessage(string Recipient, string Subject, string TextBody, string HtmlBody);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

public sealed class EmailDeliveryException(string failureCode, Exception? innerException = null) : Exception(failureCode, innerException)
{
    public string FailureCode { get; } = failureCode;
}
