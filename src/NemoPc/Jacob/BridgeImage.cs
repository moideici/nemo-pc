using System.Drawing;
using System.Drawing.Imaging;
using NemoPc.Core.Ai;
using NemoPc.Core.Homework.Bridge;

namespace NemoPc.Jacob;

/// <summary>Réduit une image pour le pont : en JPEG, de plus en plus petite jusqu'à tenir sous la borne du transport. Null si elle est illisible.</summary>
internal static class BridgeImage
{
    private static readonly (int MaxEdge, long Quality)[] Steps = [(1568, 80), (1568, 65), (1280, 65), (1024, 60), (800, 55)];

    public static ImagePart? Shrink(ImagePart original)
    {
        try
        {
            using var input = new MemoryStream(Convert.FromBase64String(original.Base64));
            using var source = new Bitmap(input);
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            foreach (var (maxEdge, quality) in Steps)
            {
                var scale = Math.Min(1.0, (double)maxEdge / Math.Max(source.Width, source.Height));
                using var scaled = new Bitmap(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)), PixelFormat.Format24bppRgb);
                using (var graphics = Graphics.FromImage(scaled))
                {
                    graphics.Clear(Color.White); // le JPEG n'a pas de transparence
                    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(source, 0, 0, scaled.Width, scaled.Height);
                }
                using var parameters = new EncoderParameters(1);
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                using var output = new MemoryStream();
                scaled.Save(output, codec, parameters);
                var base64 = Convert.ToBase64String(output.ToArray());
                if (base64.Length <= PcBridgeProtocol.MaxImageChars) return new ImagePart("image/jpeg", base64);
            }
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or System.Runtime.InteropServices.ExternalException)
        {
            Log.Warn("Jacob : image non réduite pour le pont : " + ex.Message);
            return null;
        }
    }
}
