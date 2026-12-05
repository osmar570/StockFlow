namespace StockFlow.Application;

/// <summary>Result of validating an uploaded image against allowed extensions and binary magic-byte signatures.</summary>
public sealed record ImageValidationResult(string NormalizedExtension, string ContentType);

/// <summary>Validates uploaded product images by size, extension, and binary file signature (magic bytes).</summary>
public static class ImageUploadValidator
{
    public const long MaxImageSizeBytes = 5 * 1024 * 1024;
    public const int HeaderBytesRequired = 12;

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".gif"
    };

    public static ImageValidationResult Validate(string? fileName, long fileLength, ReadOnlySpan<byte> headerBytes)
    {
        if (fileLength <= 0)
            throw new ArgumentException("Please select an image file to upload.");

        if (fileLength > MaxImageSizeBytes)
            throw new ArgumentException("Image exceeds the maximum allowed size of 5 MB.");

        var ext = Path.GetExtension(fileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(ext) || !AllowedExtensions.Contains(ext))
            throw new ArgumentException("Unsupported image format. Use JPG, PNG, WEBP or GIF.");

        var detected = DetectSignature(headerBytes)
            ?? throw new ArgumentException("Invalid image file: binary signature (magic bytes) does not match JPG, PNG, WEBP or GIF.");

        var normalizedInputExt = ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            ? ".jpg"
            : ext.ToLowerInvariant();

        if (!string.Equals(normalizedInputExt, detected.NormalizedExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"File extension '{ext}' does not match detected image format '{detected.ContentType}'.");
        }

        return detected;
    }

    private static ImageValidationResult? DetectSignature(ReadOnlySpan<byte> header)
    {
        // JPEG: FF D8 FF
        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            return new ImageValidationResult(".jpg", "image/jpeg");

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (header.Length >= 8
            && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
            && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
            return new ImageValidationResult(".png", "image/png");

        // GIF: "GIF87a" or "GIF89a"
        if (header.Length >= 6
            && header[0] == 0x47 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x38
            && (header[4] == 0x37 || header[4] == 0x39) && header[5] == 0x61)
            return new ImageValidationResult(".gif", "image/gif");

        // WEBP: "RIFF" .... "WEBP"
        if (header.Length >= 12
            && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46
            && header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50)
            return new ImageValidationResult(".webp", "image/webp");

        return null;
    }
}

/// <summary>Object storage configuration supporting S3-compatible providers (MinIO / AWS S3) and local disk fallback.</summary>
public class StorageSettings
{
    public string Provider { get; set; } = "Local";
    public string LocalRootPath { get; set; } = "uploads";
    public string Endpoint { get; set; } = string.Empty;
    public string PublicBaseUrl { get; set; } = string.Empty;
    public string BucketName { get; set; } = "stockflow-images";
    public string Region { get; set; } = "us-east-1";
    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public bool ForcePathStyle { get; set; } = true;
    public bool AutoCreateBucket { get; set; } = true;
    public bool AutoSetPublicReadPolicy { get; set; } = true;
}

/// <summary>Abstraction for persisting validated product images to object storage or local disk.</summary>
public interface IImageStorageService
{
    Task<string> UploadAsync(Stream content, string fileName, string contentType, CancellationToken ct = default);
}
