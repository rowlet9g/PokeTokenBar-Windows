using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PokeTokenBar.Core;
using PokeTokenBar.Platform.Windows;
using Image = System.Windows.Controls.Image;

namespace PokeTokenBar.Windows;

internal sealed class PokemonSpritePlayer : IDisposable
{
    private static readonly ConditionalWeakTable<DecodedPokemonSprite, BitmapSource[]> Rendered = new();
    private readonly Image _image;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly Stopwatch _clock = new();
    private DecodedPokemonSprite? _sprite;
    private BitmapSource[] _frames = [];
    private SpriteAnimationQuality _quality;
    private int _frame = -1;
    public bool IsAnimated => _frames.Length > 1 && _quality != SpriteAnimationQuality.Still && SystemParameters.ClientAreaAnimation;

    public PokemonSpritePlayer(Image image)
    {
        _image = image;
        _timer.Tick += Tick;
        _image.IsVisibleChanged += VisibilityChanged;
    }

    public void SetSprite(DecodedPokemonSprite? sprite, SpriteAnimationQuality quality)
    {
        if (!ReferenceEquals(_sprite, sprite))
        {
            _sprite = sprite;
            _frames = sprite is null ? [] : Rendered.GetValue(sprite, Render);
            _frame = -1;
            _clock.Reset();
            _image.Source = _frames.FirstOrDefault();
        }
        SetQuality(quality);
    }

    public void SetQuality(SpriteAnimationQuality quality)
    {
        _quality = quality;
        _timer.Interval = SpriteAnimationTiming.FrameInterval(quality);
        UpdatePlayback();
    }

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdatePlayback();

    private void UpdatePlayback()
    {
        if (IsAnimated && _image.IsVisible)
        {
            _clock.Start();
            _timer.Start();
            Tick(this, EventArgs.Empty);
        }
        else
        {
            _timer.Stop();
            _clock.Stop();
            if (!IsAnimated && _frames.Length > 0) { _frame = 0; _image.Source = _frames[0]; }
        }
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (_sprite is null) return;
        var index = _sprite.FrameAt(_clock.Elapsed);
        if (index == _frame) return;
        _frame = index;
        _image.Source = _frames[index];
    }

    private static BitmapSource[] Render(DecodedPokemonSprite sprite) => sprite.Frames.Select(frame =>
    {
        var source = BitmapSource.Create(sprite.Width, sprite.Height, 96, 96, PixelFormats.Bgra32, null,
            frame.BgraPixels, sprite.Width * 4);
        source.Freeze();
        var bounds = sprite.VisibleBounds;
        var crop = new CroppedBitmap(source, new Int32Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        crop.Freeze();
        return (BitmapSource)crop;
    }).ToArray();

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= Tick;
        _image.IsVisibleChanged -= VisibilityChanged;
        _sprite = null;
        _frames = [];
    }
}
