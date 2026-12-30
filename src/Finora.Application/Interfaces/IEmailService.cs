namespace Finora.Application.Interfaces;

/// <summary>Emails transacionais. <c>language</c> = idioma de quem recebe ("pt"/"en").</summary>
public interface IEmailService
{
    Task SendCoupleInviteLinkAsync(string toEmail, string inviterDisplayName, string registerUrl, string language, CancellationToken cancellationToken = default);
    Task SendCoupleInviteOtpAsync(string toEmail, string inviterDisplayName, string otpCode, string enterCodeUrl, string language, CancellationToken cancellationToken = default);
    Task SendPasswordResetLinkAsync(string toEmail, string resetUrl, string language, CancellationToken cancellationToken = default);
    Task SendEmailConfirmationLinkAsync(string toEmail, string confirmationUrl, string language, CancellationToken cancellationToken = default);
    Task SendSubscriptionConfirmationAsync(string toEmail, string planName, string manageUrl, string language, CancellationToken cancellationToken = default);
    /// <summary>Avisa o administrador de um pedido novo. Sem nome nem email de quem o enviou: isso vê-se no /admin.</summary>
    Task SendFeedbackReceivedAsync(string toEmail, string type, string message, string? page, string? plan, string adminUrl, CancellationToken cancellationToken = default);
    Task SendFeedbackReplyAsync(string toEmail, string message, string reply, string openUrl, string language, CancellationToken cancellationToken = default);
    Task SendAdminLockedAsync(string toEmail, string ip, CancellationToken cancellationToken = default);
    Task SendWithdrawalConfirmationAsync(string toEmail, string planName, decimal amount, string currency, string language, CancellationToken cancellationToken = default);
}
