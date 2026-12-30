using Finora.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Finora.Domain.Tests;

public class SystemHealthTests
{
    private static readonly DateTime Now = new(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);
    private static DateTime? Ago(double? hours) => hours is { } h ? Now.AddHours(-h) : null;

    [Theory]
    [InlineData(null, null, "ok")]      // nada enviado
    [InlineData(1.0, null, "ok")]
    [InlineData(null, 50.0, "error")]   // nunca mais saiu nenhum, mesmo que já não seja de hoje
    [InlineData(5.0, 2.0, "error")]     // o último falhou
    [InlineData(2.0, 5.0, "warning")]   // já recuperou, mas foi hoje
    [InlineData(2.0, 30.0, "ok")]
    public void Emails(double? sentHoursAgo, double? failedHoursAgo, string expected) =>
        Assert.Equal(expected, SystemHealthRules.Emails(Ago(sentHoursAgo), Ago(failedHoursAgo), Now));

    [Theory]
    [InlineData(null, 0, 0, "ok")]      // ninguém tem investimentos
    [InlineData(null, 0, 3, "error")]
    [InlineData(27.0, 0, 3, "error")]   // falhou a atualização diária
    [InlineData(25.0, 3, 3, "ok")]
    [InlineData(1.0, 5, 10, "ok")]      // alguns símbolos já não existem
    [InlineData(1.0, 1, 10, "warning")]
    public void Quotes(double? hoursAgo, int updated, int total, string expected) =>
        Assert.Equal(expected, SystemHealthRules.Quotes(Ago(hoursAgo), updated, total, Now));

    [Fact]
    public void Missing_reports_counts_closed_months_without_report()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var plans = new[] { (a, new DateTime(2026, 11, 20), new DateTime(2026, 11, 20), false), (b, new DateTime(2027, 1, 5), new DateTime(2027, 1, 5), false) };
        var existing = new HashSet<(Guid, int, int)> { (a, 2026, 11) };

        Assert.Equal(2, SystemHealthRules.MissingReports(plans, existing, Now)); // faltam dezembro e o anual de A; B ainda não tem meses fechados
    }

    [Theory]
    [InlineData(2, 0)] // o gerador ainda está dentro do prazo
    [InlineData(3, 2)] // dezembro + anual
    public void Missing_reports_waits_two_days_after_the_month_closes(int day, int expected)
    {
        var plans = new[] { (Guid.NewGuid(), new DateTime(2026, 12, 1), new DateTime(2026, 12, 1), false) };
        Assert.Equal(expected, SystemHealthRules.MissingReports(plans, new HashSet<(Guid, int, int)>(), new DateTime(2027, 1, day, 9, 0, 0)));
    }

    [Fact]
    public void Email_errors_never_keep_the_recipient()
    {
        var clean = EmailDeliveryLog.Clean("Postmark send failed: 422 {\"Message\":\"Found inactive addresses: ana.silva+x@example.pt.\"}");
        Assert.DoesNotContain("ana.silva", clean);
        Assert.DoesNotContain("example.pt", clean);
        Assert.Contains("inactive addresses: [email]", clean);
        Assert.Equal(300, EmailDeliveryLog.Clean(new string('x', 900)).Length);
    }

    [Fact]
    public async Task Queue_tells_the_task_whether_it_will_be_retried()
    {
        var queue = new BackgroundTaskQueue(NullLogger<BackgroundTaskQueue>.Instance, 10, [TimeSpan.Zero, TimeSpan.Zero]);
        var seen = new List<bool>();
        queue.TryEnqueue("t", async (_, _) =>
        {
            await Task.Yield();
            seen.Add(BackgroundTaskQueue.WillRetry);
            throw new InvalidOperationException();
        });
        queue.Complete();
        await queue.ProcessAsync((work, ct) => work(null!, ct), CancellationToken.None);

        Assert.Equal([true, true, false], seen);
        Assert.False(BackgroundTaskQueue.WillRetry); // fora da fila (envio direto) nunca há nova tentativa
    }
}
