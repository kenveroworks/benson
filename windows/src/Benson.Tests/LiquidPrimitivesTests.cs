using System.Reflection;
using System.Windows;
using System.Windows.Media;
using Benson.Windows.UI.Liquid;
using NUnit.Framework;
using WpfColor = System.Windows.Media.Color;

namespace Benson.Tests;

[TestFixture]
public sealed class LiquidPrimitivesTests
{
    // ── Spring ──────────────────────────────────────────────────────────────

    [Test]
    public void SpringConvergesAndSettles()
    {
        var spring = new Spring(0, 300, 26);
        spring.To(100);
        for (int i = 0; i < 240; i++) spring.Step(1.0 / 60.0);
        Assert.That(spring.Value, Is.EqualTo(100).Within(0.05));
        Assert.That(spring.Settled(), Is.True);
    }

    [Test]
    public void SpringSubstepsAreStableWithLargeDt()
    {
        var spring = new Spring(0, 300, 26).To(100);
        spring.Step(1.0);
        Assert.That(double.IsFinite(spring.Value), Is.True);
        Assert.That(double.IsFinite(spring.Velocity), Is.True);
        Assert.That(spring.Value, Is.EqualTo(100).Within(1.0));
        Assert.That(spring.Settled(0.5), Is.True);
    }

    [Test]
    public void SpringSetSnapsAndClearsVelocity()
    {
        var spring = new Spring(0).To(50);
        spring.Step(0.05);
        spring.Set(12);
        Assert.That(spring.Value, Is.EqualTo(12));
        Assert.That(spring.Target, Is.EqualTo(12));
        Assert.That(spring.Velocity, Is.EqualTo(0));
        spring.Step(0.1);
        Assert.That(spring.Value, Is.EqualTo(12));
    }

    [Test]
    public void SpringToUpdatesTuningOnlyWhenGiven()
    {
        var spring = new Spring(0, 300, 26);
        spring.To(10, 235, 19);
        Assert.That(spring.Stiffness, Is.EqualTo(235));
        Assert.That(spring.Damping, Is.EqualTo(19));
        spring.To(20);
        Assert.That(spring.Stiffness, Is.EqualTo(235));
        Assert.That(spring.Damping, Is.EqualTo(19));
        Assert.That(spring.Target, Is.EqualTo(20));
    }

    [Test]
    public void Spring2MovesBothAxesAndSettles()
    {
        var s = new Spring2(0, 0, 300, 24);
        s.To(100, -50, 235, 19);
        for (int i = 0; i < 300; i++) s.Step(1.0 / 60.0);
        Assert.That(s.X.Value, Is.EqualTo(100).Within(0.05));
        Assert.That(s.Y.Value, Is.EqualTo(-50).Within(0.05));
        Assert.That(s.Settled(), Is.True);
        s.Set(5, 6);
        Assert.That(s.X.Value, Is.EqualTo(5));
        Assert.That(s.Y.Value, Is.EqualTo(6));
        Assert.That(s.Settled(0.001), Is.True);
    }

    // ── BensonPointerAnimator ───────────────────────────────────────────────

    [Test]
    public void EveryModeStepsWithoutNaNOrInfinity([Values] MarkMode mode)
    {
        var animator = new BensonPointerAnimator(new Random(7));
        animator.SetMode(mode, 0);
        animator.VoiceLevel = 0.7;
        animator.SetCursorBias(0.5, -0.4);
        double now = 0;
        for (int i = 0; i < 240; i++)
        {
            now += 1000.0 / 60.0;
            animator.Step(now, 1.0 / 60.0);
            AssertFinite(animator, mode);
        }
    }

