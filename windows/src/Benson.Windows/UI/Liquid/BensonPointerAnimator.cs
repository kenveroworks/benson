namespace Benson.Windows.UI.Liquid;

/// <summary>
/// Alive vector Benson pointer animator. Exact 1:1 port of <c>BensonPointerAnimator</c> in reference
/// liquid-ui/src/face.ts: 2nd-order damped spring physics, cursor-tracking glance bias, breathing stillness,
/// syllable-synced speaking pulses, microphone-reactive radar rings, orbital thinking sweep and tactile click taps.
/// Pure C# — no WPF types; the renderer reads the output properties each frame.
/// </summary>
public sealed class BensonPointerAnimator
{
    /// <summary>Pointer tip in the 100×100 mark viewBox (rings, ripple and orbit centre).</summary>
    public const double TipX = 28.0;
    public const double TipY = 27.0;
    /// <summary>Radius of the thinking orbit dot around the tip, in viewBox units.</summary>
    public const double OrbitRadius = 22.0;

    private struct SpringVal
    {
        public double V;
        public double Vel;
    }

    private readonly Random _random;
    private MarkMode _mode = MarkMode.Idle;
    private MarkMode _lastMode = MarkMode.Idle;
    private double _modeStartedAt;
    private double _lastNowMs;

    private SpringVal _px;
    private SpringVal _py;
    private SpringVal _rot;
    private SpringVal _scale = new() { V = 1 };
    private SpringVal _opacity = new() { V = 1 };

    private SpringVal _r1 = new() { V = 12 };
    private SpringVal _r2 = new() { V = 22 };
    private SpringVal _r3 = new() { V = 32 };
    private SpringVal _o1;
    private SpringVal _o2;
    private SpringVal _o3;

    private double _rippleR = 6;
    private double _rippleO;
    private double _orbitAngle;
    private SpringVal _orbitO;

    private double _smoothVoice;
    private double _cursorBiasX;
    private double _cursorBiasY;

    // Idle personality micro-movements (subtle, calm, never jittery)
    private double _nextGlanceAt = 2.6;
    private double _glanceUntil;
    private double _glanceX;
    private double _glanceY;
    private double _glanceRot;
    private bool _nextDoubleNod;

    // Click cycle for acting mode
    private double _lastTapPhase;
    private double _speakBeatCool;

    public BensonPointerAnimator(Random? random = null)
    {
        _random = random ?? new Random();
    }

    /// <summary>Current mark mode.</summary>
    public MarkMode Mode => _mode;

    /// <summary>Raw microphone level (0..1) fed by the snapshot; smoothed internally.</summary>
    public double VoiceLevel { get; set; }

    /// <summary>Smoothed voice envelope actually driving the rings.</summary>
    public double SmoothVoice => _smoothVoice;

    // ── Outputs (raw spring values; clamp opacity to 0..1 and radii to >= 0 when drawing) ──
    public double Px => _px.V;
    public double Py => _py.V;
    public double Rot => _rot.V;
    public double Scale => _scale.V;
    public double Opacity => _opacity.V;
    public double R1 => _r1.V;
    public double R2 => _r2.V;
    public double R3 => _r3.V;
    public double O1 => _o1.V;
    public double O2 => _o2.V;
    public double O3 => _o3.V;
    public double RippleR => _rippleR;
    public double RippleO => _rippleO;
    public double OrbitAngle => _orbitAngle;
    public double OrbitOpacity => _orbitO.V;

    /// <summary>Orbit dot x in the 100×100 viewBox: tip (28, 27) + cos(angle) * 22.</summary>
    public double OrbitDotX => TipX + Math.Cos(_orbitAngle) * OrbitRadius;
    /// <summary>Orbit dot y in the 100×100 viewBox: tip (28, 27) + sin(angle) * 22.</summary>
    public double OrbitDotY => TipY + Math.Sin(_orbitAngle) * OrbitRadius;

