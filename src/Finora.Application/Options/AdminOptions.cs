namespace Finora.Application.Options;

/// <summary>
/// Acesso ao /admin. Só vem da configuração do servidor (env do Render: <c>Admin__Email</c>, …), nunca da BD nem do
/// cliente: não há forma de alguém se tornar administrador pela app. Se faltar alguma coisa, o /admin fica fechado.
/// </summary>
public class AdminOptions
{
    public const string SectionName = "Admin";

    /// <summary>Email da única conta com acesso.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>
    /// Pedir o código da app de autenticação além da palavra-passe. Ligado por defeito: só se desliga de propósito
    /// (<c>false</c>), nunca por esquecimento do segredo.
    /// </summary>
    public bool RequireCode { get; set; } = true;

    /// <summary>Segredo (base32, mínimo 128 bits) da app de autenticação que gera os códigos de 6 dígitos.</summary>
    public string TotpSecret { get; set; } = string.Empty;

    /// <summary>Para onde vão os avisos de pedidos novos. Vazio = <see cref="Email"/>.</summary>
    public string FeedbackEmail { get; set; } = string.Empty;

    /// <summary>Limites do plano do Supabase (Free: 500 MB de base de dados, 1 GB de ficheiros). Mudar se o plano mudar.</summary>
    public int DatabaseLimitMb { get; set; } = 500;
    public int FilesLimitMb { get; set; } = 1024;

    public string NotifyEmail => string.IsNullOrWhiteSpace(FeedbackEmail) ? Email.Trim() : FeedbackEmail.Trim();
}