    [Test]
    public void ThinkingAdvancesOrbitAndRaisesOrbitOpacity()
    {
        var animator = new BensonPointerAnimator(new Random(1));
        animator.SetMode(MarkMode.Thinking, 0);
        double now = 0;
        for (int i = 0; i < 90; i++)
        {
            now += 1000.0 / 60.0;
            animator.Step(now, 1.0 / 60.0);
        }
        Assert.That(animator.OrbitAngle, Is.GreaterThan(1.0));
        Assert.That(animator.OrbitOpacity, Is.GreaterThan(0.5));
        Assert.That(animator.OrbitDotX, Is.Not.EqualTo(BensonPointerAnimator.TipX));
        double dx = animator.OrbitDotX - BensonPointerAnimator.TipX;
        double dy = animator.OrbitDotY - BensonPointerAnimator.TipY;
        Assert.That(Math.Sqrt(dx * dx + dy * dy), Is.EqualTo(BensonPointerAnimator.OrbitRadius).Within(1e-9));
    }

    [Test]
    public void RippleDecaysAndExpands()
    {
        var animator = new BensonPointerAnimator(new Random(2));
        animator.SetMode(MarkMode.Happy, 0);
        Assert.That(animator.RippleO, Is.EqualTo(0.58).Within(1e-9));
        Assert.That(animator.RippleR, Is.EqualTo(6).Within(1e-9));
        double now = 0;
        for (int i = 0; i < 120; i++)
        {
            now += 1000.0 / 60.0;
            animator.Step(now, 1.0 / 60.0);
        }
        Assert.That(animator.RippleO, Is.LessThan(0.005));
        Assert.That(animator.RippleR, Is.GreaterThan(25));
    }

    [Test]
    public void ErrorModeAddsEntryImpulse()
    {
        var animator = new BensonPointerAnimator(new Random(3));
        animator.SetMode(MarkMode.Error, 0);
        animator.Step(0, 1.0 / 60.0);
        Assert.That(animator.Px, Is.LessThan(-0.1));
        Assert.That(animator.Rot, Is.GreaterThan(1.0));
    }

    [Test]
    public void HappyModeAddsHopImpulse()
    {
        var animator = new BensonPointerAnimator(new Random(3));
        animator.SetMode(MarkMode.Happy, 0);
        animator.Step(0, 1.0 / 60.0);
        Assert.That(animator.Py, Is.LessThan(-0.1));
        Assert.That(animator.Scale, Is.GreaterThan(1.0));
    }

    [Test]
    public void VoiceLevelSmoothsTowardTarget()
    {
        var animator = new BensonPointerAnimator(new Random(4));
        animator.SetMode(MarkMode.Listening, 0);
        animator.VoiceLevel = 1.0;
        animator.Step(1000.0 / 60.0, 1.0 / 60.0);
        double afterOne = animator.SmoothVoice;
        Assert.That(afterOne, Is.GreaterThan(0));
        Assert.That(afterOne, Is.LessThan(0.5));
        double now = 1000.0 / 60.0;
        for (int i = 0; i < 120; i++)
        {
            now += 1000.0 / 60.0;
            animator.Step(now, 1.0 / 60.0);
        }
        Assert.That(animator.SmoothVoice, Is.GreaterThan(0.95));
        animator.VoiceLevel = 0;
        for (int i = 0; i < 120; i++)
        {
            now += 1000.0 / 60.0;
            animator.Step(now, 1.0 / 60.0);
        }
        Assert.That(animator.SmoothVoice, Is.LessThan(0.05));
    }

    [Test]
    public void SameModeDoesNotRetriggerEntryImpulse()
    {
        var animator = new BensonPointerAnimator(new Random(5));
        animator.SetMode(MarkMode.Happy, 0);
        double now = 0;
        for (int i = 0; i < 60; i++)
        {
            now += 1000.0 / 60.0;
            animator.Step(now, 1.0 / 60.0);
        }
        double rippleBefore = animator.RippleO;
        Assert.That(rippleBefore, Is.LessThan(0.005));
        animator.SetMode(MarkMode.Happy, now);
        Assert.That(animator.RippleO, Is.EqualTo(rippleBefore));
    }

    // ── LiquidSpec ──────────────────────────────────────────────────────────

