$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class AgentSessionMonitorIconBuilder
{
    private static GraphicsPath RoundedRectangle(float x, float y, float width, float height, float radius)
    {
        var path = new GraphicsPath();
        float diameter = radius * 2;
        path.AddArc(x, y, diameter, diameter, 180, 90);
        path.AddArc(x + width - diameter, y, diameter, diameter, 270, 90);
        path.AddArc(x + width - diameter, y + height - diameter, diameter, diameter, 0, 90);
        path.AddArc(x, y + height - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Bitmap Render(int size)
    {
        using (var canvas = new Bitmap(size * 4, size * 4, PixelFormat.Format32bppArgb))
        {
            using (var graphics = Graphics.FromImage(canvas))
            using (var background = new SolidBrush(Color.FromArgb(13, 23, 38)))
            using (var accent = new SolidBrush(Color.FromArgb(77, 222, 193)))
            using (var white = new SolidBrush(Color.FromArgb(229, 239, 248)))
            using (var tile = RoundedRectangle(1, 1, 62, 62, 14))
            using (var bubble = RoundedRectangle(10, 12, 44, 34, 8))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.ScaleTransform(size / 16f, size / 16f);
                graphics.FillPath(background, tile);
                graphics.FillPolygon(accent, new[] { new PointF(16, 40), new PointF(16, 54), new PointF(33, 41) });
                graphics.FillPath(accent, bubble);
                graphics.FillRectangle(background, 19, 29, 6, 9);
                graphics.FillRectangle(background, 29, 23, 6, 15);
                graphics.FillRectangle(background, 39, 18, 6, 20);
                graphics.FillEllipse(background, 42, 42, 20, 20);
                graphics.FillEllipse(white, 46, 46, 12, 12);
                graphics.FillEllipse(accent, 49, 49, 6, 6);
            }
            var result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(result))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(canvas, new Rectangle(0, 0, size, size));
            }
            return result;
        }
    }

    public static void Generate(string directory)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var images = new List<byte[]>();
        foreach (int size in sizes)
        {
            using (var bitmap = Render(size))
            using (var stream = new MemoryStream())
            {
                bitmap.Save(stream, ImageFormat.Png);
                images.Add(stream.ToArray());
                if (size == 256)
                    bitmap.Save(Path.Combine(directory, "agent-session-monitor.png"), ImageFormat.Png);
            }
        }
        using (var writer = new BinaryWriter(File.Create(Path.Combine(directory, "agent-session-monitor.ico"))))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int index = 0; index < sizes.Length; index++)
            {
                writer.Write((byte)(sizes[index] == 256 ? 0 : sizes[index]));
                writer.Write((byte)(sizes[index] == 256 ? 0 : sizes[index]));
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(images[index].Length);
                writer.Write(offset);
                offset += images[index].Length;
            }
            foreach (byte[] image in images)
                writer.Write(image);
        }
    }
}
'@
[AgentSessionMonitorIconBuilder]::Generate($PSScriptRoot)
Write-Output 'Generated agent-session-monitor.ico (16-256 px) and its PNG preview.'