    /// <summary>
    /// Switches the mark mode. Entry impulses match face.ts: happy/confirming start a ripple, error kicks
    /// rotation/position, happy adds a small hop. <paramref name="nowMs"/> defaults to the last stepped frame time.
    /// </summary>
    public void SetMode(MarkMode mode, double? nowMs = null)
    {
        if (mode == _mode) return;
        _lastMode = _mode;
        _mode = mode;
        _modeStartedAt = (nowMs ?? _lastNowMs) / 1000.0;
        if (mode is MarkMode.Happy or MarkMode.Confirming)
        {
            _rippleR = 6;
            _rippleO = mode == MarkMode.Happy ? 0.58 : 0.45;
        }
        if (mode == MarkMode.Error)
        {
            _rot.Vel += 260;
            _px.Vel -= 42;
        }
        if (mode == MarkMode.Happy && _lastMode != MarkMode.Happy)
        {
            _py.Vel -= 38;
            _scale.Vel += 1.4;
        }
    }

    /// <summary>Normalized -1..1 gentle cursor look direction so the pointer subtly acknowledges the user.</summary>
    public void SetCursorBias(double nx, double ny)
    {
        _cursorBiasX = Math.Max(-1, Math.Min(1, nx));
        _cursorBiasY = Math.Max(-1, Math.Min(1, ny));
    }