    [Test]
    public void SnapshotDefaultsAreSensible()
    {
        var snapshot = new LiquidSnapshot();
        Assert.That(snapshot.LiquidUiTopCenter, Is.True);
        Assert.That(snapshot.Phase, Is.EqualTo("Idle"));
        Assert.That(snapshot.BarMode, Is.EqualTo("Hidden"));
        Assert.That(snapshot.ChatLog, Is.Not.Null);
        Assert.That(snapshot.ChatLog, Is.Empty);
        Assert.That(snapshot.PendingConfirmation, Is.Null);
        Assert.That(snapshot.ReplyText, Is.Null);
        Assert.That(snapshot.VoiceLevel, Is.EqualTo(0));
        Assert.That(new ConfirmInfo().AllowLabel, Is.EqualTo("Allow"));
        Assert.That(new ConfirmInfo().DenyLabel, Is.EqualTo("Deny"));
        Assert.That(new ChatEntry().Role, Is.EqualTo("assistant"));
    }

    [Test]
    public void BindingSizesMatchTheReference()
    {
        Assert.That(LiquidSpec.CapsuleWidth, Is.EqualTo(424));
        Assert.That(LiquidSpec.CapsuleBaseHeight, Is.EqualTo(56));
        Assert.That(LiquidSpec.CapsuleRadiusFor(56), Is.EqualTo(28));
        Assert.That(LiquidSpec.CapsuleRadiusFor(40), Is.EqualTo(20));
        Assert.That(LiquidSpec.OrbSize, Is.EqualTo(54));
        Assert.That(LiquidSpec.OrbRadius, Is.EqualTo(27));
        Assert.That(LiquidSpec.ReadyPillWidth, Is.EqualTo(268));
        Assert.That(LiquidSpec.ReadyPillHeight, Is.EqualTo(44));
        Assert.That(LiquidSpec.ReadyPillRadius, Is.EqualTo(22));
        Assert.That(LiquidSpec.WindowWidth, Is.EqualTo(540));
        Assert.That(LiquidSpec.WindowHeight, Is.EqualTo(600));
        Assert.That(LiquidSpec.TopDropMargin, Is.EqualTo(14));
        Assert.That(LiquidSpec.CapsulePaddingY, Is.EqualTo(13));
        Assert.That(LiquidSpec.CapsulePaddingX, Is.EqualTo(16));
        Assert.That(LiquidSpec.RowGap, Is.EqualTo(10));
        Assert.That(LiquidSpec.MarkSizeCapsule, Is.EqualTo(26));
        Assert.That(LiquidSpec.MarkSizeReadyPill, Is.EqualTo(22));
        Assert.That(LiquidSpec.MarkSizeOrb, Is.EqualTo(28));
        Assert.That(LiquidSpec.IconButtonSize, Is.EqualTo(28));
        Assert.That(LiquidSpec.IconSize, Is.EqualTo(17));
        Assert.That(LiquidSpec.SendCircleSize, Is.EqualTo(26));
        Assert.That(LiquidSpec.InputFontSize, Is.EqualTo(13.8));
    }

