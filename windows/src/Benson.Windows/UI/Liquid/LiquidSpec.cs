using WpfMedia = System.Windows.Media;

namespace Benson.Windows.UI.Liquid;

/// <summary>Animation mode of the Benson pointer mark (port of <c>MarkMode</c> in face.ts).</summary>
public enum MarkMode
{
    Idle,
    Curious,
    Happy,
    Thinking,
    Listening,
    Speaking,
    Acting,
    Confirming,
    Paused,
    Error
}

/// <summary>Which liquid-glass surface is currently shown.</summary>
public enum LiquidUiMode
{
    Hidden,
    ReadyPill,
    Capsule,
    Orb
}

/// <summary>Copy for the safety confirmation card (built from <c>ConfirmCopy.For(pending)</c>).</summary>
public sealed class ConfirmInfo
{
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    public string Detail { get; set; } = "";
    public bool DetailIsCode { get; set; }
    public string AllowLabel { get; set; } = "Allow";
    public string DenyLabel { get; set; } = "Deny";
    public string? ShowDetailLabel { get; set; }
    public string? HideDetailLabel { get; set; }
    public bool IsMessage { get; set; }
    public string SpokenHint { get; set; } = "";
    public bool ShowVoiceHint { get; set; }
}

/// <summary>One turn in the pill's chat log.</summary>
public sealed class ChatEntry
{
    public string Id { get; set; } = "";
    public string Role { get; set; } = "assistant";
    public string Text { get; set; } = "";
    public string Ts { get; set; } = "";
}

/// <summary>Everything the liquid-glass pill renders, rebuilt from AppState by the controller.</summary>
public sealed class LiquidSnapshot
{
    public string Phase { get; set; } = "Idle";
    public string BarMode { get; set; } = "Hidden";
    public string StatusTitle { get; set; } = "";
    public string LiveStatusText { get; set; } = "";
    public string? ErrorPillLabel { get; set; }
    public bool PausedByUserTakeover { get; set; }
    public bool HasRunningTask { get; set; }
    public bool IsSessionAwake { get; set; }
    public bool IsWakeListeningEnabled { get; set; }
    public bool ListeningEnabled { get; set; }
    public bool IsListeningPausedForLock { get; set; }
    public bool AlwaysShowCommandBar { get; set; }
    public bool IsScreenRecording { get; set; }
    public int? ScreenRecordingCountdown { get; set; }
    public bool CanUndoLastTask { get; set; }
    public string LastTaskUndoSummary { get; set; } = "";
    public bool GuideActive { get; set; }
    public string GuideStepLabel { get; set; } = "";
    public bool HasDrawings { get; set; }
    public int SessionTurnCount { get; set; }
    public string? ReplyText { get; set; }
    public bool IsReplyStreaming { get; set; }
    public string? ReplyActionLabel { get; set; }
    public string? PipTitle { get; set; }
    public ConfirmInfo? PendingConfirmation { get; set; }
    public string LastHeardText { get; set; } = "";
    public string? MicFailureDetail { get; set; }
    public bool IsTtsSpeaking { get; set; }
    public double VoiceLevel { get; set; }
    public bool LiquidUiTopCenter { get; set; } = true;
    public string HotkeyHint { get; set; } = "";
    public IReadOnlyList<ChatEntry> ChatLog { get; set; } = Array.Empty<ChatEntry>();
}

/// <summary>Spring stiffness/damping pair.</summary>
public readonly record struct SpringTuning(double Stiffness, double Damping);

/// <summary>
/// Binding constants of the OG Liquid Glass UI (from main.ts, style.css, index.html and shader.frag).
/// All sizes are WPF device-independent pixels; all colors are <see cref="WpfMedia.Color"/>.
/// </summary>
public static class LiquidSpec
{
    // ── Window / canvas ─────────────────────────────────────────────────────
    public const double WindowWidth = 540;
    public const double WindowHeight = 600;
    public const double TopDropMargin = 14;

    // ── Command capsule ─────────────────────────────────────────────────────
    public const double CapsuleWidth = 424;
    public const double CapsuleBaseHeight = 56;
    public const double CapsuleMaxHeight = 556;
    public const double CapsuleRadius = 28;
    public const double CapsulePaddingY = 13;
    public const double CapsulePaddingX = 16;
    public const double RowGap = 10;
    public const double ContentGap = 8;
    public const double InputRowMinHeight = 28;

    // ── Working orb ─────────────────────────────────────────────────────────
    public const double OrbSize = 54;
    public const double OrbRadius = 27;

