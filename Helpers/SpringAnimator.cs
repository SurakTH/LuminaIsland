using System.Windows.Media;

namespace LuminaIsland.Helpers;

public sealed class SpringAnimator
{
    private const double Stiffness = 290.0;
    private const double Damping = 25.0;

    private double _w, _h, _r;
    private double _vw, _vh, _vr;
    private double _tw, _th, _tr;
    private DateTime _lastTickUtc;
    private bool _running;
    private readonly Action<double, double, double> _onFrame;

    public SpringAnimator(double initialW, double initialH, double initialR, Action<double, double, double> onFrame)
    {
        _w = _tw = initialW;
        _h = _th = initialH;
        _r = _tr = initialR;
        _onFrame = onFrame;
    }

    public void SetTarget(double targetW, double targetH, double targetR)
    {
        _tw = targetW;
        _th = targetH;
        _tr = targetR;
        if (!_running)
        {
            _running = true;
            _lastTickUtc = DateTime.UtcNow;
            CompositionTarget.Rendering += OnRendering;
        }
    }

    public void SnapTo(double w, double h, double r)
    {
        Stop();
        _w = _tw = w;
        _h = _th = h;
        _r = _tr = r;
        _vw = _vh = _vr = 0;
        _onFrame(_w, _h, _r);
    }

    public void Stop()
    {
        if (_running)
        {
            _running = false;
            CompositionTarget.Rendering -= OnRendering;
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        double dt = Math.Clamp((now - _lastTickUtc).TotalSeconds, 0.001, 0.033);
        _lastTickUtc = now;

        Step(ref _w, ref _vw, _tw, dt);
        Step(ref _h, ref _vh, _th, dt);
        Step(ref _r, ref _vr, _tr, dt);

        _onFrame(Math.Max(1, _w), Math.Max(1, _h), Math.Max(0, _r));

        bool settled =
            Math.Abs(_w - _tw) < 0.15 && Math.Abs(_vw) < 0.5 &&
            Math.Abs(_h - _th) < 0.15 && Math.Abs(_vh) < 0.5 &&
            Math.Abs(_r - _tr) < 0.15 && Math.Abs(_vr) < 0.5;

        if (settled)
        {
            _w = _tw; _h = _th; _r = _tr;
            _vw = _vh = _vr = 0;
            _onFrame(_w, _h, _r);
            Stop();
        }
    }

    private static void Step(ref double x, ref double v, double target, double dt)
    {
        double force = (target - x) * Stiffness - v * Damping;
        v += force * dt;
        x += v * dt;
    }
}
