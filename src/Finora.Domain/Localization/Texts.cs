using System.Text.RegularExpressions;

namespace Finora.Domain.Localization;

/// <summary>
/// Idioma dos textos do servidor. O português é o texto original e a chave (tal como no <c>tr()</c> da app);
/// o inglês está em <see cref="English"/>. Mensagens de erro e notificações são escritas/guardadas em português
/// e traduzidas só à saída (<see cref="Localize"/>), por isso cada membro do casal vê-as no seu idioma.
/// </summary>
public static class Texts
{
    public const string Pt = "pt";
    public const string En = "en";

    private static readonly AsyncLocal<string?> Ambient = new();

    /// <summary>Idioma do pedido (cabeçalho X-Lang) ou do bloco <see cref="Use"/>; português por defeito.</summary>
    public static string Current => Ambient.Value ?? Pt;

    public static string Normalize(string? lang) =>
        string.Equals(lang?.Trim(), En, StringComparison.OrdinalIgnoreCase) ? En : Pt;

    /// <summary>Define o idioma até ao Dispose (emails, relatórios, middleware do pedido).</summary>
    public static IDisposable Use(string? lang)
    {
        var previous = Ambient.Value;
        Ambient.Value = Normalize(lang);
        return new Scope(previous);
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }

    /// <summary>Texto no idioma atual, com <c>{0}</c>, <c>{1}</c>… substituídos.</summary>
    public static string T(string pt, params object?[] args)
    {
        var text = Current == En && English.TryGetValue(pt, out var en) ? en : pt;
        return args.Length == 0 ? text : string.Format(text, args);
    }

    /// <summary>
    /// Traduz uma mensagem portuguesa já composta (ex.: lida da BD): procura o texto exato e depois os modelos
    /// com valores. Sem correspondência devolve o original.
    /// </summary>
    public static string Localize(string message)
    {
        if (Current != En || string.IsNullOrEmpty(message)) return message;
        if (English.TryGetValue(message, out var exact)) return exact;

        foreach (var (pattern, english) in Templates.Value)
        {
            var match = pattern.Match(message);
            if (!match.Success) continue;
            // Os valores também podem ter tradução (nomes dos meses).
            var values = match.Groups.Values.Skip(1).Select(g => (object)English.GetValueOrDefault(g.Value, g.Value)).ToArray();
            return string.Format(english, values);
        }
        return message;
    }

    private static readonly Lazy<(Regex Pattern, string English)[]> Templates = new(() => English!
        .Where(e => e.Key.Contains("{0}"))
        // Do mais específico para o menos, para um modelo curto não apanhar a mensagem de outro.
        .OrderByDescending(e => e.Key.Length)
        .Select(e => (new Regex("^" + Regex.Replace(Regex.Escape(e.Key), @"\\\{\d\}", "(.+?)") + "$", RegexOptions.Singleline), e.Value))
        .ToArray());

