namespace Finora.Domain.Entities;

/// <summary>
/// Definições do agregado numa tabela própria (1-1 com <see cref="Household"/>, chave = HouseholdId).
/// Fica fora da tabela Households de propósito: o agregado é carregado em quase todos os pedidos
/// (login, utilizador, subscrição) e uma coluna nova lá partiria tudo enquanto a migração não estiver
/// aplicada; aqui, a tabela em falta degrada com elegância (SchemaGuard → valores por defeito).
/// Sem linha = valores por defeito.
/// </summary>
public class HouseholdSettings
{
    public Guid HouseholdId { get; set; }
    public Household? Household { get; set; }

    /// <summary>
    /// Taxa de conversão de moeda da corretora (%), ex.: XTB 0,5. Aplicada ao valor das posições em moeda
    /// estrangeira (o que receberia em euros ao vender) quando as transações não têm taxa explícita.
    /// </summary>
    public decimal BrokerFxFeePercent { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
