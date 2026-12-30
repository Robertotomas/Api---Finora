using Finora.Domain.Entities;

namespace Finora.Infrastructure.Services;

/// <summary>Quando é que a "Saúde do sistema" do backoffice dá alerta. Lógica pura, testável.</summary>
public static class SystemHealthRules
{
    public const string Ok = "ok";
    public const string Warning = "warning";
    public const string Error = "error";

    /// <summary>As cotações são atualizadas 1×/dia: passadas 26 h, falhou uma atualização.</summary>
    public static readonly TimeSpan QuoteMaxAge = TimeSpan.FromHours(26);

    /// <summary>O gerador corre de 24 em 24 h: só há atraso dois dias depois de o mês fechar.</summary>
    public const int ReportGraceDays = 2;

    /// <summary>Erro = o último envio falhou e ainda nenhum saiu depois; aviso = houve falhas nas últimas 24 h, mas já voltou a enviar.</summary>
    public static string Emails(DateTime? lastSent, DateTime? lastFailure, DateTime now)
    {
        if (lastFailure is not { } failure) return Ok;
        if (lastSent == null || failure > lastSent) return Error;
        return now - failure < TimeSpan.FromHours(24) ? Warning : Ok;
    }

    /// <summary>
    /// Alguns símbolos sem cotação são normais (empresas que saíram da bolsa); mais de metade não.
    /// </summary>
    public static string Quotes(DateTime? lastUpdate, int updated, int total, DateTime now)
    {
        if (total == 0) return Ok;
        if (lastUpdate == null || now - lastUpdate > QuoteMaxAge) return Error;
        return updated * 2 < total ? Warning : Ok;
    }

    public static string Reports(int missing) => missing > 0 ? Error : Ok;

    /// <summary>Relatórios (mensais e anuais) que já deviam existir e não existem.</summary>
    public static int MissingReports(
        IEnumerable<(Guid HouseholdId, DateTime PlanStart, DateTime FirstPlanStart, bool HasDataYearBefore)> plans,
        IReadOnlySet<(Guid HouseholdId, int Year, int Month)> existing,
        DateTime localNow) =>
        plans.Sum(p => ReportSchedule.DueMonths(p.PlanStart, localNow.AddDays(-ReportGraceDays))
            .Concat(ReportSchedule.DueYears(p.FirstPlanStart, p.HasDataYearBefore, localNow.AddDays(-ReportGraceDays)).Select(y => (Year: y, Month: MonthlyReport.WholeYear)))
            .Count(m => !existing.Contains((p.HouseholdId, m.Year, m.Month))));
}
