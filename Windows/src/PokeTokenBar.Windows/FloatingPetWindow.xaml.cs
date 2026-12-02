using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using PokeTokenBar.Core;
using PokeTokenBar.Platform.Windows;

namespace PokeTokenBar.Windows;

public partial class FloatingPetWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private bool _positionInitialized;
    private bool _applyingPosition;
    private bool _dragging;
    private readonly PokemonSpritePlayer _spritePlayer;
    private SpriteAnimationQuality _animationQuality;
    private string _tooltip = string.Empty;
    private readonly PettingDetector _petting = new();
    private readonly System.Windows.Threading.DispatcherTimer _heartTimer = new()
        { Interval = TimeSpan.FromMilliseconds(1800) };
    private readonly System.Windows.Threading.DispatcherTimer _prayerTimer = new()
        { Interval = TimeSpan.FromMilliseconds(750) };
    private readonly System.Windows.Threading.DispatcherTimer _alertTimer = new()
        { Interval = TimeSpan.FromSeconds(6) };

    public FloatingPetWindow()
    {
        InitializeComponent();
        _spritePlayer = new PokemonSpritePlayer(PetImage);
        StartIdleAnimation();
        _alertTimer.Tick += (_, _) => { LimitAlertPopup.IsOpen = false; _alertTimer.Stop(); };
        _heartTimer.Tick += (_, _) => HideHearts();
        _prayerTimer.Tick += (_, _) => HidePrayer();
        IsVisibleChanged += (_, _) =>
        {
            StartIdleAnimation();
            if (!IsVisible) ClearInteractions();
        };
        Closed += (_, _) => { ClearInteractions(); _spritePlayer.Dispose(); };
    }

    public void ShowLimitAlert(string text)
    {
        if (!IsVisible) return;
        HideHearts();
        HidePrayer();
        LimitAlertText.Text = text;
        LimitAlertPopup.IsOpen = true;
        _alertTimer.Stop();
        _alertTimer.Start();
    }

    public event EventHandler? OpenRequested;
    public event EventHandler? PrayRequested;

    public event EventHandler? HideRequested;

    public event Action<double, double>? PositionChanged;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        var style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        SetWindowLongPtr(
            handle,
            GwlExStyle,
            new IntPtr(style | WsExNoActivate | WsExToolWindow));
    }

    public void ApplySettings(AppSettings settings)
    {
        _animationQuality = settings.AnimationQuality;
        _spritePlayer.SetQuality(_animationQuality);
        StartIdleAnimation();
        var visualSize = settings.FloatingPetSize;
        Width = visualSize + 16;
        Height = visualSize + 16;

        if (!_positionInitialized)
        {
            _applyingPosition = true;
            try
            {
                if (settings.FloatingPetLeft is { } left
                    && settings.FloatingPetTop is { } top)
                {
                    Left = left;
                    Top = top;
                }
                else
                {
                    var workArea = SystemParameters.WorkArea;
                    Left = workArea.Right - Width - 24;
                    Top = workArea.Bottom - Height - 24;
                }

                KeepInsideVisibleWorkArea();
                _positionInitialized = true;
            }
            finally
            {
                _applyingPosition = false;
            }
        }
        else
        {
            KeepInsideVisibleWorkArea();
        }

        if (settings.FloatingPetEnabled)
        {
            if (!IsVisible)
            {
                Show();
            }
        }
        else
        {
            Hide();
        }
    }

    public void UpdateCompanionState(bool hasActivePokemon, string tooltip)
    {
        _tooltip = tooltip;
        if (!PetHeartPopup.IsOpen && !PrayerPopup.IsOpen) ToolTip = tooltip;
        if (!hasActivePokemon)
        {
            _spritePlayer.SetSprite(null, _animationQuality);
            PetImage.Visibility = Visibility.Collapsed;
            EggVisual.Visibility = Visibility.Visible;
            FallbackText.Visibility = Visibility.Collapsed;
            return;
        }

        EggVisual.Visibility = Visibility.Collapsed;
        HidePrayer();
        PetImage.Visibility = PetImage.Source is null ? Visibility.Collapsed : Visibility.Visible;
        FallbackText.Visibility = PetImage.Source is null ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetPokemonSprite(byte[]? spriteBytes)
        => SetPokemonAnimation(spriteBytes is null ? null : DecodedPokemonSprite.Decode(spriteBytes));

    public void SetPokemonAnimation(DecodedPokemonSprite? sprite)
    {
        _spritePlayer.SetSprite(sprite, _animationQuality);
        StartIdleAnimation();
        if (sprite is null)
        {
            PetImage.Visibility = Visibility.Collapsed;
            FallbackText.Visibility = EggVisual.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        PetImage.Visibility = Visibility.Visible;
        FallbackText.Visibility = Visibility.Collapsed;
    }

    private void PetHitSurface_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var startLeft = Left;
        var startTop = Top;
        _petting.Reset();
        HideHearts();
        _dragging = true;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            return;
        }
        finally { _dragging = false; }

        KeepInsideVisibleWorkArea();
        if (FloatingPetInteraction.IsClick(startLeft, startTop, Left, Top))
        {
            if (EggVisual.Visibility == Visibility.Visible) PrayRequested?.Invoke(this, EventArgs.Empty);
            else OpenRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (!_applyingPosition)
        {
            PositionChanged?.Invoke(Left, Top);
        }
    }

    private void PetHitSurface_OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragging || e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed)
        {
            _petting.Reset();
            return;
        }
        var seconds = (double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;
        if (_petting.Feed(e.GetPosition(PetHitSurface).X, seconds, Math.Max(5, (Width - 16) * 0.1))
            && !LimitAlertPopup.IsOpen)
            ShowHearts();
    }

    private void ShowHearts()
    {
        if (!IsVisible || LimitAlertPopup.IsOpen) return;
        HidePrayer();
        ToolTip = null;
        PetHeartPopup.IsOpen = true;
        _heartTimer.Stop();
        _heartTimer.Start();
    }

    private void PetHitSurface_OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => _petting.Reset();

    private void PetHeartPopup_OnOpened(object? sender, EventArgs e)
        => MakePopupClickThrough(PetHeartArt);

    private void PrayerPopup_OnOpened(object? sender, EventArgs e)
        => MakePopupClickThrough(PrayerArt);

    private static void MakePopupClickThrough(Visual visual)
    {
        // The decorative bubble must never steal activation or clicks from another app.
        if (PresentationSource.FromVisual(visual) is HwndSource source)
        {
            var style = GetWindowLongPtr(source.Handle, GwlExStyle).ToInt64();
            SetWindowLongPtr(source.Handle, GwlExStyle, new IntPtr(style | WsExNoActivate | WsExToolWindow | 0x20));
        }
    }

    public void ShowPrayer(long count)
    {
        if (!IsVisible || EggVisual.Visibility != Visibility.Visible) return;
        if (SystemParameters.ClientAreaAnimation)
        {
            var rotate = new RotateTransform();
            EggVisual.RenderTransformOrigin = new System.Windows.Point(.5, .75);
            EggVisual.RenderTransform = rotate;
            var wobble = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(500) };
            foreach (var (milliseconds, angle) in new[] { (0, 0d), (100, -8d), (200, 8d), (320, -4d), (500, 0d) })
                wobble.KeyFrames.Add(new EasingDoubleKeyFrame(angle, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(milliseconds))));
            rotate.BeginAnimation(RotateTransform.AngleProperty, wobble);
        }
        if (LimitAlertPopup.IsOpen) return;
        HideHearts();
        ToolTip = null;
        PrayerCountText.Text = $"기도 {count:N0}회";
        PrayerPopup.IsOpen = true;
        if (SystemParameters.ClientAreaAnimation)
        {
            PrayerRise.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, -20, TimeSpan.FromMilliseconds(750)));
            PrayerParticle.BeginAnimation(OpacityProperty,
                new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(750)));
        }
        _prayerTimer.Stop();
        _prayerTimer.Start();
    }

    private void HidePrayer()
    {
        _prayerTimer.Stop();
        PrayerPopup.IsOpen = false;
        PrayerParticle.BeginAnimation(OpacityProperty, null);
        PrayerRise.BeginAnimation(TranslateTransform.YProperty, null);
        if (!PetHeartPopup.IsOpen) ToolTip = _tooltip;
    }

    private void HideHearts()
    {
        _heartTimer.Stop();
        PetHeartPopup.IsOpen = false;
        ToolTip = _tooltip;
    }

    private void ClearInteractions()
    {
        _petting.Reset();
        HideHearts();
        HidePrayer();
        _alertTimer.Stop();
        LimitAlertPopup.IsOpen = false;
    }

    private void PetHitSurface_OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ClearInteractions();
        var menu = new System.Windows.Controls.ContextMenu();
        var open = new System.Windows.Controls.MenuItem { Header = "열기" };
        open.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        var hide = new System.Windows.Controls.MenuItem { Header = "플로팅 펫 끄기" };
        hide.Click += (_, _) => HideRequested?.Invoke(this, EventArgs.Empty);
        menu.Items.Add(hide);
        menu.PlacementTarget = PetHitSurface;
        menu.IsOpen = true;
    }

    private void KeepInsideVisibleWorkArea()
    {
        var workArea = CurrentWorkAreaInDips();
        var position = FloatingPetInteraction.ClampToWorkArea(
            Left,
            Top,
            Width,
            Height,
            new FloatingPetBounds(workArea.Left, workArea.Top, workArea.Right, workArea.Bottom));
        Left = position.Left;
        Top = position.Top;
    }

    private Rect CurrentWorkAreaInDips()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero
            || PresentationSource.FromVisual(this)?.CompositionTarget is not { } composition)
        {
            return SystemParameters.WorkArea;
        }

        var pixels = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var topLeft = composition.TransformFromDevice.Transform(
            new System.Windows.Point(pixels.Left, pixels.Top));
        var bottomRight = composition.TransformFromDevice.Transform(
            new System.Windows.Point(pixels.Right, pixels.Bottom));
        return new Rect(topLeft, bottomRight);
    }

    private void StartIdleAnimation()
    {
        if (PetVisualRoot.RenderTransform is TranslateTransform previous)
        {
            previous.BeginAnimation(TranslateTransform.YProperty, null);
            previous.Y = 0;
        }
        if (!IsVisible || !SystemParameters.ClientAreaAnimation || _spritePlayer.IsAnimated
            || _animationQuality == SpriteAnimationQuality.Still)
        {
            return;
        }

        var transform = new TranslateTransform();
        PetVisualRoot.RenderTransform = transform;
        var bob = new DoubleAnimation(-3, 3, TimeSpan.FromMilliseconds(1_400))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        transform.BeginAnimation(TranslateTransform.YProperty, bob);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr newValue);
}