    [Test]
    public void BindingColorsMatchTheReference()
    {
        Assert.That(LiquidSpec.GlassTop, Is.EqualTo(WpfColor.FromArgb(0xFC, 0x03, 0x03, 0x04)));
        Assert.That(LiquidSpec.GlassBottom, Is.EqualTo(WpfColor.FromArgb(0xD6, 0x2B, 0x2B, 0x33)));
        Assert.That(LiquidSpec.RimTop, Is.EqualTo(WpfColor.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)));
        Assert.That(LiquidSpec.RimBottom, Is.EqualTo(WpfColor.FromArgb(0x84, 0xFF, 0xFF, 0xFF)));
        Assert.That(LiquidSpec.Text, Is.EqualTo(WpfColor.FromRgb(0xE9, 0xED, 0xF3)));
        Assert.That(LiquidSpec.Placeholder, Is.EqualTo(WpfColor.FromArgb(0x6B, 0xFF, 0xFF, 0xFF)));
        Assert.That(LiquidSpec.TintAmber, Is.EqualTo(WpfColor.FromRgb(0xFF, 0xB8, 0x4D)));
        Assert.That(LiquidSpec.TintRed, Is.EqualTo(WpfColor.FromRgb(0xFF, 0x5A, 0x4D)));
        Assert.That(LiquidSpec.SendCircle, Is.EqualTo(WpfColor.FromRgb(0xFF, 0xFF, 0xFF)));
        Assert.That(LiquidSpec.SendArrow, Is.EqualTo(WpfColor.FromRgb(0x0A, 0x0A, 0x0C)));
        Assert.That(LiquidSpec.ColorWithAlpha(LiquidSpec.White, 0.62).A, Is.EqualTo(158));
        Assert.That(LiquidSpec.Icon.A, Is.EqualTo(184));
        Assert.That(LiquidSpec.IconSubtle.A, Is.EqualTo(143));
        Assert.That(LiquidSpec.Hex("#FFB84D"), Is.EqualTo(LiquidSpec.TintAmber));
        Assert.That(LiquidSpec.LerpColor(LiquidSpec.Black, LiquidSpec.White, 0.5), Is.EqualTo(WpfColor.FromArgb(255, 128, 128, 128)));
    }

    [Test]
    public void SpringTuningsMatchMainTsEnter()
    {
        Assert.That(LiquidSpec.CenterSpring, Is.EqualTo(new SpringTuning(300, 26)));
        Assert.That(LiquidSpec.HalfSpring, Is.EqualTo(new SpringTuning(300, 24)));
        Assert.That(LiquidSpec.RadiusSpring, Is.EqualTo(new SpringTuning(300, 26)));
        Assert.That(LiquidSpec.OpacitySpring, Is.EqualTo(new SpringTuning(220, 26)));
        Assert.That(LiquidSpec.TransitionFor(LiquidUiMode.Capsule, topCenter: false), Is.EqualTo(new SpringTuning(260, 24)));
        Assert.That(LiquidSpec.TransitionFor(LiquidUiMode.Capsule, topCenter: true), Is.EqualTo(new SpringTuning(245, 21.5)));
        Assert.That(LiquidSpec.TransitionFor(LiquidUiMode.ReadyPill, topCenter: false), Is.EqualTo(new SpringTuning(260, 24)));
        Assert.That(LiquidSpec.TransitionFor(LiquidUiMode.ReadyPill, topCenter: true), Is.EqualTo(new SpringTuning(235, 19)));
        Assert.That(LiquidSpec.TransitionFor(LiquidUiMode.Orb, topCenter: false), Is.EqualTo(new SpringTuning(260, 21)));
        Assert.That(LiquidSpec.TransitionFor(LiquidUiMode.Orb, topCenter: true), Is.EqualTo(new SpringTuning(235, 19)));
        Assert.That(LiquidSpec.TransitionFor(LiquidUiMode.Hidden, topCenter: true), Is.EqualTo(new SpringTuning(210, 26)));
    }

    // ── Icons ───────────────────────────────────────────────────────────────

    [Test]
    public void EveryIconGeometryParsesWithNonEmptyBounds()
    {
        var props = typeof(LiquidIcons)
            .GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(Geometry))
            .ToList();
        Assert.That(props.Count, Is.GreaterThanOrEqualTo(10));
        foreach (var prop in props)
        {
            var geometry = (Geometry?)prop.GetValue(null);
            Assert.That(geometry, Is.Not.Null, prop.Name);
            Assert.That(geometry!.Bounds.IsEmpty, Is.False, prop.Name);
            Assert.That(geometry.Bounds.Width, Is.GreaterThan(0), prop.Name);
            Assert.That(geometry.Bounds.Height, Is.GreaterThan(0), prop.Name);
            Assert.That(double.IsFinite(geometry.Bounds.Width) && double.IsFinite(geometry.Bounds.Height), Is.True, prop.Name);
            Assert.That(geometry.IsFrozen, Is.True, prop.Name);
        }
    }

    [Test]
    public void PointerGeometryMatchesTheOfficialPath()
    {
        Assert.That(LiquidIcons.Pointer.Bounds.Left, Is.EqualTo(28.0).Within(0.01));
        Assert.That(LiquidIcons.Pointer.Bounds.Top, Is.EqualTo(27.0).Within(0.01));
        Assert.That(LiquidIcons.Pointer.Bounds.Right, Is.EqualTo(73.8).Within(0.01));
        Assert.That(LiquidIcons.Pointer.Bounds.Bottom, Is.EqualTo(72.8).Within(0.01));
    }

    [Test]
    public void MicGeometryCoversRectCradleAndStem()
    {
        Assert.That(LiquidIcons.Mic.Bounds.Left, Is.EqualTo(4.5).Within(0.05));
        Assert.That(LiquidIcons.Mic.Bounds.Right, Is.EqualTo(15.5).Within(0.05));
        Assert.That(LiquidIcons.Mic.Bounds.Top, Is.EqualTo(2.6).Within(0.05));
        Assert.That(LiquidIcons.Mic.Bounds.Bottom, Is.EqualTo(17.4).Within(0.05));
    }

    [Test]
    public void SettingsSlidersHaveTwoKnobsAndTwoLines()
    {
        Assert.That(LiquidIcons.SettingsSlidersKnobs is GeometryGroup, Is.True);
        var knobs = (GeometryGroup)LiquidIcons.SettingsSlidersKnobs;
        Assert.That(knobs.Children.Count, Is.EqualTo(2));
        Assert.That(LiquidIcons.SettingsSliders.Bounds.Width, Is.EqualTo(13.6).Within(0.05));
        Assert.That(LiquidIcons.SettingsSliders.Bounds.Height, Is.EqualTo(11.8).Within(0.05));
        Assert.That(LiquidIcons.SettingsSlidersCompact.Bounds.Width, Is.EqualTo(11.0).Within(0.05));
        Assert.That(LiquidIcons.StopSquare.Bounds, Is.EqualTo(new Rect(4.5, 4.5, 7, 7)));
    }

    // ── Glass painter ───────────────────────────────────────────────────────

    [Test]
    public void GlassBrushHasAtLeastEightStopsWithDecreasingAlpha()
    {
        var brush = LiquidGlassPainter.CreateGlassBrush(new Rect(58, 14, 424, 56));
        Assert.That(brush.IsFrozen, Is.True);
        Assert.That(brush.GradientStops.Count, Is.GreaterThanOrEqualTo(8));
        var stops = brush.GradientStops.ToList();
        Assert.That(stops[0].Color, Is.EqualTo(LiquidSpec.GlassTop));
        Assert.That(stops[^1].Color, Is.EqualTo(LiquidSpec.GlassBottom));
        for (int i = 1; i < stops.Count; i++)
        {
            Assert.That(stops[i].Color.A, Is.LessThanOrEqualTo(stops[i - 1].Color.A), $"alpha at stop {i}");
            Assert.That(stops[i].Offset, Is.GreaterThan(stops[i - 1].Offset), $"offset at stop {i}");
        }
        Assert.That(brush.StartPoint.Y, Is.EqualTo(14));
        Assert.That(brush.EndPoint.Y, Is.EqualTo(70));
    }

    [Test]
    public void RimBrushRunsFromTopToBottomAlpha()
    {
        var brush = LiquidGlassPainter.CreateRimBrush(new Rect(0, 14, 424, 56));
        Assert.That(brush.GradientStops.Count, Is.EqualTo(2));
        Assert.That(brush.GradientStops[0].Color.A, Is.EqualTo(0x1A));
        Assert.That(brush.GradientStops[1].Color.A, Is.EqualTo(0x84));
        Assert.That(brush.GradientStops[0].Color.R, Is.EqualTo(0xFF));
        var tinted = LiquidGlassPainter.CreateRimBrush(new Rect(0, 14, 424, 56), LiquidSpec.TintAmber);
        Assert.That(tinted.GradientStops[0].Color.R, Is.EqualTo(0xFF));
        Assert.That(tinted.GradientStops[0].Color.G, Is.EqualTo(0xB8));
    }

    [Test]
    public void TintBrushIsTransparentAtTopAndStrongestAtBottom()
    {
        var brush = LiquidGlassPainter.CreateTintBrush(new Rect(0, 14, 424, 56), LiquidSpec.TintAmber, 0.52);
        Assert.That(brush.GradientStops[0].Color.A, Is.EqualTo(0));
        Assert.That(brush.GradientStops[^1].Color.A, Is.GreaterThan(10));
        Assert.That(brush.GradientStops[^1].Color.A, Is.LessThan(30));
    }

    [Test]
    public void MeniscusGeometryIsNonEmptyAndConnectsTopToPill()
    {
        var pill = new Rect(58, 14, 424, 56);
        var geometry = LiquidGlassPainter.MeniscusGeometry(pill);
        Assert.That(geometry.Bounds.IsEmpty, Is.False);
        Assert.That(geometry.Bounds.Left, Is.EqualTo(270 - 44).Within(0.01));
        Assert.That(geometry.Bounds.Right, Is.EqualTo(270 + 44).Within(0.01));
        Assert.That(geometry.Bounds.Top, Is.EqualTo(0).Within(0.01));
        Assert.That(geometry.Bounds.Bottom, Is.EqualTo(16).Within(0.01));
        Assert.That(geometry.IsFrozen, Is.True);

        var orb = new Rect(243, 14, 54, 54);
        var orbNeck = LiquidGlassPainter.MeniscusGeometry(orb);
        Assert.That(orbNeck.Bounds.Width, Is.EqualTo(54 * 0.6).Within(0.01));
    }

    [Test]
    public void RoundedRectClampsRadiusToTheBox()
    {
        var geo = LiquidGlassPainter.RoundedRect(new Rect(0, 0, 54, 54), 99);
        Assert.That(geo.RadiusX, Is.EqualTo(27));
        Assert.That(geo.RadiusY, Is.EqualTo(27));
        Assert.That(geo.Bounds, Is.EqualTo(new Rect(0, 0, 54, 54)));
    }

    [Test]
    public void DrawGlassAndIconsDrawWithoutThrowing()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    LiquidGlassPainter.DrawGlass(dc, new Rect(58, 14, 424, 56), 28, 1.0, null, 0, topCenterMeniscus: true);
                    LiquidGlassPainter.DrawGlass(dc, new Rect(58, 14, 424, 56), 28, 0.8, LiquidSpec.TintAmber, 0.52, topCenterMeniscus: true);
                    LiquidGlassPainter.DrawGlass(dc, new Rect(243, 14, 54, 54), 27, 1.0, LiquidSpec.TintRed, 0.65, topCenterMeniscus: true, meniscusWidth: 44);
                    LiquidGlassPainter.DrawTopCenterMeniscus(dc, new Rect(58, 14, 424, 56), 28, 88);
                    LiquidIcons.DrawIcon(dc, LiquidIcons.Plus, new Rect(0, 0, 17, 17), LiquidIcons.ViewBox20, LiquidIcons.PlusStrokeWidth, Brushes.White);
                    LiquidIcons.DrawIcon(dc, LiquidIcons.Chevron, new Rect(0, 0, 17, 17), LiquidIcons.ViewBox20, LiquidIcons.ChevronStrokeWidth, Brushes.White, rotationDegrees: 180);
                    LiquidIcons.DrawIcon(dc, LiquidIcons.StopSquare, new Rect(0, 0, 11, 11), LiquidIcons.ViewBox16, 0, Brushes.White, filled: true);
                    LiquidIcons.DrawSettingsIcon(dc, new Rect(0, 0, 17, 17), Brushes.White, Brushes.Black);
                    LiquidIcons.DrawCompactSettingsIcon(dc, new Rect(0, 0, 11, 11), Brushes.White, Brushes.Black);
                    LiquidIcons.DrawPointerMark(dc, new Rect(0, 0, 26, 26), new BensonPointerAnimator(new Random(5)), Brushes.White);
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.That(error, Is.Null);
    }

    private static void AssertFinite(BensonPointerAnimator a, MarkMode mode)
    {
        double[] values =
        {
            a.Px, a.Py, a.Rot, a.Scale, a.Opacity,
            a.R1, a.R2, a.R3, a.O1, a.O2, a.O3,
            a.RippleR, a.RippleO, a.OrbitAngle, a.OrbitOpacity,
            a.OrbitDotX, a.OrbitDotY, a.SmoothVoice
        };
        foreach (double v in values)
            Assert.That(double.IsFinite(v), Is.True, $"{mode} produced a non-finite value");
    }
}
