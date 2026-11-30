using System.Buffers.Binary;
using System.Text;
using BloodMatch.Web.Models;
using static Supabase.Postgrest.Constants;

namespace BloodMatch.Web.Services;

public sealed record DocumentValidationResult(
    bool IsValid,
    string DetectedMimeType,
    string NormalizedExtension,
    string? ErrorMessage = null);

public sealed record DocumentUploadResult(
    bool Succeeded,
    RequestDocumentModel? Document = null,
    string? ErrorMessage = null);

public sealed record PreparedDocumentPayload(
    bool Ok,
    bool IsPdf,
    string FileName,
    string ContentType,
    string Base64Data,
    string? PreviewDataUrl,
    long OriginalSize,
    long ProcessedSize,
    string? ErrorMessage);

public sealed class DocumentService(
    Supabase.Client supabase,
    ILogger<DocumentService> logger)
{
    public const string BucketName = "request-documents";
    public const int MaxFileSizeBytes = 5 * 1024 * 1024;
    public const int DefaultSignedUrlSeconds = 300;

    private static readonly HashSet<string> PngMetadataChunks = new(StringComparer.Ordinal)
    {
        "eXIf", "tEXt", "zTXt", "iTXt", "tIME"
    };

    public static DocumentValidationResult ValidateDocument(byte[] bytes, string fileName)
    {
        if (bytes.Length == 0)
        {
            return new DocumentValidationResult(false, string.Empty, string.Empty, "The selected file is empty.");
        }

        if (bytes.Length > MaxFileSizeBytes)
        {
            return new DocumentValidationResult(false, string.Empty, string.Empty, "File exceeds the 5 MB limit.");
        }

        var ext = Path.GetExtension(fileName ?? string.Empty).Trim().ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".pdf"))
        {
            return new DocumentValidationResult(
                false,
                string.Empty,
                string.Empty,
                "Only JPEG, PNG, WebP, or PDF files are allowed.");
        }

        var (magicMime, magicExt) = DetectMagicBytes(bytes);
        if (string.IsNullOrEmpty(magicMime))
        {
            return new DocumentValidationResult(
                false,
                string.Empty,
                string.Empty,
                "File contents do not match a valid JPEG, PNG, WebP, or PDF signature.");
        }

        var extMatchesMagic = (ext, magicMime) switch
        {
            (".jpg" or ".jpeg", "image/jpeg") => true,
            (".png", "image/png") => true,
            (".webp", "image/webp") => true,
            (".pdf", "application/pdf") => true,
            _ => false
        };

        if (!extMatchesMagic)
        {
            return new DocumentValidationResult(
                false,
                string.Empty,
                string.Empty,
                "File extension does not match its actual contents.");
        }

        return new DocumentValidationResult(true, magicMime, magicExt);
    }

    public static (string MimeType, string Extension) DetectMagicBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return ("image/jpeg", ".jpg");
        }

        if (bytes.Length >= 8
            && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            return ("image/png", ".png");
        }

        if (bytes.Length >= 12
            && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
            && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            return ("image/webp", ".webp");
        }

        if (bytes.Length >= 5
            && bytes[0] == (byte)'%' && bytes[1] == (byte)'P' && bytes[2] == (byte)'D' && bytes[3] == (byte)'F' && bytes[4] == (byte)'-')
        {
            return ("application/pdf", ".pdf");
        }

        return (string.Empty, string.Empty);
    }

    public static byte[] StripMetadata(byte[] bytes, string mimeType) => mimeType switch
    {
        "image/jpeg" => StripJpegMetadata(bytes),
        "image/png" => StripPngMetadata(bytes),
        _ => bytes
    };

    public async Task<DocumentUploadResult> UploadAsync(string requestId, string fileName, byte[] rawBytes)
    {
        var userId = supabase.Auth.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return new DocumentUploadResult(false, ErrorMessage: "Please log in again before uploading.");
        }

        if (string.IsNullOrWhiteSpace(requestId))
        {
            return new DocumentUploadResult(false, ErrorMessage: "Missing request ID for upload.");
        }

        var validation = ValidateDocument(rawBytes, fileName);
        if (!validation.IsValid)
        {
            return new DocumentUploadResult(false, ErrorMessage: validation.ErrorMessage);
        }

        var cleanBytes = StripMetadata(rawBytes, validation.DetectedMimeType);
        var storagePath = $"{userId}/{requestId}/{Guid.NewGuid():N}{validation.NormalizedExtension}";

        try
        {
            await supabase.Storage
                .From(BucketName)
                .Upload(cleanBytes, storagePath, new Supabase.Storage.FileOptions
                {
                    ContentType = validation.DetectedMimeType,
                    CacheControl = "3600",
                    Upsert = false
                });

            var record = new RequestDocumentModel
            {
                RequestId = requestId,
                StoragePath = storagePath
            };

            var insertResp = await supabase
                .From<RequestDocumentModel>()
                .Insert(record);

            var saved = insertResp.Models.FirstOrDefault() ?? record;
            return new DocumentUploadResult(true, Document: saved);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Document upload failed for request {RequestId}.", requestId);
            try
            {
                await supabase.Storage.From(BucketName).Remove([storagePath]);
            }
            catch
            {
            }

            return new DocumentUploadResult(false, ErrorMessage: "Could not upload document. Please check your file and try again.");
        }
    }

    public async Task<(string? Url, string? Error)> GetSignedUrlAsync(
        string storagePath,
        int expiresInSeconds = DefaultSignedUrlSeconds)
    {
        if (string.IsNullOrWhiteSpace(storagePath))
        {
            return (null, "Missing storage path.");
        }

        try
        {
            var signedUrl = await supabase.Storage
                .From(BucketName)
                .CreateSignedUrl(storagePath, expiresInSeconds);

            return string.IsNullOrWhiteSpace(signedUrl)
                ? (null, "Unable to generate a temporary link for this document.")
                : (signedUrl, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to create signed URL for {Path}.", storagePath);
            return (null, "Unable to open document right now.");
        }
    }

    public async Task<(bool Succeeded, string? Error)> DeleteAsync(RequestDocumentModel document)
    {
        if (string.IsNullOrWhiteSpace(document.StoragePath))
        {
            return (false, "Missing storage path.");
        }

        try
        {
            await supabase.Storage
                .From(BucketName)
                .Remove([document.StoragePath]);

            if (!string.IsNullOrWhiteSpace(document.Id))
            {
                await supabase
                    .From<RequestDocumentModel>()
                    .Filter("id", Operator.Equals, document.Id)
                    .Delete();
            }
            else
            {
                await supabase
                    .From<RequestDocumentModel>()
                    .Filter("storage_path", Operator.Equals, document.StoragePath)
                    .Delete();
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to delete document {Path}.", document.StoragePath);
            return (false, "Unable to delete the document right now.");
        }
    }

    private static byte[] StripJpegMetadata(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
        {
            return bytes;
        }

        using var output = new MemoryStream(bytes.Length);
        output.WriteByte(0xFF);
        output.WriteByte(0xD8);

        var pos = 2;
        while (pos + 1 < bytes.Length)
        {
            if (bytes[pos] != 0xFF)
            {
                return bytes;
            }

            while (pos < bytes.Length && bytes[pos] == 0xFF)
            {
                pos++;
            }

            if (pos >= bytes.Length)
            {
                break;
            }

            var marker = bytes[pos];
            pos++;

            if (marker == 0xD9)
            {
                output.WriteByte(0xFF);
                output.WriteByte(0xD9);
                break;
            }

            if (marker == 0xDA)
            {
                output.WriteByte(0xFF);
                output.WriteByte(0xDA);
                output.Write(bytes, pos, bytes.Length - pos);
                return output.ToArray();
            }

            if (marker == 0x00 || (marker >= 0xD0 && marker <= 0xD7) || marker == 0x01)
            {
                output.WriteByte(0xFF);
                output.WriteByte(marker);
                continue;
            }

            if (pos + 2 > bytes.Length)
            {
                return bytes;
            }

            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(pos, 2));
            if (segmentLength < 2 || pos + segmentLength > bytes.Length)
            {
                return bytes;
            }

            var stripSegment = (marker >= 0xE1 && marker <= 0xEF) || marker == 0xFE;
            if (!stripSegment)
            {
                output.WriteByte(0xFF);
                output.WriteByte(marker);
                output.Write(bytes, pos, segmentLength);
            }

            pos += segmentLength;
        }

        return output.ToArray();
    }

    private static byte[] StripPngMetadata(byte[] bytes)
    {
        if (bytes.Length < 8)
        {
            return bytes;
        }

        using var output = new MemoryStream(bytes.Length);
        output.Write(bytes, 0, 8);

        var pos = 8;
        while (pos + 12 <= bytes.Length)
        {
            var chunkLength = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4));
            if (chunkLength < 0 || pos + 12L + chunkLength > bytes.Length)
            {
                return bytes;
            }

            var chunkType = Encoding.ASCII.GetString(bytes, pos + 4, 4);
            var totalChunkBytes = 12 + chunkLength;

            if (!PngMetadataChunks.Contains(chunkType))
            {
                output.Write(bytes, pos, totalChunkBytes);
            }

            pos += totalChunkBytes;

            if (chunkType == "IEND")
            {
                break;
            }
        }

        return output.ToArray();
    }
}
