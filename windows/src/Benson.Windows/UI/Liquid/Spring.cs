namespace Benson.Windows.UI.Liquid;

/// <summary>
/// Damped spring: x'' = -k (x - target) - d x' (semi-implicit Euler, 240 Hz fixed sub-steps).
/// Exact port of <c>Spring</c> in reference liquid-ui/src/spring.ts.
/// </summary>
public sealed class Spring
{
    private const double FixedStep = 1.0 / 240.0;

    public double Value { get; set; }
    public double Target { get; set; }
    public double Velocity { get; set; }
    public double Stiffness { get; set; }
    public double Damping { get; set; }

    public Spring(double value, double stiffness = 300, double damping = 26)
    {
        Value = value;
        Target = value;
        Stiffness = stiffness;
        Damping = damping;
    }

    public Spring To(double target, double? stiffness = null, double? damping = null)
    {
        Target = target;
        if (stiffness.HasValue) Stiffness = stiffness.Value;
        if (damping.HasValue) Damping = damping.Value;
        return this;
    }

    public Spring Set(double v)
    {
        Value = v;
        Target = v;
        Velocity = 0;
        return this;
    }

    public void Step(double dt)
    {
        double t = dt;
        while (t > 1e-6)
        {
            double s = Math.Min(FixedStep, t);
            double a = -Stiffness * (Value - Target) - Damping * Velocity;
            Velocity += a * s;
            Value += Velocity * s;
            t -= s;
        }
    }

    public bool Settled(double eps = 0.05) =>
        Math.Abs(Value - Target) < eps && Math.Abs(Velocity) < eps * 10;
}

/// <summary>Two independent springs for x/y (port of <c>Spring2</c> in spring.ts).</summary>
public sealed class Spring2
{
    public Spring X { get; }
    public Spring Y { get; }

    public Spring2(double x, double y, double stiffness = 300, double damping = 26)
    {
        X = new Spring(x, stiffness, damping);
        Y = new Spring(y, stiffness, damping);
    }

    public Spring2 To(double x, double y, double? stiffness = null, double? damping = null)
    {
        X.To(x, stiffness, damping);
        Y.To(y, stiffness, damping);
        return this;
    }

    public Spring2 Set(double x, double y)
    {
        X.Set(x);
        Y.Set(y);
        return this;
    }

    public void Step(double dt)
    {
        X.Step(dt);
        Y.Step(dt);
    }

    public bool Settled(double eps = 0.05) => X.Settled(eps) && Y.Settled(eps);
}
