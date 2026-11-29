using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Twinput.Mcp;

internal sealed record Screenshot(byte[] Jpeg, int DeviceWidth, int DeviceHeight, int ImageWidth, int ImageHeight, double Scale, double BlackFraction);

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
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var p = new EncoderParameters(1);
        p.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 1, 100));
        using var ms = new MemoryStream();
        dst.Save(ms, codec, p);
        return new Screenshot(ms.ToArray(), w, h, iw, ih, scale, black);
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
