using Finora.Application.DTOs.Announcements;

namespace Finora.Application.Interfaces;

public interface IAnnouncementService
{
    Task<AnnouncementsDto> GetPublishedAsync(Guid userId, CancellationToken ct = default);
    Task MarkSeenAsync(Guid userId, CancellationToken ct = default);
    /// <summary><paramref name="includeDrafts"/> só no /admin.</summary>
    Task<byte[]?> GetImageAsync(Guid id, bool includeDrafts, CancellationToken ct = default);

    // Só para o /admin
    Task<IReadOnlyList<AdminAnnouncementDto>> ListAllAsync(CancellationToken ct = default);
    /// <summary><paramref name="id"/> null = criar rascunho. Devolve null se não existir.</summary>
    Task<AdminAnnouncementDto?> SaveAsync(Guid? id, SaveAnnouncementRequest request, CancellationToken ct = default);
    Task<AdminAnnouncementDto?> SetPublishedAsync(Guid id, bool published, CancellationToken ct = default);
    /// <summary><paramref name="image"/> null = retirar a imagem.</summary>
    Task<AdminAnnouncementDto?> SetImageAsync(Guid id, byte[]? image, CancellationToken ct = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken ct = default);
}
