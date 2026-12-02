using QRCoder;

namespace SamosControl.Application;

/// <summary>
/// Renders the Pix QR Code from the "copia e cola" payload. Gateways return the image in different formats
/// (PNG, SVG, with or without data URI), so generating it locally from the payload is always reliable.
/// </summary>
public static class PixQr
{
    public static string? DataUri(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload.Trim(), QRCodeGenerator.ECCLevel.M);
        return "data:image/png;base64," + Convert.ToBase64String(new PngByteQRCode(data).GetGraphic(8));
    }
}
