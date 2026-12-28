using Finora.Infrastructure.Services;
using Xunit;

namespace Finora.Domain.Tests;

public class ImportDedupTests
{
    [Fact]
    public void MesmoNegocio_ComCabecalhoDiferente_EDuplicado()
    {
        var d = new ImportDedup(new[] { "imp1fb8f0z:EOF7504196256" });
        Assert.False(d.TryAdd("imp4uyeau:EOF7504196256"));
        Assert.True(d.TryAdd("imp4uyeau:EOF7504196257"));
    }

    [Fact]
    public void ChaveComposta_ComCabecalhoDiferente_EDuplicado()
    {
        var d = new ImportDedup(new[] { "imp1g4ctrt:2024-03-10:US0378331005:2:170:0" });
        Assert.False(d.TryAdd("imp1e7ym0t:2024-03-10:US0378331005:2:170:0"));
        Assert.True(d.TryAdd("imp1e7ym0t:2024-03-10:US0378331005:3:170:0"));
    }

    [Fact]
    public void IdsCurtos_SoContamComOMesmoPerfil()
    {
        var d = new ImportDedup(new[] { "impaaa:42" });
        Assert.True(d.TryAdd("impbbb:42"));
        Assert.False(d.TryAdd("impaaa:42"));
    }

    [Fact]
    public void ExecucoesParciais_ComSufixo_SaoNegociosDiferentes()
    {
        var d = new ImportDedup(new[] { "impaaa:a1b2c3d4-0001" });
        Assert.True(d.TryAdd("impbbb:a1b2c3d4-0001#2"));
        Assert.False(d.TryAdd("impccc:a1b2c3d4-0001#2"));
    }

    [Fact]
    public void OutrosPrefixos_ESemId_MantemOComportamento()
    {
        var d = new ImportDedup(new string?[] { "xtb:502", null, "" });
        Assert.False(d.TryAdd("xtb:502"));
        Assert.True(d.TryAdd("ibkr:502"));
        Assert.True(d.TryAdd(""));
        Assert.True(d.TryAdd(""));
    }
}
