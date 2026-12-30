using Finora.Application.DTOs.Announcements;
using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Finora.Domain.Localization;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Finora.Infrastructure.Services;

public class AnnouncementService(ApplicationDbContext db, IServiceProvider services) : IAnnouncementService
{
    // Só quando é preciso: o armazenamento exige configuração que um ambiente local pode não ter.
    private IFileStorageService Storage => services.GetRequiredService<IFileStorageService>();

    public async Task<AnnouncementsDto> GetPublishedAsync(Guid userId, CancellationToken ct = default)
    {
        // Quem nunca abriu o painel só tem "por ler" o que saiu depois de criar a conta.
        var seenAt = await db.AnnouncementReads.Where(r => r.UserId == userId).Select(r => (DateTime?)r.LastSeenAt).FirstOrDefaultAsync(ct)
            ?? await db.Users.Where(u => u.Id == userId).Select(u => u.CreatedAt).FirstOrDefaultAsync(ct);

        var published = await db.Announcements.AsNoTracking()
            .Where(a => a.PublishedAt != null)
            .OrderByDescending(a => a.PublishedAt)
            .Take(30)
            .ToListAsync(ct);

        var english = Texts.Current == Texts.En;
        var items = published.Select(a => new AnnouncementDto(
            a.Id, a.Tag,
            english ? a.TitleEn ?? a.TitlePt : a.TitlePt,
            english ? a.BodyEn ?? a.BodyPt : a.BodyPt,
            a.LinkUrl,
            a.ImagePath == null ? null : $"/api/announcements/{a.Id}/image?v={(a.UpdatedAt ?? a.CreatedAt).Ticks}",
            a.PublishedAt!.Value,
            a.PublishedAt > seenAt)).ToList();
        return new AnnouncementsDto(items, items.Count(i => i.IsNew));
    }

    public Task MarkSeenAsync(Guid userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        return db.Database.ExecuteSqlAsync($"""
            INSERT INTO "AnnouncementReads" ("UserId", "LastSeenAt") VALUES ({userId}, {now})
            ON CONFLICT ("UserId") DO UPDATE SET "LastSeenAt" = EXCLUDED."LastSeenAt"
            """, ct);
    }

    public async Task<byte[]?> GetImageAsync(Guid id, bool includeDrafts, CancellationToken ct = default)
    {
        var path = await db.Announcements
            .Where(a => a.Id == id && (includeDrafts || a.PublishedAt != null))
            .Select(a => a.ImagePath)
            .FirstOrDefaultAsync(ct);
        return path == null ? null : await Storage.DownloadAsync(path, ct);
    }

    public async Task<IReadOnlyList<AdminAnnouncementDto>> ListAllAsync(CancellationToken ct = default)
    {
        var all = await db.Announcements.AsNoTracking().OrderByDescending(a => a.PublishedAt ?? a.CreatedAt).ToListAsync(ct);
        return all.OrderBy(a => a.PublishedAt != null).Select(ToAdminDto).ToList(); // rascunhos primeiro
    }

    public async Task<AdminAnnouncementDto?> SaveAsync(Guid? id, SaveAnnouncementRequest request, CancellationToken ct = default)
    {
        Announcement? entity;
        if (id == null)
        {
            entity = new Announcement { Id = Guid.NewGuid(), CreatedAt = DateTime.UtcNow };
            db.Announcements.Add(entity);
        }
        else
        {
            entity = await db.Announcements.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (entity == null) return null;
            entity.UpdatedAt = DateTime.UtcNow;
        }

        entity.Tag = request.Tag;
        entity.TitlePt = request.TitlePt.Trim();
        entity.BodyPt = request.BodyPt.Trim();
        entity.TitleEn = NullIfBlank(request.TitleEn);
        entity.BodyEn = NullIfBlank(request.BodyEn);
        entity.LinkUrl = NullIfBlank(request.LinkUrl);
        await db.SaveChangesAsync(ct);
        return ToAdminDto(entity);
    }

    public Task<AdminAnnouncementDto?> SetPublishedAsync(Guid id, bool published, CancellationToken ct = default) =>
        ChangeAsync(id, a => a.PublishedAt = published ? a.PublishedAt ?? DateTime.UtcNow : null, ct);

    public async Task<AdminAnnouncementDto?> SetImageAsync(Guid id, byte[]? image, CancellationToken ct = default)
    {
        if (!await db.Announcements.AnyAsync(a => a.Id == id, ct)) return null;
        var path = $"announcements/{id:N}";
        if (image != null) await Storage.UploadAsync(path, image, ImageUpload.ContentType(image)!, ct);
        else await Storage.DeleteAsync(path, ct);
        return await ChangeAsync(id, a => a.ImagePath = image == null ? null : path, ct);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await db.Announcements.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (entity == null) return false;
        if (entity.ImagePath != null) await Storage.DeleteAsync(entity.ImagePath, ct);
        db.Announcements.Remove(entity);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Destino aceite num link: página da app ("/goals") ou https. Recusa "//site" e "/\site" (saem da app) e
    /// esquemas como "javascript:".
    /// </summary>
    public static bool IsAllowedLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return true;
        var link = url.Trim();
        if (link.Any(char.IsControl) || link.Contains('\\')) return false;
        if (link.StartsWith('/')) return !link.StartsWith("//");
        return link.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(link, UriKind.Absolute, out _);
    }

    private async Task<AdminAnnouncementDto?> ChangeAsync(Guid id, Action<Announcement> change, CancellationToken ct)
    {
        var entity = await db.Announcements.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (entity == null) return null;
        change(entity);
        entity.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return ToAdminDto(entity);
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static AdminAnnouncementDto ToAdminDto(Announcement a) => new(
        a.Id, a.Tag, a.TitlePt, a.BodyPt, a.TitleEn, a.BodyEn, a.LinkUrl, a.ImagePath != null, a.PublishedAt, a.CreatedAt);
}
