using Finora.Application.DTOs.TaxDates;
using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Finora.Domain.Localization;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.Infrastructure.Services;

public class TaxDateService(ApplicationDbContext db) : ITaxDateService
{
    public async Task<IReadOnlyList<TaxDateDto>> GetAllAsync(CancellationToken ct = default)
    {
        var english = Texts.Current == Texts.En;
        return (await OrderedAsync(ct)).Select(t => new TaxDateDto(
            t.Id, t.Calendar, t.Tax, t.Date,
            english ? t.TitleEn ?? t.TitlePt : t.TitlePt,
            english ? t.DetailEn ?? t.DetailPt : t.DetailPt,
            t.SourceUrl)).ToList();
    }

    public async Task<IReadOnlyList<AdminTaxDateDto>> ListForAdminAsync(CancellationToken ct = default) =>
        (await OrderedAsync(ct)).Select(ToAdminDto).ToList();

    public async Task<AdminTaxDateDto?> SaveAsync(Guid? id, SaveTaxDateRequest request, CancellationToken ct = default)
    {
        TaxDate? entity;
        if (id == null)
        {
            entity = new TaxDate { Id = Guid.NewGuid(), CreatedAt = DateTime.UtcNow };
            db.TaxDates.Add(entity);
        }
        else
        {
            entity = await db.TaxDates.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (entity == null) return null;
            entity.UpdatedAt = DateTime.UtcNow;
        }

        // "irs" junta-se ao "IRS" que já existe, senão apareceria como outro imposto no Calendário.
        var tax = request.Tax.Trim();
        var existing = await db.TaxDates.Where(t => t.Id != entity.Id && t.Tax.ToLower() == tax.ToLower()).Select(t => t.Tax).FirstOrDefaultAsync(ct);

        entity.Calendar = request.Calendar;
        entity.Tax = existing ?? tax;
        entity.Date = request.Date!.Value;
        entity.TitlePt = request.TitlePt.Trim();
        entity.TitleEn = NullIfBlank(request.TitleEn);
        entity.DetailPt = NullIfBlank(request.DetailPt);
        entity.DetailEn = NullIfBlank(request.DetailEn);
        entity.SourceUrl = NullIfBlank(request.SourceUrl);
        await db.SaveChangesAsync(ct);
        return ToAdminDto(entity);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) =>
        await db.TaxDates.Where(t => t.Id == id).ExecuteDeleteAsync(ct) > 0;

    /// <summary>A fonte abre fora da app: só https (recusa "javascript:" e afins).</summary>
    public static bool IsAllowedSource(string? url) =>
        string.IsNullOrWhiteSpace(url)
        || (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps);

    private Task<List<TaxDate>> OrderedAsync(CancellationToken ct) =>
        db.TaxDates.AsNoTracking().OrderBy(t => t.Date).ThenBy(t => t.Tax).ThenBy(t => t.TitlePt).ToListAsync(ct);

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static AdminTaxDateDto ToAdminDto(TaxDate t) =>
        new(t.Id, t.Calendar, t.Tax, t.Date, t.TitlePt, t.TitleEn, t.DetailPt, t.DetailEn, t.SourceUrl);
}