    // ── Ready pill ──────────────────────────────────────────────────────────
    public const double ReadyPillWidth = 268;
    public const double ReadyPillHeight = 44;
    public const double ReadyPillRadius = 22;

    // ── Pointer mark sizes ──────────────────────────────────────────────────
    public const double MarkSizeCapsule = 26;
    public const double MarkSizeReadyPill = 22;
    public const double MarkSizeOrb = 28;

    // ── Icons / controls / type ─────────────────────────────────────────────
    public const double IconButtonSize = 28;
    public const double IconSize = 17;
    public const double SendCircleSize = 26;
    public const double SendArrowSize = 13;
    public const double InputFontSize = 13.8;
    public const double ReplyFontSize = 13.5;
    public const double ReplyLineHeight = 1.45;
    public const double CompactLabelFontSize = 12.3;

    // ── Anchors inside the 540×600 window (WPF y-down) ──────────────────────
    public const double TopCenterX = WindowWidth / 2;
    public const double CornerCapsuleCenterX = 228;
    public const double CornerCapsuleBottomMargin = 18;
    public const double CornerReadyPillCenterX = 150;
    public const double CornerReadyPillCenterY = WindowHeight - 40;
    public const double CornerOrbCenterX = 44;
    public const double CornerOrbCenterY = WindowHeight - 44;

    // ── Glass material ──────────────────────────────────────────────────────
    public const double GlassGradientExponent = 2.15;
    public const double GlassTopAlpha = 0.988;
    public const double GlassBottomAlpha = 0.84;
    public const double TintOverlayFactor = 0.14;
    public const double MeniscusWidth = 88;
    public const double RimThickness = 1.0;
    public const double RimInset = 0.5;

    // ── Colors ──────────────────────────────────────────────────────────────
    public static readonly WpfMedia.Color White = Color(0xFF, 0xFF, 0xFF);
    public static readonly WpfMedia.Color Black = Color(0x00, 0x00, 0x00);

    /// <summary>Top of the glass gradient, #030304.</summary>
    public static readonly WpfMedia.Color GlassTopColor = Color(0x03, 0x03, 0x04);
    /// <summary>Bottom of the glass gradient, #32323A.</summary>
    public static readonly WpfMedia.Color GlassBottomColor = Color(0x2B, 0x2B, 0x33);
    /// <summary>Top glass fill, #FC030304 (alpha 0.988).</summary>
    public static readonly WpfMedia.Color GlassTop = ColorWithAlpha(GlassTopColor, GlassTopAlpha);
    /// <summary>Bottom glass fill, #C932323A (alpha 0.788).</summary>
    public static readonly WpfMedia.Color GlassBottom = ColorWithAlpha(GlassBottomColor, GlassBottomAlpha);
    /// <summary>Top of the specular rim, #1AFFFFFF.</summary>
    public static readonly WpfMedia.Color RimTop = Color(0xFF, 0xFF, 0xFF, 0x1A);
    /// <summary>Bottom of the specular rim, #84FFFFFF.</summary>
    public static readonly WpfMedia.Color RimBottom = Color(0xFF, 0xFF, 0xFF, 0x84);
    /// <summary>Primary text, #E9EDF3.</summary>
    public static readonly WpfMedia.Color Text = Color(0xE9, 0xED, 0xF3);
    /// <summary>Muted text, white at 0.62.</summary>
    public static readonly WpfMedia.Color TextMuted = ColorWithAlpha(White, 0.62);
    /// <summary>Placeholder text, #6BFFFFFF.</summary>
    public static readonly WpfMedia.Color Placeholder = Color(0xFF, 0xFF, 0xFF, 0x6B);
    /// <summary>Icon color, white at 0.72.</summary>
    public static readonly WpfMedia.Color Icon = ColorWithAlpha(White, 0.72);
    /// <summary>Subtle icon color, white at 0.56.</summary>
    public static readonly WpfMedia.Color IconSubtle = ColorWithAlpha(White, 0.56);
    /// <summary>Hovered icon color, white.</summary>
    public static readonly WpfMedia.Color IconHover = White;
    /// <summary>Amber tint for confirm / paused, #FFB84D.</summary>
    public static readonly WpfMedia.Color TintAmber = Color(0xFF, 0xB8, 0x4D);
    /// <summary>Red tint for error, #FF5A4D.</summary>
    public static readonly WpfMedia.Color TintRed = Color(0xFF, 0x5A, 0x4D);
    /// <summary>Send button circle, #FFFFFF.</summary>
    public static readonly WpfMedia.Color SendCircle = White;
    /// <summary>Send arrow on the white circle, #0A0A0C.</summary>
    public static readonly WpfMedia.Color SendArrow = Color(0x0A, 0x0A, 0x0C);
    /// <summary>Pill background used to fill the slider knobs, #0A0A0C.</summary>
    public static readonly WpfMedia.Color PillBackground = Color(0x0A, 0x0A, 0x0C);
    /// <summary>Text caret, white.</summary>
    public static readonly WpfMedia.Color Caret = White;

