using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PokeTokenBar.Platform.Windows;

public sealed record PokemonSpriteFrame(byte[] BgraPixels, int DurationMilliseconds);

/// <summary>Fully composited GIF frames, shared by home, floating pet and tray.</summary>
public sealed class DecodedPokemonSprite
{
    public int Width { get; }
    public int Height { get; }
    public Rectangle VisibleBounds { get; }
    public IReadOnlyList<PokemonSpriteFrame> Frames { get; }
    public int DurationMilliseconds { get; }

    private DecodedPokemonSprite(int width, int height, Rectangle bounds, PokemonSpriteFrame[] frames)
    {
        Width = width;
        Height = height;
        VisibleBounds = bounds;
        Frames = frames;
        DurationMilliseconds = frames.Sum(frame => frame.DurationMilliseconds);
    }

    // Select by elapsed time instead of advancing one frame per tick: the FPS
    // limit saves redraws without stretching the GIF's original loop duration.
    public int FrameAt(TimeSpan elapsed)
    {
        var time = Math.Max(0, elapsed.TotalMilliseconds) % DurationMilliseconds;
        for (var i = 0; i < Frames.Count; i++)
        {
            time -= Frames[i].DurationMilliseconds;
            if (time < 0) return i;
        }
        return 0;
    }

    public static DecodedPokemonSprite Decode(byte[] bytes)
    {
        if (bytes.Length > 4_194_304) throw new InvalidDataException("Sprite exceeds the encoded size limit.");
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            var width = image.Width;
            var height = image.Height;
            var timed = image.FrameDimensionsList.Contains(FrameDimension.Time.Guid);
            var count = timed ? image.GetFrameCount(FrameDimension.Time) : 1;
            if (width is < 1 or > 512 || height is < 1 or > 512 || count is < 1 or > 256
                || (long)width * height * 4 * count > 33_554_432)
                throw new InvalidDataException("Sprite exceeds the decoded size limit.");
            var delays = timed && image.PropertyIdList.Contains(0x5100) ? image.GetPropertyItem(0x5100)?.Value : null;
            var frames = new PokemonSpriteFrame[count];
            var left = width; var top = height; var right = -1; var bottom = -1;
            using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            for (var index = 0; index < count; index++)
            {
                // GDI+ resolves the GIF's partial-frame offsets and disposal modes.
                if (timed) image.SelectActiveFrame(FrameDimension.Time, index);
                graphics.Clear(Color.Transparent);
                graphics.DrawImageUnscaled(image, 0, 0);
                var pixels = new byte[width * height * 4];
                var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (var y = 0; y < height; y++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * width * 4, width * 4);
                }
                finally { bitmap.UnlockBits(data); }
                for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                        if (pixels[(y * width + x) * 4 + 3] > 0)
                        {
                            left = Math.Min(left, x); right = Math.Max(right, x);
                            top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                        }
                var delay = delays is not null && delays.Length >= (index + 1) * 4
                    ? BinaryPrimitives.ReadUInt32LittleEndian(delays.AsSpan(index * 4, 4)) : 10;
                frames[index] = new(pixels, delay < 2 ? 100 : (int)Math.Min(10_000UL, (ulong)delay * 10));
            }
            if (right < left) throw new InvalidDataException("Sprite has no visible pixels.");
            // One union crop for the whole animation: neither size nor position
            // jumps as limbs move, and transparent padding remains click-through.
            return new(width, height, Rectangle.FromLTRB(left, top, right + 1, bottom + 1), frames);
        }
        catch (Exception error) when (error is ArgumentException or ExternalException or OutOfMemoryException)
        {
            throw new InvalidDataException("Sprite could not be decoded.", error);
        }
    }
}
