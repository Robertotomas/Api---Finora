using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Finora.Application.Interfaces;
using Finora.Application.Options;
using Microsoft.Extensions.Options;
using static Finora.Domain.Localization.Texts;

namespace Finora.Infrastructure.Services;

public class PostmarkEmailService : IEmailService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _httpClient;
    private readonly PostmarkOptions _options;
    private readonly EmailDeliveryLog _log;

    public PostmarkEmailService(HttpClient httpClient, IOptions<PostmarkOptions> options, EmailDeliveryLog log)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _log = log;
    }

    public Task SendCoupleInviteLinkAsync(string toEmail, string inviterDisplayName, string registerUrl, string language, CancellationToken cancellationToken = default)
    {
        using var _ = Use(language);
        var name = WebUtility.HtmlEncode(inviterDisplayName);
        var body =
            EmailTemplate.Paragraph(T("Olá,")) +
            EmailTemplate.Paragraph(T("<strong>{0}</strong> convidou-o para partilhar o agregado no FinoraFlow. Faça a gestão das finanças do casal num só lugar.", name)) +
            EmailTemplate.Button(T("Aceitar convite"), registerUrl) +
            EmailTemplate.Muted(T("Se não esperava este email, pode ignorá-lo com segurança."));
        var html = EmailTemplate.Render(T("{0} convidou-o para o agregado no FinoraFlow.", inviterDisplayName), T("Convite para o seu agregado"), body);
        var text = $"{T("Olá,")}\n\n{T("{0} convidou-o para partilhar o agregado no FinoraFlow.", inviterDisplayName)}\n\n{T("Aceitar convite")}: {registerUrl}\n";
        return SendAsync(toEmail, T("Convite FinoraFlow — Junte-se ao seu agregado"), html, text, cancellationToken);
    }

    public Task SendCoupleInviteOtpAsync(string toEmail, string inviterDisplayName, string otpCode, string enterCodeUrl, string language, CancellationToken cancellationToken = default)
    {
        using var _ = Use(language);
        var name = WebUtility.HtmlEncode(inviterDisplayName);
        var body =
            EmailTemplate.Paragraph(T("Olá,")) +
            EmailTemplate.Paragraph(T("<strong>{0}</strong> convidou-o para partilhar o agregado no FinoraFlow. Use o código abaixo para confirmar.", name)) +
            EmailTemplate.CodeBox(otpCode) +
            EmailTemplate.Button(T("Introduzir código"), enterCodeUrl) +
            EmailTemplate.Muted(T("O código expira em 15 minutos. Se não iniciou este convite, pode ignorar este email."));
        var html = EmailTemplate.Render(T("O seu código de convite FinoraFlow."), T("O seu código de convite"), body);
        var text = $"{T("Olá,")}\n\n{T("{0} convidou-o para partilhar o agregado no FinoraFlow.", inviterDisplayName)}\n\n{T("Código: {0}", otpCode)}\n{T("Introduzir código")}: {enterCodeUrl}\n\n{T("Expira em 15 minutos.")}\n";
        return SendAsync(toEmail, T("Código FinoraFlow — Convite para agregado"), html, text, cancellationToken);
    }

    public Task SendPasswordResetLinkAsync(string toEmail, string resetUrl, string language, CancellationToken cancellationToken = default)
    {
        using var _ = Use(language);
        var note = T("Este link expira em 1 hora. Se não pediu esta alteração, ignore este email — a sua palavra-passe não será alterada.");
        var body =
            EmailTemplate.Paragraph(T("Olá,")) +
            EmailTemplate.Paragraph(T("Recebemos um pedido para redefinir a palavra-passe da sua conta FinoraFlow. Clique no botão para escolher uma nova.")) +
            EmailTemplate.Button(T("Redefinir palavra-passe"), resetUrl) +
            EmailTemplate.Muted(note);
        var html = EmailTemplate.Render(T("Redefina a palavra-passe da sua conta FinoraFlow."), T("Redefinir a palavra-passe"), body);
        var text = $"{T("Olá,")}\n\n{T("Recebemos um pedido para redefinir a palavra-passe da sua conta FinoraFlow.")}\n\n{T("Redefinir palavra-passe")}: {resetUrl}\n\n{note}\n";
        return SendAsync(toEmail, T("FinoraFlow — Redefinir a sua palavra-passe"), html, text, cancellationToken);
    }

    public Task SendEmailConfirmationLinkAsync(string toEmail, string confirmationUrl, string language, CancellationToken cancellationToken = default)
    {
        using var _ = Use(language);
        var intro = T("Bem-vindo ao FinoraFlow! Falta só um passo: confirme o seu email para ativar a conta.");
        var note = T("Este link expira em 24 horas. Se não criou esta conta, pode ignorar este email.");
        var body =
            EmailTemplate.Paragraph(T("Olá,")) +
            EmailTemplate.Paragraph(intro) +
            EmailTemplate.Button(T("Confirmar email"), confirmationUrl) +
            EmailTemplate.Muted(note);
        var html = EmailTemplate.Render(T("Confirme o seu email para ativar a conta FinoraFlow."), T("Confirme o seu email"), body);
        var text = $"{T("Olá,")}\n\n{intro}\n\n{T("Confirmar email")}: {confirmationUrl}\n\n{note}\n";
        return SendAsync(toEmail, T("FinoraFlow — Confirme o seu email"), html, text, cancellationToken);
    }

    public Task SendSubscriptionConfirmationAsync(string toEmail, string planName, string manageUrl, string language, CancellationToken cancellationToken = default)
    {
        using var _ = Use(language);
        var withdrawal = T("Tem 14 dias para desistir e receber de volta tudo o que pagou, na página da subscrição.");
        var active = T("A sua subscrição {0} no FinoraFlow está ativa.", planName);
        var note = T("Pode gerir ou cancelar a subscrição a qualquer momento na página de subscrição. Ao cancelar, mantém o acesso até ao fim do período já pago.");
        var body =
            EmailTemplate.Paragraph(T("Olá,")) +
            EmailTemplate.Paragraph(T("A sua subscrição <strong>{0}</strong> está ativa. Obrigado por escolher o FinoraFlow — já tem acesso a tudo o que o plano inclui.", WebUtility.HtmlEncode(planName))) +
            EmailTemplate.Paragraph(withdrawal) +
            EmailTemplate.Button(T("Ver a minha subscrição"), manageUrl) +
            EmailTemplate.Muted(note);
        var html = EmailTemplate.Render(active, T("Subscrição ativada"), body);
        var text = $"{T("Olá,")}\n\n{active}\n\n{withdrawal}\n\n{T("Ver a minha subscrição")}: {manageUrl}\n\n{note}\n";
        return SendAsync(toEmail, T("FinoraFlow — Subscrição {0} ativada", planName), html, text, cancellationToken);
    }

    public Task SendWithdrawalConfirmationAsync(string toEmail, string planName, decimal amount, string currency, string language, CancellationToken cancellationToken = default)
    {
        using var _ = Use(language);
        var done = T("Recebemos a sua desistência da subscrição {0} em {1}. O plano terminou e já não será cobrado.", planName, DateTime.UtcNow.ToString("dd/MM/yyyy"));
        var refund = T("Vamos devolver {0} para o meio de pagamento que usou. O dinheiro costuma chegar em 5 a 10 dias úteis.", MonthlyReportGenerationService.Money(amount, currency));
        var note = T("Os seus dados continuam na conta, no plano Free. Guarde este email como comprovativo.");
        var body = EmailTemplate.Paragraph(T("Olá,")) + EmailTemplate.Paragraph(WebUtility.HtmlEncode(done)) + EmailTemplate.Paragraph(WebUtility.HtmlEncode(refund)) + EmailTemplate.Muted(note);
        var html = EmailTemplate.Render(refund, T("Desistência confirmada"), body);
        return SendAsync(toEmail, T("FinoraFlow — Desistência da subscrição confirmada"), html, $"{T("Olá,")}\n\n{done}\n\n{refund}\n\n{note}\n", cancellationToken);
    }

    // Os dois emails do administrador são só em português: quem os recebe é o dono da app.
    public Task SendFeedbackReceivedAsync(string toEmail, string type, string message, string? page, string? plan, string adminUrl, CancellationToken cancellationToken = default)
    {
        using var _ = Use(Pt);
        var context = $"Página: {page ?? "—"} · Plano: {plan ?? "—"}";
        var body =
            EmailTemplate.Paragraph($"<strong>{WebUtility.HtmlEncode(type)}</strong>") +
            EmailTemplate.Paragraph(Multiline(message)) +
            EmailTemplate.Button("Abrir no backoffice", adminUrl) +
            EmailTemplate.Muted(WebUtility.HtmlEncode(context));
        var html = EmailTemplate.Render(type, "Novo pedido de um utilizador", body);
        return SendAsync(toEmail, $"FinoraFlow — Novo pedido: {type}", html, $"{type}\n\n{message}\n\n{context}\n{adminUrl}\n", cancellationToken);
    }

    public Task SendAdminLockedAsync(string toEmail, string ip, CancellationToken cancellationToken = default)
    {
        using var _ = Use(Pt);
        var text = $"Alguém com sessão iniciada na sua conta falhou várias vezes o código do backoffice, a partir do IP {ip}. O acesso ficou bloqueado durante 30 minutos.";
        const string advice = "Se não foi você, mude já a sua palavra-passe: isso termina todas as outras sessões.";
        var html = EmailTemplate.Render(text, "Tentativas falhadas no backoffice", EmailTemplate.Paragraph(WebUtility.HtmlEncode(text)) + EmailTemplate.Paragraph(advice));
        return SendAsync(toEmail, "FinoraFlow — Alerta de segurança", html, $"{text}\n\n{advice}\n", cancellationToken);
    }

    public Task SendFeedbackReplyAsync(string toEmail, string message, string reply, string openUrl, string language, CancellationToken cancellationToken = default)
    {
        using var _ = Use(language);
        var note = T("Para nos dizer mais alguma coisa, envie um novo pedido na app.");
        var body =
            EmailTemplate.Paragraph(T("Olá,")) +
            EmailTemplate.Paragraph(Multiline(reply)) +
            EmailTemplate.Button(T("Ver na app"), openUrl) +
            EmailTemplate.Muted($"{T("O seu pedido:")}<br>{Multiline(message)}") +
            EmailTemplate.Muted(note);
        var html = EmailTemplate.Render(T("Respondemos ao seu pedido."), T("Resposta ao seu pedido"), body);
        var text = $"{T("Olá,")}\n\n{reply}\n\n{T("O seu pedido:")}\n{message}\n\n{note}\n{openUrl}\n";
        return SendAsync(toEmail, T("FinoraFlow — Resposta ao seu pedido"), html, text, cancellationToken);
    }

    /// <summary>Texto escrito por uma pessoa: escapado e com as quebras de linha mantidas.</summary>
    private static string Multiline(string text) => WebUtility.HtmlEncode(text.ReplaceLineEndings("\n")).Replace("\n", "<br>");

    /// <param name="caller">Preenchido pelo compilador; "SendPasswordResetLinkAsync" fica registado como "PasswordResetLink".</param>
    private async Task SendAsync(string to, string subject, string htmlBody, string textBody, CancellationToken cancellationToken, [CallerMemberName] string caller = "")
    {
        var kind = caller.Replace("Send", "").Replace("Async", "");
        try
        {
            await PostAsync(to, subject, htmlBody, textBody, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Com nova tentativa a caminho ainda não é uma falha: regista-se só o resultado final.
            if (!BackgroundTaskQueue.WillRetry) await _log.RecordAsync(kind, ex.Message);
            throw;
        }
        await _log.RecordAsync(kind, null);
    }

    private async Task PostAsync(string to, string subject, string htmlBody, string textBody, CancellationToken cancellationToken)
    {
        var token = _options.ServerToken?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(token))
        {
            throw new InvalidOperationException(
                "Postmark:ServerToken não está configurado. Define Postmark__ServerToken (user secrets ou variável de ambiente) com o Server API token do Postmark.");
        }

        var fromEmail = _options.FromEmail?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(fromEmail))
            throw new InvalidOperationException("Postmark:FromEmail não está configurado.");

        var fromName = string.IsNullOrWhiteSpace(_options.FromName) ? "FinoraFlow" : _options.FromName.Trim();
        var from = $"{fromName} <{fromEmail}>";

        var payload = new PostmarkEmailRequest
        {
            From = from,
            To = to.Trim(),
            Subject = subject,
            HtmlBody = htmlBody,
            TextBody = textBody,
            MessageStream = string.IsNullOrWhiteSpace(_options.MessageStream) ? "outbound" : _options.MessageStream.Trim()
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        using var request = new HttpRequestMessage(HttpMethod.Post, "email");
        request.Headers.TryAddWithoutValidation("X-Postmark-Server-Token", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        var response = await _httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Postmark send failed: {(int)response.StatusCode} {body}");
        }

        using (var doc = JsonDocument.Parse(body))
        {
            var root = doc.RootElement;
            if (root.TryGetProperty("ErrorCode", out var ec) && ec.ValueKind == JsonValueKind.Number && ec.GetInt32() != 0)
            {
                var msg = root.TryGetProperty("Message", out var m) ? m.GetString() : body;
                throw new InvalidOperationException($"Postmark send failed: {msg}");
            }
        }
    }

    private sealed class PostmarkEmailRequest
    {
        [JsonPropertyName("From")]
        public string From { get; set; } = string.Empty;

        [JsonPropertyName("To")]
        public string To { get; set; } = string.Empty;

        [JsonPropertyName("Subject")]
        public string Subject { get; set; } = string.Empty;

        [JsonPropertyName("HtmlBody")]
        public string HtmlBody { get; set; } = string.Empty;

        [JsonPropertyName("TextBody")]
        public string TextBody { get; set; } = string.Empty;

        [JsonPropertyName("MessageStream")]
        public string MessageStream { get; set; } = "outbound";
    }
}
