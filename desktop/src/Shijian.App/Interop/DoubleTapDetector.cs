namespace Shijian.App.Interop;

/// <summary>
/// The double-tap rule, kept separate from the keyboard plumbing so it can be tested.
/// Taps are compared press-to-press, like a mouse double-click, so how long Alt is held
/// does not eat into the window.
/// </summary>
internal sealed class DoubleTapDetector
{
    private long _lastPressAt;

    public DoubleTapDetector(long windowMs)
    {
        WindowMs = windowMs;
    }

    public long WindowMs { get; }

    /// <summary>Reports a completed tap; true when it completes a double tap.</summary>
    public bool Tap(long pressAt, bool chorded)
    {
        if (chorded)
        {
            // A chord interrupts the gesture; it must not pair with an older tap.
            _lastPressAt = 0;
            return false;
        }

        if (_lastPressAt != 0 && pressAt - _lastPressAt <= WindowMs)
        {
            _lastPressAt = 0;
            return true;
        }

        _lastPressAt = pressAt;
        return false;
    }
}
