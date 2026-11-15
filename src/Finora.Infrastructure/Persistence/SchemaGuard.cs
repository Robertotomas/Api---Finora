using Npgsql;

namespace Finora.Infrastructure.Persistence;

/// <summary>
/// Deteta erros de esquema "ainda não migrado" (coluna/tabela em falta) para o código novo poder
/// degradar com elegância enquanto a migração não é aplicada à BD (em vez de partir páginas existentes).
/// </summary>
public static class SchemaGuard
{
    /// <summary>true se a exceção (ou uma interna) é um 42703 (coluna inexistente) ou 42P01 (tabela inexistente).</summary>
    public static bool IsMissingSchema(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is PostgresException pg && (pg.SqlState == PostgresErrorCodes.UndefinedColumn || pg.SqlState == PostgresErrorCodes.UndefinedTable))
                return true;
        }
        return false;
    }
}
