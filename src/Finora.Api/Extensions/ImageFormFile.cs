using Finora.Infrastructure.Services;

namespace Finora.Api.Extensions;

public static class ImageFormFile
{
    /// <summary>Lê a imagem; null se for demasiado grande ou não for mesmo JPEG/PNG.</summary>
    public static async Task<byte[]?> ReadImageAsync(this IFormFile file, CancellationToken ct)
    {
        if (file.Length is 0 or > ImageUpload.MaxBytes) return null;
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        var data = buffer.ToArray();
        return ImageUpload.ContentType(data) == null ? null : data;
    }
}
