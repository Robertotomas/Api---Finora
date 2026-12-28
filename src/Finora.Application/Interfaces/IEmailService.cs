namespace Finora.Application.Interfaces;

/// <summary>Emails transacionais. <c>language</c> = idioma de quem recebe ("pt"/"en").</summary>
public interface IEmailService
{
    Task SendCoupleInviteLinkAsync(string toEmail, string inviterDisplayName, string registerUrl, string language, CancellationToken cancellationToken = default);
    Task SendCoupleInviteOtpAsync(string toEmail, string inviterDisplayName, string otpCode, string enterCodeUrl, string language, CancellationToken cancellationToken = default);
    Task SendPasswordResetLinkAsync(string toEmail, string resetUrl, string language, CancellationToken cancellationToken = default);
    Task SendEmailConfirmationLinkAsync(string toEmail, string confirmationUrl, string language, CancellationToken cancellationToken = default);
    Task SendSubscriptionConfirmationAsync(string toEmail, string planName, string manageUrl, string language, CancellationToken cancellationToken = default);
    Task SendWithdrawalConfirmationAsync(string toEmail, string planName, decimal amount, string currency, string language, CancellationToken cancellationToken = default);
}