    public static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>
    {
        // API
        ["Demasiados pedidos. Tente novamente dentro de 1 minuto."] = "Too many requests. Please try again in 1 minute.",
        ["No plano Free só pode ter 1 conta. Atualize para Pro ou Couple."] = "On the Free plan you can only have 1 account. Upgrade to Pro or Couple.",
        ["No plano Free só pode editar a conta principal. Escolha outra conta como principal ou elimine contas extra."] = "On the Free plan you can only edit the main account. Choose another main account or delete extra accounts.",
        ["Os Bens e valores estão disponíveis nos planos Pro e Couple."] = "Assets are available on the Pro and Couple plans.",
        ["Conta criada. Enviámos um email para confirmar o seu endereço."] = "Account created. We've sent you an email to confirm your address.",
        ["Se existir uma conta com esse email, enviámos um link para redefinir a palavra-passe."] = "If there is an account with that email, we've sent a link to reset the password.",
        ["Palavra-passe alterada com sucesso."] = "Password changed.",
        ["A palavra-passe atual está incorreta."] = "The current password is incorrect.",
        ["A nova palavra-passe tem de ser diferente da atual."] = "The new password must be different from the current one.",
        ["Email confirmado com sucesso. Já pode iniciar sessão."] = "Email confirmed. You can now sign in.",
        ["Se a conta existir e ainda não estiver confirmada, enviámos um novo email de confirmação."] = "If the account exists and isn't confirmed yet, we've sent a new confirmation email.",
        ["Não foi possível cancelar a subscrição no Stripe. Nada foi alterado; tente novamente."] = "We couldn't cancel the subscription at Stripe. Nothing was changed; please try again.",
        ["Os investimentos estão disponíveis nos planos Pro e Couple."] = "Investments are available on the Pro and Couple plans.",
        ["Os dividendos ainda não estão disponíveis. Tente novamente mais tarde."] = "Dividends aren't available yet. Please try again later.",
        ["Posição não encontrada."] = "Position not found.",
        ["Dividendo não encontrado."] = "Dividend not found.",
        ["As definições de investimentos ainda não estão disponíveis. Tente novamente mais tarde."] = "Investment settings aren't available yet. Please try again later.",
        ["A taxa de conversão tem de estar entre 0% e 5%."] = "The conversion fee must be between 0% and 5%.",
        ["Nome e valor alvo são obrigatórios."] = "Name and target amount are required.",
        ["No plano Free não pode adicionar objetivos. Atualize para Pro ou Couple."] = "You can't add goals on the Free plan. Upgrade to Pro or Couple.",
        ["Objetivo não encontrado ou ainda não está completo."] = "Goal not found or not complete yet.",
        ["No plano Free não pode liquidar objetivos. Atualize para Pro ou Couple."] = "You can't settle goals on the Free plan. Upgrade to Pro or Couple.",
        ["Objetivo não encontrado ou não está concluído por liquidar."] = "Goal not found, or it isn't completed and waiting to be settled.",
        ["No plano Free não pode eliminar objetivos. Atualize para Pro ou Couple."] = "You can't delete goals on the Free plan. Upgrade to Pro or Couple.",
        ["As transações recorrentes estão disponíveis nos planos Pro e Couple."] = "Recurring transactions are available on the Pro and Couple plans.",
        ["Tem mais do que uma conta no plano Free. Escolha a conta principal em Contas antes de adicionar recorrentes."] = "You have more than one account on the Free plan. Choose the main account in Accounts before adding recurring items.",
        ["No plano Free só pode usar recorrentes na conta principal."] = "On the Free plan you can only use recurring items in the main account.",
        ["No plano Free só pode adicionar 1 receita por mês."] = "On the Free plan you can only add 1 income entry per month.",
        ["No plano Free só pode adicionar 5 despesas por mês."] = "On the Free plan you can only add 5 expenses per month.",
        ["Tem mais do que uma conta no plano Free. Escolha a conta principal em Contas."] = "You have more than one account on the Free plan. Choose the main account in Accounts.",
        ["No plano Free só pode editar recorrentes na conta principal."] = "On the Free plan you can only edit recurring items in the main account.",
        ["Tem mais do que uma conta no plano Free. Escolha a conta principal em Contas antes de adicionar movimentos."] = "You have more than one account on the Free plan. Choose the main account in Accounts before adding transactions.",
        ["No plano Free só pode usar a conta principal. Altere a conta principal em Contas ou elimine contas extra."] = "On the Free plan you can only use the main account. Change the main account in Accounts or delete extra accounts.",
        ["No plano Free só pode adicionar 1 receita e 5 despesas por mês."] = "On the Free plan you can only add 1 income entry and 5 expenses per month.",
        ["Tem mais do que uma conta no plano Free. Escolha a conta principal em Contas antes de editar movimentos."] = "You have more than one account on the Free plan. Choose the main account in Accounts before editing transactions.",
        ["No plano Free só pode alterar movimentos na conta principal."] = "On the Free plan you can only change transactions in the main account.",
        ["No plano Free só pode ter 1 receita e 5 despesas por mês."] = "On the Free plan you can only have 1 income entry and 5 expenses per month.",
        ["Não foi possível gerar o relatório."] = "We couldn't generate the report.",
        ["Plano inválido."] = "Invalid plan.",
        ["Periodicidade inválida."] = "Invalid billing period.",
        ["Pagamentos indisponíveis de momento."] = "Payments are currently unavailable.",
        ["Não foi possível iniciar o pagamento. Tente novamente."] = "We couldn't start the payment. Please try again.",
        ["Não foi possível abrir o portal de subscrição."] = "We couldn't open the subscription portal.",
        // Serviços
        ["Não é possível eliminar esta conta porque existem movimentos ou recorrentes associados. Remova primeiro esses movimentos e recorrentes em Movimentos se quiser continuar."] = "You can't delete this account because it has transactions or recurring items. Remove them first in Transactions if you want to continue.",
        ["Esta conta tem saldo. Escolha uma conta de destino para transferir o saldo antes de arquivar."] = "This account has a balance. Choose a destination account to transfer it to before archiving.",
        ["A conta de destino não pode ser igual à conta de origem."] = "The destination account can't be the same as the source account.",
        ["A conta de destino não foi encontrada ou não pertence ao mesmo household."] = "The destination account wasn't found or doesn't belong to the same household.",
        ["Não é possível transferir para uma conta arquivada."] = "You can't transfer to an archived account.",
        ["Não é possível eliminar a única avaliação do ativo."] = "You can't delete the asset's only valuation.",
        ["Sem acesso a este agregado."] = "You don't have access to this household.",
        ["Não foram encontradas transações para importar."] = "No transactions were found to import.",
        ["O nome deve ter pelo menos 1 caractere."] = "The name must have at least 1 character.",
        ["A password deve ter pelo menos 8 caracteres."] = "The password must have at least 8 characters.",
        ["A password deve conter maiúscula, minúscula e número."] = "The password must include an uppercase letter, a lowercase letter and a number.",
        ["O montante tem de ser positivo."] = "The amount must be positive.",
        ["A quantidade tem de ser positiva."] = "The quantity must be positive.",
        ["O montante bruto tem de ser positivo."] = "The gross amount must be positive.",
        ["O imposto não pode ser negativo."] = "Tax can't be negative.",
        ["Confirme o seu email antes de iniciar sessão."] = "Confirm your email before signing in.",
        ["Há outros relatórios a ser gerados. Tente novamente dentro de momentos."] = "Other reports are being generated. Please try again in a moment.",
        ["A recorrente não pode ser dividida neste mês."] = "The recurring item can't be split in this month.",
        // Autenticação e agregado
        ["Convite inválido ou expirado."] = "Invalid or expired invitation.",
        ["Já existe uma conta com este email."] = "An account with this email already exists.",
        ["Email ou palavra-passe incorretos."] = "Incorrect email or password.",
        ["Demasiadas tentativas falhadas. Tente novamente em {0} minuto(s)."] = "Too many failed attempts. Please try again in {0} minute(s).",
        ["Demasiadas tentativas falhadas. Tente novamente em {0} minutos."] = "Too many failed attempts. Please try again in {0} minutes.",
        ["Refresh token inválido."] = "Invalid refresh token.",
        ["Sessão expirada. Inicie sessão novamente."] = "Session expired. Please sign in again.",
        ["Pedido inválido ou expirado."] = "Invalid or expired request.",
        ["Utilizador não encontrado."] = "User not found.",
        ["Agregado não encontrado."] = "Household not found.",
        ["Sem agregado."] = "No household.",
        ["Só pode sair quando o agregado está no plano casal."] = "You can only leave when the household is on the couple plan.",
        ["Escreva exatamente {0} para confirmar."] = "Type exactly {0} to confirm.",
        ["Email inválido."] = "Invalid email.",
        ["Este agregado já tem dois membros."] = "This household already has two members.",
        ["Este email já pertence ao seu agregado."] = "This email already belongs to your household.",
        ["Precisa do plano Couple ativo para convidar o seu parceiro."] = "You need an active Couple plan to invite your partner.",
        ["Convite não encontrado."] = "Invitation not found.",
        ["Código inválido ou expirado."] = "Invalid or expired code.",
        ["Já pertence a este agregado."] = "You already belong to this household.",
        ["O convite já não é válido."] = "The invitation is no longer valid.",
        ["Este agregado já está completo."] = "This household is already full.",
        ["Só pode aceitar o convite se for o único membro do seu agregado atual."] = "You can only accept the invitation if you are the only member of your current household.",
        // Notificações (guardadas em português; traduzidas ao ler)
        ["As despesas de {0} ultrapassaram o orçamento de {1}€."] = "Your {0} expenses have exceeded the budget of €{1}.",
        ["O resumo de {0} está disponível. Consulte em Relatórios."] = "Your {0} summary is available. See it in Reports.",
        ["O resumo de {0} está disponível. Consulta em Relatórios."] = "Your {0} summary is available. See it in Reports.",
        ["Ainda não preencheu o plano mensal de {0}. Defina o seu orçamento."] = "You haven't filled in your monthly plan for {0} yet. Set your budget.",
        ["O seu plano {0} expirou. Renove para manter acesso completo."] = "Your {0} plan has expired. Renew it to keep full access.",
        ["A sua subscrição foi cancelada. Renove para manter o acesso completo."] = "Your subscription has been cancelled. Renew it to keep full access.",
        ["{0} saiu do agregado. O plano Couple foi cancelado."] = "{0} left the household. The Couple plan has been cancelled.",
        ["Saiu do agregado. O plano Couple foi cancelado."] = "You left the household. The Couple plan has been cancelled.",
        ["Saíste do agregado. O plano Couple foi cancelado."] = "You left the household. The Couple plan has been cancelled.",
        ["{0} aceitou o convite e juntou-se ao agregado!"] = "{0} accepted the invitation and joined the household!",
        ["Juntou-se ao agregado de {0}!"] = "You joined {0}'s household!",
        ["O seu plano Couple está ativo. Convide o seu parceiro para partilharem o agregado."] = "Your Couple plan is active. Invite your partner to share the household.",
        ["O plano Couple terminou. Tem agora um agregado só seu, no plano Free; o histórico partilhado ficou com {0}."] = "The Couple plan has ended. You now have your own household, on the Free plan; the shared history stayed with {0}.",
        ["O plano Couple terminou e {0} deixou de ter acesso a este agregado."] = "The Couple plan has ended and {0} no longer has access to this household.",
        ["O plano Couple termina a {0}. Nesse dia deixa de ter acesso a este agregado e passa a ter um só seu, no plano Free."] = "The Couple plan ends on {0}. On that day you lose access to this household and get your own, on the Free plan.",
        ["o seu parceiro"] = "your partner",
        ["janeiro"] = "January",
        ["fevereiro"] = "February",
        ["março"] = "March",
        ["abril"] = "April",
        ["maio"] = "May",
        ["junho"] = "June",
        ["julho"] = "July",
        ["agosto"] = "August",
        ["setembro"] = "September",
        ["outubro"] = "October",
        ["novembro"] = "November",
        ["dezembro"] = "December",
        ["Jan"] = "Jan",
        ["Fev"] = "Feb",
        ["Mar"] = "Mar",
        ["Abr"] = "Apr",
        ["Mai"] = "May",
        ["Jun"] = "Jun",
        ["Jul"] = "Jul",
        ["Ago"] = "Aug",
        ["Set"] = "Sep",
        ["Out"] = "Oct",
        ["Nov"] = "Nov",
        ["Dez"] = "Dec",
        // Categorias
        ["Salário"] = "Salary",
        ["Reembolsos de compras"] = "Purchase refunds",
        ["Reembolso de impostos"] = "Tax refund",
        ["Subsídios e pensões"] = "Benefits and pensions",
        ["Rendimento independente"] = "Self-employment",
        ["Outros rendimentos"] = "Other income",
        ["Supermercado"] = "Groceries",
        ["Restaurantes"] = "Restaurants",
        ["Cafés"] = "Cafés",
        ["Renda"] = "Rent",
        ["Contas da casa"] = "Household bills",
        ["Combustível"] = "Fuel",
        ["Transportes públicos"] = "Public transport",
        ["Estacionamento"] = "Parking",
        ["Manutenção auto"] = "Car maintenance",
        ["Táxis e TVDE"] = "Taxis and ride-hailing",
        ["Farmácia"] = "Pharmacy",
        ["Saúde"] = "Health",
        ["Ginásio e desporto"] = "Gym and sports",
        ["Cuidados pessoais"] = "Personal care",
        ["Prendas"] = "Gifts",
        ["Lazer"] = "Leisure",
        ["Viagens"] = "Travel",
        ["Donativos"] = "Donations",
        ["Animais de estimação"] = "Pets",
        ["Subscrições"] = "Subscriptions",
        ["Compras"] = "Shopping",
        ["Roupa e calçado"] = "Clothing and footwear",
        ["Casa e mobiliário"] = "Home and furniture",
        ["Eletrónica e tecnologia"] = "Electronics and technology",
        ["Cartão de crédito"] = "Credit card",
        ["Educação"] = "Education",
        ["Cuidados infantis"] = "Childcare",
        ["Impostos"] = "Taxes",
        ["Taxas e comissões"] = "Fees and commissions",
        ["Serviços profissionais"] = "Professional services",
        ["Seguros"] = "Insurance",
        ["Outras despesas"] = "Other expenses",
        ["Transferências"] = "Transfers",
        ["Outro"] = "Other",
        // Emails
        ["As suas finanças, sob controlo."] = "Your finances, under control.",
        ["Este é um email automático — por favor não responda a esta mensagem."] = "This is an automated email — please don't reply to this message.",
        ["Olá,"] = "Hello,",
        ["Convite FinoraFlow — Junte-se ao seu agregado"] = "FinoraFlow invitation — Join your household",
        ["<strong>{0}</strong> convidou-o para partilhar o agregado no FinoraFlow. Faça a gestão das finanças do casal num só lugar."] = "<strong>{0}</strong> has invited you to share a household on FinoraFlow. Manage your finances as a couple in one place.",
        ["Aceitar convite"] = "Accept invitation",
        ["Se não esperava este email, pode ignorá-lo com segurança."] = "If you weren't expecting this email, you can safely ignore it.",
        ["{0} convidou-o para o agregado no FinoraFlow."] = "{0} has invited you to a household on FinoraFlow.",
        ["Convite para o seu agregado"] = "Invitation to your household",
        ["{0} convidou-o para partilhar o agregado no FinoraFlow."] = "{0} has invited you to share a household on FinoraFlow.",
        ["Código FinoraFlow — Convite para agregado"] = "FinoraFlow code — Household invitation",
        ["<strong>{0}</strong> convidou-o para partilhar o agregado no FinoraFlow. Use o código abaixo para confirmar."] = "<strong>{0}</strong> has invited you to share a household on FinoraFlow. Use the code below to confirm.",
        ["O código expira em 15 minutos. Se não iniciou este convite, pode ignorar este email."] = "The code expires in 15 minutes. If you weren't expecting this invitation, you can ignore this email.",
        ["O seu código de convite FinoraFlow."] = "Your FinoraFlow invitation code.",
        ["O seu código de convite"] = "Your invitation code",
        ["Introduzir código"] = "Enter code",
        ["Código: {0}"] = "Code: {0}",
        ["Expira em 15 minutos."] = "It expires in 15 minutes.",
        ["FinoraFlow — Redefinir a sua palavra-passe"] = "FinoraFlow — Reset your password",
        ["Recebemos um pedido para redefinir a palavra-passe da sua conta FinoraFlow. Clique no botão para escolher uma nova."] = "We received a request to reset the password for your FinoraFlow account. Click the button to choose a new one.",
        ["Recebemos um pedido para redefinir a palavra-passe da sua conta FinoraFlow."] = "We received a request to reset the password for your FinoraFlow account.",
        ["Redefinir palavra-passe"] = "Reset password",
        ["Este link expira em 1 hora. Se não pediu esta alteração, ignore este email — a sua palavra-passe não será alterada."] = "This link expires in 1 hour. If you didn't request this change, ignore this email — your password won't be changed.",
        ["Redefina a palavra-passe da sua conta FinoraFlow."] = "Reset your FinoraFlow account password.",
        ["Redefinir a palavra-passe"] = "Reset your password",
        ["FinoraFlow — Confirme o seu email"] = "FinoraFlow — Confirm your email",
        ["Bem-vindo ao FinoraFlow! Falta só um passo: confirme o seu email para ativar a conta."] = "Welcome to FinoraFlow! Just one step left: confirm your email to activate your account.",
        ["Confirmar email"] = "Confirm email",
        ["Este link expira em 24 horas. Se não criou esta conta, pode ignorar este email."] = "This link expires in 24 hours. If you didn't create this account, you can ignore this email.",
        ["Confirme o seu email para ativar a conta FinoraFlow."] = "Confirm your email to activate your FinoraFlow account.",
        ["Confirme o seu email"] = "Confirm your email",
        ["FinoraFlow — Subscrição {0} ativada"] = "FinoraFlow — {0} subscription activated",
        ["A sua subscrição <strong>{0}</strong> está ativa. Obrigado por escolher o FinoraFlow — já tem acesso a tudo o que o plano inclui."] = "Your <strong>{0}</strong> subscription is active. Thank you for choosing FinoraFlow — you now have access to everything in the plan.",
        ["A sua subscrição {0} no FinoraFlow está ativa."] = "Your FinoraFlow {0} subscription is active.",
        ["Ver a minha subscrição"] = "View my subscription",
        ["Pode gerir ou cancelar a subscrição a qualquer momento na página de subscrição. Ao cancelar, mantém o acesso até ao fim do período já pago."] = "You can manage or cancel your subscription at any time on the subscription page. If you cancel, you keep access until the end of the period you've paid for.",
        ["Subscrição ativada"] = "Subscription activated",
        // Relatório anual
        ["Relatório anual"] = "Annual report",
        ["O seu ano de {0}"] = "Your {0} in review",
        ["Resumo das suas finanças, com dados desde {0}."] = "A summary of your finances, with data since {0}.",
        ["Resumo das suas finanças ao longo do ano."] = "A summary of your finances throughout the year.",
        ["no ano"] = "in the year",
        ["desde {0}"] = "since {0}",
        ["Sem receitas no ano"] = "No income in the year",
        ["a 31 de dezembro"] = "on 31 December",
        ["O ano mês a mês"] = "The year, month by month",
        ["Receitas e despesas de cada mês."] = "Income and expenses for each month.",
        ["Despesa média"] = "Average spending",
        ["por mês"] = "per month",
        ["Melhor mês"] = "Best month",
        ["Mês mais apertado"] = "Tightest month",
        ["{0} de saldo"] = "{0} net",
        ["Meses a poupar"] = "Months saving",
        ["{0} de {1}"] = "{0} of {1}",
        ["com saldo positivo"] = "with a positive balance",
        ["Mês"] = "Month",
        ["Património no fim do ano"] = "Net worth at the end of the year",
        ["desde o início do ano"] = "since the start of the year",
        ["O resultado inclui {0} de vendas."] = "The result includes {0} from sales.",
        ["O resultado inclui {0} de dividendos."] = "The result includes {0} from dividends.",
        ["O resultado inclui {0} de vendas e {1} de dividendos."] = "The result includes {0} from sales and {1} from dividends.",
        ["Carteira no fim do ano, em euros."] = "Portfolio at the end of the year, in euros.",
        ["Resultado do ano"] = "Result for the year",
        ["Depósitos no ano"] = "Deposits in the year",
        ["Sem subidas este ano."] = "No gains this year.",
        ["Sem descidas este ano."] = "No losses this year.",
        ["Para onde foi o dinheiro este ano."] = "Where the money went this year.",
        ["Sem despesas registadas neste ano."] = "No expenses recorded this year.",
        ["De onde veio o dinheiro este ano."] = "Where the money came from this year.",
        ["Sem receitas registadas neste ano."] = "No income recorded this year.",
        ["Maiores despesas"] = "Largest expenses",
        ["Os movimentos mais altos do ano, sem repetidos nem recorrentes."] = "The year's largest transactions, excluding repeated and recurring ones.",
        ["Movimento"] = "Transaction",
        ["Data"] = "Date",
        ["Montante"] = "Amount",
        ["Objetivos concluídos"] = "Completed goals",
        ["O que conseguiu alcançar este ano."] = "What you achieved this year.",
        ["Objetivo"] = "Goal",
        ["Concluído em"] = "Completed in",
        ["Valor"] = "Value",
        ["Relatório anual de {0}"] = "{0} annual report",
        ["O resumo do seu ano de {0} está pronto. Consulte em Relatórios."] = "Your {0} year in review is ready. See it in Reports.",
        // Relatório PDF
        ["Relatório mensal"] = "Monthly report",
        ["Resumo das suas finanças em {0} de {1}."] = "A summary of your finances in {0} {1}.",
        ["Período"] = "Period",
        ["Receitas"] = "Income",
        ["Despesas"] = "Expenses",
        ["das receitas"] = "of income",
        ["Sem receitas no mês"] = "No income this month",
        ["Poupança"] = "Savings",
        ["Saldo total"] = "Total balance",
        ["conta"] = "account",
        ["contas"] = "accounts",
        ["Sem responsável"] = "Not assigned",
        ["Por membro"] = "By member",
        ["Receitas e despesas atribuídas a cada responsável."] = "Income and expenses assigned to each person.",
        ["Membro"] = "Member",
        ["Saldo"] = "Balance",
        ["Repartição das despesas"] = "Expense split",
        ["Receitas por categoria"] = "Income by category",
        ["De onde veio o dinheiro este mês."] = "Where the money came from this month.",
        ["Sem receitas registadas neste mês."] = "No income recorded this month.",
        ["Despesas por categoria"] = "Expenses by category",
        ["Para onde foi o dinheiro este mês."] = "Where the money went this month.",
        ["Sem despesas registadas neste mês."] = "No expenses recorded this month.",
        ["Fluxo de receitas e despesas"] = "Income and expense flow",
        ["Como as receitas do mês se distribuíram pelas despesas."] = "How the month's income was spread across expenses.",
        ["Saldos por conta"] = "Account balances",
        ["Saldo de cada conta no fim do período."] = "Balance of each account at the end of the period.",
        ["Conta"] = "Account",
        ["Tendência mensal"] = "Monthly trend",
        ["Receitas e despesas dos últimos meses."] = "Income and expenses over recent months.",
        ["Evolução"] = "Over time",
        ["Receitas vs. despesas"] = "Income vs expenses",
        ["Gerado automaticamente pelo FinoraFlow"] = "Generated automatically by FinoraFlow",
        ["Relatório de {0} de {1}"] = "{0} {1} report",
        ["Total"] = "Total",
        ["Total receitas"] = "Total income",
        ["Património no fim do mês"] = "Net worth at the end of the month",
        ["Contas, investimentos e bens e valores a {0}."] = "Accounts, investments and assets on {0}.",
        ["Contas"] = "Accounts",
        ["Investimentos"] = "Investments",
        ["Bens e valores"] = "Assets",
        ["{0} reavaliado:"] = "{0} revalued:",
        ["Carteira no fim do mês, em euros."] = "Portfolio at the end of the month, in euros.",
        ["+ {0} em fundos livres"] = "+ {0} in free funds",
        ["Valor de mercado"] = "Market value",
        ["Investido"] = "Invested",
        ["Custo das posições"] = "Cost of positions",
        ["Resultado do mês"] = "Result for the month",
        ["Sem depósitos"] = "No deposits",
        ["Entradas líquidas"] = "Net deposits",
        ["Levantamentos líquidos"] = "Net withdrawals",
        ["Depósitos no mês"] = "Deposits this month",
        ["Maiores subidas"] = "Biggest gains",
        ["Sem subidas este mês."] = "No gains this month.",
        ["Maiores descidas"] = "Biggest losses",
        ["Sem descidas este mês."] = "No losses this month.",
        ["Sem mês anterior para comparar"] = "No previous month to compare with",
        // Subscrição: saída do casal e livre resolução
        ["Só quem paga a subscrição a pode gerir."] = "Only the person paying for the subscription can manage it.",
        ["O prazo de 14 dias já terminou ou não há nenhuma subscrição ativa."] = "The 14-day period has ended or there is no active subscription.",
        ["Não foi possível verificar o prazo de desistência."] = "We couldn't check the withdrawal period.",
        ["Não foi possível concluir a desistência. Tente novamente ou escreva para global@finoraflow.com."] = "We couldn't complete the withdrawal. Please try again or write to global@finoraflow.com.",
        ["{0} saiu do agregado e levou a subscrição. Este agregado passou ao plano Free."] = "{0} left the household and took the subscription. This household is now on the Free plan.",
        ["{0} saiu do agregado. A sua subscrição continua ativa."] = "{0} left the household. Your subscription is still active.",
        ["Saiu do agregado. A sua subscrição continua ativa no seu novo agregado."] = "You left the household. Your subscription is still active in your new household.",
        ["Saiu do agregado. O seu novo agregado está no plano Free."] = "You left the household. Your new household is on the Free plan.",
        ["Tem 14 dias para desistir e receber de volta tudo o que pagou, na página da subscrição."] = "You have 14 days to withdraw and get back everything you paid, on the subscription page.",
        ["Recebemos a sua desistência da subscrição {0} em {1}. O plano terminou e já não será cobrado."] = "We received your withdrawal from the {0} subscription on {1}. The plan has ended and you won't be charged again.",
        ["Vamos devolver {0} para o meio de pagamento que usou. O dinheiro costuma chegar em 5 a 10 dias úteis."] = "We will refund {0} to the payment method you used. The money usually arrives within 5 to 10 business days.",
        ["Os seus dados continuam na conta, no plano Free. Guarde este email como comprovativo."] = "Your data stays in your account, on the Free plan. Keep this email as proof.",
        ["Desistência confirmada"] = "Withdrawal confirmed",
        ["FinoraFlow — Desistência da subscrição confirmada"] = "FinoraFlow — Subscription withdrawal confirmed",
        // Feedback e backoffice
        ["Respondemos ao seu pedido."] = "We've replied to your request.",
        ["Resposta ao seu pedido"] = "Reply to your request",
        ["O seu pedido:"] = "Your request:",
        ["Ver na app"] = "View in the app",
        ["Para nos dizer mais alguma coisa, envie um novo pedido na app."] = "To tell us anything else, please send a new request in the app.",
        ["FinoraFlow — Resposta ao seu pedido"] = "FinoraFlow — Reply to your request",
        ["A imagem tem de ser JPEG ou PNG e ter no máximo 3 MB."] = "The image must be a JPEG or PNG of up to 3 MB.",
        ["Atingiu o máximo de pedidos por hoje. Tente novamente amanhã."] = "You've reached today's limit of requests. Please try again tomorrow.",
        ["Código incorreto."] = "Incorrect code.",
        ["Demasiadas tentativas. Tente novamente dentro de 30 minutos."] = "Too many attempts. Please try again in 30 minutes.",
        ["Este pedido já foi respondido."] = "This request has already been answered.",
        ["O link tem de começar por https:// ou ser uma página da app, como /goals."] = "The link must start with https:// or be a page in the app, such as /goals.",
    };
}