    // ── Spring constants (main.ts) ──────────────────────────────────────────
    public const double CenterStiffness = 300;
    public const double CenterDamping = 26;
    public const double HalfStiffness = 300;
    public const double HalfDamping = 24;
    public const double RadiusStiffness = 300;
    public const double RadiusDamping = 26;
    public const double OpacityStiffness = 220;
    public const double OpacityDamping = 26;

    public const double CapsuleStiffnessCorner = 260;
    public const double CapsuleDampingCorner = 24;
    public const double CapsuleStiffnessTopCenter = 245;
    public const double CapsuleDampingTopCenter = 21.5;

    public const double ReadyPillStiffnessCorner = 260;
    public const double ReadyPillDampingCorner = 24;
    public const double ReadyPillStiffnessTopCenter = 235;
    public const double ReadyPillDampingTopCenter = 19;

    public const double OrbStiffnessCorner = 260;
    public const double OrbDampingCorner = 21;
    public const double OrbStiffnessTopCenter = 235;
    public const double OrbDampingTopCenter = 19;

    public const double HideStiffness = 210;
    public const double HideDamping = 26;

    public static SpringTuning CenterSpring => new(CenterStiffness, CenterDamping);
    public static SpringTuning HalfSpring => new(HalfStiffness, HalfDamping);
    public static SpringTuning RadiusSpring => new(RadiusStiffness, RadiusDamping);
    public static SpringTuning OpacitySpring => new(OpacityStiffness, OpacityDamping);

    /// <summary>Stiffness/damping pair used when entering <paramref name="mode"/> (main.ts <c>enter()</c>).</summary>
    public static SpringTuning TransitionFor(LiquidUiMode mode, bool topCenter) => mode switch
    {
        LiquidUiMode.Capsule => topCenter
            ? new(CapsuleStiffnessTopCenter, CapsuleDampingTopCenter)
            : new(CapsuleStiffnessCorner, CapsuleDampingCorner),
        LiquidUiMode.ReadyPill => topCenter
            ? new(ReadyPillStiffnessTopCenter, ReadyPillDampingTopCenter)
            : new(ReadyPillStiffnessCorner, ReadyPillDampingCorner),
        LiquidUiMode.Orb => topCenter
            ? new(OrbStiffnessTopCenter, OrbDampingTopCenter)
            : new(OrbStiffnessCorner, OrbDampingCorner),
        _ => new(HideStiffness, HideDamping)
    };

    /// <summary>Capsule corner radius: <c>min(28, height / 2)</c>.</summary>
    public static double CapsuleRadiusFor(double height) => Math.Min(CapsuleRadius, Math.Max(0, height) / 2);

    /// <summary>Clamps a corner radius to the largest circle that fits the box.</summary>
    public static double ClampRadius(double radius, double width, double height) =>
        Math.Max(0, Math.Min(radius, Math.Min(Math.Max(0, width), Math.Max(0, height)) / 2));

    /// <summary>Builds an opaque/translucent color from 8-bit channels.</summary>
    public static WpfMedia.Color Color(byte r, byte g, byte b, byte a = 255) => WpfMedia.Color.FromArgb(a, r, g, b);

    /// <summary>Returns <paramref name="color"/> with its alpha replaced by <paramref name="alpha"/> (0..1).</summary>
    public static WpfMedia.Color ColorWithAlpha(WpfMedia.Color color, double alpha) =>
        WpfMedia.Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), color.R, color.G, color.B);

    /// <summary>Parses <c>#RRGGBB</c> or <c>#AARRGGBB</c> (WPF order).</summary>
    public static WpfMedia.Color Hex(string hex)
    {
        string s = hex.Trim().TrimStart('#');
        if (s.Length == 6)
            return Color(Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..6], 16));
        if (s.Length == 8)
            return Color(Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..6], 16), Convert.ToByte(s[6..8], 16), Convert.ToByte(s[..2], 16));
        throw new FormatException($"Unsupported color '{hex}'.");
    }

    /// <summary>Linear interpolation of all four channels.</summary>
    public static WpfMedia.Color LerpColor(WpfMedia.Color a, WpfMedia.Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return WpfMedia.Color.FromArgb(
            (byte)Math.Round(a.A + (b.A - a.A) * t),
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }
}
