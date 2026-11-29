using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Twinput.Mcp;

internal sealed record Screenshot(byte[] Jpeg, int DeviceWidth, int DeviceHeight, int ImageWidth, int ImageHeight, double Scale, double BlackFraction, byte[] Fingerprint);

/// <summary>Turns the PNG from `screencap -p` into a smaller JPEG for the model.</summary>
internal static class ScreenImage
{
    public static Screenshot FromPng(byte[] png, int maxSide, int quality)
    {
        using var src = new Bitmap(new MemoryStream(png));
        int w = src.Width, h = src.Height;
        double scale = Scaling.ScaleFor(w, h, maxSide);
        var (iw, ih) = Scaling.ImageSize(w, h, scale);
        using var dst = new Bitmap(iw, ih, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, 0, 0, iw, ih);
        }
        double black = BlackFraction(dst);
        byte[] fingerprint = Fingerprint(dst);
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var p = new EncoderParameters(1);
        p.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 1, 100));
        using var ms = new MemoryStream();
        dst.Save(ms, codec, p);
        return new Screenshot(ms.ToArray(), w, h, iw, ih, scale, black, fingerprint);
    }

    public const int FingerprintSide = 32;

    /// <summary>32x32 grayscale thumbnail, used to tell when the screen stopped changing.</summary>
    private static byte[] Fingerprint(Bitmap bmp)
    {
        using var small = new Bitmap(FingerprintSide, FingerprintSide, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(bmp, 0, 0, FingerprintSide, FingerprintSide);
        }
        var result = new byte[FingerprintSide * FingerprintSide];
        var data = small.LockBits(new Rectangle(0, 0, FingerprintSide, FingerprintSide), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[data.Stride];
            for (int y = 0; y < FingerprintSide; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, data.Stride);
                for (int x = 0; x < FingerprintSide; x++)
                    result[y * FingerprintSide + x] = (byte)((row[x * 3] * 11 + row[x * 3 + 1] * 59 + row[x * 3 + 2] * 30) / 100);
            }
        }
        finally { small.UnlockBits(data); }
        return result;
    }

    /// <summary>Share of fingerprint cells whose brightness differs by more than 16 (0 = same picture).</summary>
    public static double Difference(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return 1;
        int changed = 0;
        for (int i = 0; i < a.Length; i++)
            if (Math.Abs(a[i] - b[i]) > 16) changed++;
        return changed / (double)a.Length;
    }

    /// <summary>Share of near-black pixels (all channels below 12), sampled on a grid.</summary>
    private static double BlackFraction(Bitmap bmp)
    {
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[data.Stride];
            int samples = 0, dark = 0;
            for (int y = 0; y < bmp.Height; y += 4)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, data.Stride);
                for (int x = 0; x < bmp.Width; x += 4)
                {
                    int i = x * 3;
                    samples++;
                    if (row[i] < 12 && row[i + 1] < 12 && row[i + 2] < 12) dark++;
                }
            }
            return samples == 0 ? 0 : dark / (double)samples;
        }
        finally { bmp.UnlockBits(data); }
    }
}
