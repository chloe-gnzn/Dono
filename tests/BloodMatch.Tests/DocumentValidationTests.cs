using System.Text;
using BloodMatch.Web.Services;
using Xunit;

namespace BloodMatch.Tests;

public sealed class DocumentValidationTests
{
    [Fact]
    public void ValidJpegBytes_PassMagicByteValidation()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];
        var result = DocumentService.ValidateDocument(jpeg, "hospital-form.jpg");

        Assert.True(result.IsValid);
        Assert.Equal("image/jpeg", result.DetectedMimeType);
        Assert.Equal(".jpg", result.NormalizedExtension);
    }

    [Fact]
    public void ValidPdfBytes_PassMagicByteValidation()
    {
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n");
        var result = DocumentService.ValidateDocument(pdf, "slip.pdf");

        Assert.True(result.IsValid);
        Assert.Equal("application/pdf", result.DetectedMimeType);
    }

    [Fact]
    public void SpoofedExecutableNamedAsJpg_IsRejected()
    {
        var exe = Encoding.ASCII.GetBytes("MZ\x90\x00This is not a JPEG image");
        var result = DocumentService.ValidateDocument(exe, "fake.jpg");

        Assert.False(result.IsValid);
        Assert.NotNull(result.ErrorMessage);
    }

    [Fact]
    public void MismatchedExtensionAndMagicBytes_IsRejected()
    {
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n");
        var result = DocumentService.ValidateDocument(pdf, "not-actually-png.png");

        Assert.False(result.IsValid);
    }

    [Fact]
    public void FileAbove5MbCap_IsRejected()
    {
        var oversized = new byte[DocumentService.MaxFileSizeBytes + 1];
        oversized[0] = 0xFF;
        oversized[1] = 0xD8;
        oversized[2] = 0xFF;

        var result = DocumentService.ValidateDocument(oversized, "big.jpg");

        Assert.False(result.IsValid);
    }
}
