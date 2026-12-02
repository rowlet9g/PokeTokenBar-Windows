namespace PokeTokenBar.Core;

/// <summary>Recognizes intentional lateral strokes, not jitter, drifting or dragging.</summary>
public sealed class PettingDetector
{
    public const int RequiredReversals = 3;
    public const double WindowSeconds = 1.2;
    private int _direction;
    private double _extremeX;
    private double? _lastTime;
    private readonly Queue<double> _reversals = new();

    public void Reset()
    {
        _direction = 0;
        _extremeX = 0;
        _lastTime = null;
        _reversals.Clear();
    }

    public bool Feed(double x, double seconds, double minimumStroke)
    {
        if (!double.IsFinite(x) || !double.IsFinite(seconds) || !double.IsFinite(minimumStroke) || minimumStroke <= 0)
        {
            Reset();
            return false;
        }
        if (_lastTime is not { } previous || seconds < previous || seconds - previous > WindowSeconds)
        {
            Reset();
            _lastTime = seconds;
            _extremeX = x;
            return false;
        }
        _lastTime = seconds;
        while (_reversals.TryPeek(out var oldest) && seconds - oldest > WindowSeconds) _reversals.Dequeue();
        if (_direction == 0)
        {
            if (Math.Abs(x - _extremeX) >= minimumStroke)
            {
                _direction = x > _extremeX ? 1 : -1;
                _extremeX = x;
            }
            return false;
        }
        if ((x - _extremeX) * _direction > 0)
        {
            _extremeX = x;
            return false;
        }
        if ((_extremeX - x) * _direction < minimumStroke) return false;
        _direction = -_direction;
        _extremeX = x;
        _reversals.Enqueue(seconds);
        return _reversals.Count >= RequiredReversals;
    }
}