    public void Step(double nowMs, double dt)
    {
        _lastNowMs = nowMs;
        double t = nowMs / 1000.0;
        double elapsed = Math.Max(0, t - _modeStartedAt);
        double h = Math.Min(dt, 0.04);

        // Smooth microphone envelope so rings feel fluid, not noisy
        double rawVoice = Math.Max(0, Math.Min(1, VoiceLevel));
        _smoothVoice += (rawVoice - _smoothVoice) * Math.Min(1, h * (rawVoice > _smoothVoice ? 16 : 7));
        double v = _smoothVoice;

        // Gentle organic targets
        double tx = 0, ty = 0, trot = 0, tscale = 1, topacity = 1;
        double tr1 = 12, tr2 = 22, tr3 = 32;
        double to1 = 0, to2 = 0, to3 = 0;
        double torbitO = 0;
        double stiffPos = 150, dampPos = 19;
        double stiffRot = 140, dampRot = 17;

        switch (_mode)
        {
            case MarkMode.Idle:
            {
                // Alive quiet breathing + occasional calm glance or subtle double-nod
                if (t > _nextGlanceAt)
                {
                    _nextDoubleNod = _random.NextDouble() < 0.25;
                    double ang = (_random.NextDouble() - 0.5) * Math.PI * 1.1;
                    double mag = 1.6 + _random.NextDouble() * 2.1;
                    _glanceX = Math.Cos(ang) * mag;
                    _glanceY = Math.Sin(ang) * mag;
                    _glanceRot = (_random.NextDouble() - 0.5) * 20;
                    _glanceUntil = t + 1.1 + _random.NextDouble() * 1.1;
                    _nextGlanceAt = _glanceUntil + 2.8 + _random.NextDouble() * 4.0;
                }
                double breathing = Math.Sin(t * 1.7);
                double drifting = Math.Sin(t * 0.85) * 0.9;
                tx = _cursorBiasX * 2.6 + drifting * 0.5;
                ty = _cursorBiasY * 2.2 + breathing * 1.2;
                trot = _cursorBiasX * 7 + _cursorBiasY * -4 + Math.Sin(t * 1.15) * 2.2;
                tscale = 1 + breathing * 0.025;
                if (t < _glanceUntil)
                {
                    if (_nextDoubleNod)
                    {
                        double nod = Math.Sin((_glanceUntil - t) * 10);
                        trot += nod * 7.5;
                        ty += Math.Max(0, nod) * 1.1;
                    }
                    else
                    {
                        tx += _glanceX;
                        ty += _glanceY;
                        trot += _glanceRot;
                    }
                }
                // Very faint breathing inner halo so it feels awake, never dead
                tr1 = 13 + breathing * 2.2;
                to1 = 0.08 + Math.Max(0, breathing) * 0.05;
                break;
            }

            case MarkMode.Curious:
            {
                // Leans subtly forward & aims gently right toward the text input
                double b = Math.Sin(t * 2.4);
                tx = 2.4 + _cursorBiasX * 1.8;
                ty = -1.2 + b * 0.9;
                trot = 16 + b * 2.2;
                tscale = 1.03 + b * 0.018;
                tr1 = 15 + b * 1.5;
                to1 = 0.2;
                break;
            }

            case MarkMode.Happy:
            {
                double b = Math.Sin(t * 5.2);
                ty = -2.2 + b * 1.2;
                trot = Math.Sin(elapsed * 7.5) * Math.Exp(-elapsed * 2.1) * 14;
                tscale = 1.06 + Math.Max(0, b) * 0.03;
                tr1 = 16 + b * 2;
                tr2 = 27 + b * 3;
                to1 = 0.28;
                to2 = 0.14;
                break;
            }

            case MarkMode.Listening:
            {
                // Calmly perks up, tip points attentively, 3 monochrome Benson rings breathe with voice
                double breath = Math.Sin(t * 2.8);
                double energy = Math.Min(1, v * 2.4);
                ty = -1.8 - energy * 1.6 + breath * 0.8;
                trot = 8 + Math.Sin(t * 1.4) * 4 + energy * 4;
                tscale = 1.03 + energy * 0.07;
                tr1 = 14 + energy * 11 + breath * 1.2;
                tr2 = 23 + energy * 17 + Math.Sin(t * 2.8 - 0.6) * 1.8;
                tr3 = 32 + energy * 22 + Math.Sin(t * 2.8 - 1.2) * 2.2;
                to1 = 0.26 + energy * 0.42;
                to2 = 0.16 + energy * 0.30;
                to3 = 0.08 + energy * 0.20;
                stiffPos = 210;
                dampPos = 20;
                break;
            }

            case MarkMode.Speaking:
            {
                // Conversational nod + syllable pulse rings radiating cleanly from the pointer tip
                double synth = 0.32 + 0.28 * Math.Sin(t * 11.5) + 0.2 * Math.Sin(t * 17.3 + 0.8);
                double energy = Math.Max(v * 2.3, synth);
                tx = Math.Sin(t * 2.2) * 1.3;
                ty = -1.2 - energy * 1.6;
                trot = Math.Sin(t * 3.1) * 7.5 * energy + 6;
                tscale = 1.0 + energy * 0.085;
                tr1 = 15 + energy * 12;
                tr2 = 25 + energy * 18;
                tr3 = 36 + energy * 20;
                to1 = 0.34 + energy * 0.35;
                to2 = 0.20 + energy * 0.24;
                to3 = 0.08 + energy * 0.15;
                _speakBeatCool -= h;
                if (energy > 0.62 && _speakBeatCool <= 0)
                {
                    _rippleR = 8;
                    _rippleO = 0.48;
                    _speakBeatCool = 0.32;
                }
                stiffPos = 240;
                dampPos = 20;
                break;
            }

            case MarkMode.Thinking:
            {
                // Smooth calm figure-8 exploration + orbiting dot around pointer tip
                double p = t * 1.45;
                tx = Math.Sin(p) * 1.45;
                ty = Math.Sin(p * 2) * 0.85;
                trot = Math.Cos(p) * 9.0 + 2.0;
                tscale = 0.98 + Math.Sin(t * 2.6) * 0.025;
                _orbitAngle += h * 2.8;
                torbitO = 0.88;
                tr1 = 19 + Math.Sin(t * 2.4) * 2.5;
                tr2 = 29 + Math.Sin(t * 2.4 - 0.8) * 2.5;
                to1 = 0.2;
                to2 = 0.09;
                stiffPos = 110;
                dampPos = 17;
                break;
            }

            case MarkMode.Acting:
            {
                // Purposeful aim -> smooth glide -> crisp tactile click press + white ripple at tip!
                double cycle = (t / 1.45) % 1;
                double aimX = Math.Sin(Math.Floor(t / 1.45) * 2.1) * 3.2;
                double aimY = Math.Cos(Math.Floor(t / 1.45) * 1.7) * 2.2 - 0.5;
                if (cycle < 0.48)
                {
                    double e = cycle / 0.48;
                    double ease = e * e * (3 - 2 * e);
                    tx = aimX * ease;
                    ty = aimY * ease;
                    trot = aimX * 2.8 * ease;
                    tscale = 1.02;
                }
                else if (cycle < 0.62)
                {
                    // Click press
                    tx = aimX - 1.1;
                    ty = aimY - 1.1;
                    trot = aimX * 2.8 - 4;
                    tscale = 0.86;
                    if (_lastTapPhase < 0.48)
                    {
                        _rippleR = 5;
                        _rippleO = 0.78;
                    }
                }
                else
                {
                    // Smooth spring recovery
                    double e = (cycle - 0.62) / 0.38;
                    double ease = 1 - Math.Pow(1 - e, 3);
                    tx = aimX * (1 - ease);
                    ty = aimY * (1 - ease);
                    trot = aimX * 2.8 * (1 - ease);
                    tscale = 0.86 + 0.14 * ease;
                }
                _lastTapPhase = cycle;
                tr1 = 15;
                to1 = 0.22;
                stiffPos = 260;
                dampPos = 21;
                break;
            }

            case MarkMode.Confirming:
            {
                // Patient attentive tilt with gentle slow radar pulse waiting for approval
                double p = (Math.Sin(t * 2.6) + 1) * 0.5;
                ty = -1.2 + Math.Sin(t * 1.3) * 1.0;
                trot = -10 + Math.Sin(t * 1.3) * 3.5;
                tscale = 1.03 + p * 0.035;
                tr1 = 15 + p * 12;
                tr2 = 25 + p * 14;
                to1 = 0.35 * (1 - p * 0.5);
                to2 = 0.18 * (1 - p * 0.6);
                break;
            }

            case MarkMode.Paused:
            {
                // Quiet resting slump, soft opacity
                ty = 2.6;
                trot = -22;
                tscale = 0.9;
                topacity = 0.48;
                break;
            }

            case MarkMode.Error:
            {
                // Subtle settled alert angle (entry impulse handles the quick head shake)
                ty = 0.5;
                trot = -6;
                tscale = 0.96;
                tr1 = 18 + Math.Sin(t * 4) * 2;
                to1 = 0.3;
                stiffRot = 240;
                dampRot = 12;
                break;
            }
        }

        // Step damped springs
        StepSpring(ref _px, tx, stiffPos, dampPos, h);
        StepSpring(ref _py, ty, stiffPos, dampPos, h);
        StepSpring(ref _rot, trot, stiffRot, dampRot, h);
        StepSpring(ref _scale, tscale, 230, 19, h);
        StepSpring(ref _opacity, topacity, 160, 22, h);
        StepSpring(ref _r1, tr1, 180, 19, h);
        StepSpring(ref _r2, tr2, 160, 19, h);
        StepSpring(ref _r3, tr3, 140, 19, h);
        StepSpring(ref _o1, to1, 150, 20, h);
        StepSpring(ref _o2, to2, 140, 20, h);
        StepSpring(ref _o3, to3, 130, 20, h);
        StepSpring(ref _orbitO, torbitO, 150, 22, h);

        // Expanding click / speech ripple
        if (_rippleO > 0.005)
        {
            _rippleR += h * 68;
            _rippleO = Math.Max(0, _rippleO - h * 1.65);
        }
    }

    private static void StepSpring(ref SpringVal s, double target, double stiff, double damp, double dt)
    {
        double a = -stiff * (s.V - target) - damp * s.Vel;
        s.Vel += a * dt;
        s.V += s.Vel * dt;
    }
}
