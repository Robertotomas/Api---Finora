namespace Finora.Infrastructure.Services;

/// <summary>
/// Imagens enviadas pela app. O tipo decide-se pelos primeiros bytes, nunca pelo nome nem pelo Content-Type
/// recebidos: um HTML ou SVG com script disfarçado de imagem é recusado.
/// </summary>
public static class ImageUpload
{
    public const int MaxBytes = 3 * 1024 * 1024;

    public static string? ContentType(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : null;
}
