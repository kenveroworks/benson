using System.Text.Json;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Security;
using Benson.Windows.Native;

namespace Benson.Windows.Hands;

/// <summary>
/// Reads visible text from the focused Windows application via UI Automation
/// (its text, its value, and all that is on screen in reading order),
/// with Chrome DevTools Protocol (<see cref="WindowTextReaderHelpers.PageTextScript"/>) fallback for browsers.
/// Enforces Privacy Shield app exclusions, secure-input checks, sensitive-field skipping, and secret redaction.
/// </summary>
public sealed class WindowsWindowTextReader : IWindowTextReader
{
    private const int SafeCdpPageChars = 2700;

    private static readonly HashSet<int> SkippedChromeTypes =
    [
        UiaType.TitleBar,
        UiaType.MenuBar,
        UiaType.ScrollBar,
        UiaType.Thumb,
        UiaType.Separator
    ];

    private static readonly HashSet<int> ReadableTextTypes =
    [
        UiaType.Text,
        UiaType.Edit,
        UiaType.Document,
        UiaType.ListItem,
        UiaType.DataItem,
        UiaType.TreeItem,
        UiaType.Hyperlink,
        UiaType.HeaderItem,
        UiaType.TabItem,
        UiaType.CheckBox,
        UiaType.RadioButton,
        UiaType.ComboBox,
        UiaType.Button
    ];

    private readonly IAccessibilityEngine _ax;
    private readonly ISystemToolsEngine _tools;
    private readonly Func<bool>? _isBrowserCdpEnabled;
    private readonly Func<int>? _getCdpPort;

    public WindowsWindowTextReader(
        IAccessibilityEngine ax,
        ISystemToolsEngine tools,
        Func<bool>? isBrowserCdpEnabled = null,
        Func<int>? getCdpPort = null)
    {
        _ax = ax ?? throw new ArgumentNullException(nameof(ax));
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _isBrowserCdpEnabled = isBrowserCdpEnabled;
        _getCdpPort = getCdpPort;
    }

    public async Task<string?> ReadFocusedWindowTextAsync(
        string? scope,
        int maxChars,
        bool privacyShieldEnabled,
        IReadOnlyCollection<string> excludedApps,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        int cap = Math.Clamp(maxChars <= 0 ? WindowTextReaderHelpers.DefaultMaxChars : maxChars, 200, 32_000);
        var parsedScope = WindowTextReaderHelpers.ParseScope(scope);

        var front = _ax.GetFrontmostApp();
        if (front.Pid <= 0 || front.MainWindowHandle == IntPtr.Zero)
        {
            return null;
        }

        string winTitle = Win32.ReadWindowText(front.MainWindowHandle);
        var excludedSet = excludedApps is IReadOnlySet<string> existingSet
            ? existingSet
            : new HashSet<string>(excludedApps ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(front.ProcessName, front.Pid))
        {
            return null;
        }

        if (privacyShieldEnabled)
        {
            if (PrivacyAppPolicy.IsPrivacyBlocked(front.AppName, front.ProcessName, excludedSet) ||
                (!string.IsNullOrEmpty(winTitle) && PrivacyAppPolicy.IsPrivacyBlocked(winTitle, front.ProcessName, excludedSet)))
            {
                return null;
            }
            if (_ax.IsSecureInputEnabled())
            {
                return null;
            }
        }

        string appLabel = !string.IsNullOrWhiteSpace(front.AppName) ? front.AppName : front.ProcessName;

        if (parsedScope == ReadTextScope.Selection)
        {
            string? selected = _ax.ReadSelectedTextIfSafe();
            if (string.IsNullOrWhiteSpace(selected))
            {
                return null;
            }

            var (selText, selTruncated) = WindowTextReaderHelpers.Assemble([selected], cap, privacyShieldEnabled);
            if (string.IsNullOrWhiteSpace(selText))
            {
                return null;
            }

            return WindowTextReaderHelpers.Formatted(
                new WindowTextReadResult(true, selText, "selection", selTruncated),
                appLabel,
                winTitle,
                privacyShieldEnabled);
        }

        bool isBrowser = SafetyGate.IsBrowserApp(front.AppName) || SafetyGate.IsBrowserApp(front.ProcessName);
        bool cdpReady = isBrowser && (_isBrowserCdpEnabled?.Invoke() ?? false);

        if (parsedScope == ReadTextScope.Page && cdpReady)
        {
            var cdpFirst = await TryReadViaCdpAsync(cap, privacyShieldEnabled, ct).ConfigureAwait(false);
            if (cdpFirst is { Ok: true } && !string.IsNullOrWhiteSpace(cdpFirst.Text))
            {
                return WindowTextReaderHelpers.Formatted(cdpFirst, appLabel, winTitle, privacyShieldEnabled);
            }
        }

        var uiaResult = await Task.Run(
            () => ReadViaUiAutomation(front.MainWindowHandle, front.Pid, parsedScope, cap, privacyShieldEnabled, ct),
            ct).ConfigureAwait(false);

        if (uiaResult is { Ok: true } && uiaResult.Text.Length >= 40)
        {
            return WindowTextReaderHelpers.Formatted(uiaResult, appLabel, winTitle, privacyShieldEnabled);
        }

        if (cdpReady)
        {
            var cdpFallback = await TryReadViaCdpAsync(cap, privacyShieldEnabled, ct).ConfigureAwait(false);
            if (cdpFallback is { Ok: true } &&
                cdpFallback.Text.Length > (uiaResult?.Text.Length ?? 0))
            {
                return WindowTextReaderHelpers.Formatted(cdpFallback, appLabel, winTitle, privacyShieldEnabled);
            }
        }

        if (uiaResult is { Ok: true } && !string.IsNullOrWhiteSpace(uiaResult.Text))
        {
            return WindowTextReaderHelpers.Formatted(uiaResult, appLabel, winTitle, privacyShieldEnabled);
        }

        return null;
    }

    private WindowTextReadResult? ReadViaUiAutomation(
        IntPtr windowHandle,
        int expectedPid,
        ReadTextScope scope,
        int maxChars,
        bool redactSecrets,
        CancellationToken ct)
    {
        var fragments = new List<string>(64);
        int collectedChars = 0;
        int rawBudget = maxChars + 2048;

        // 1. Check focused control first for Document/Edit TextPattern or ValuePattern.
        try
        {
            if (!ct.IsCancellationRequested && Uia.Focused() is { } focused && !IsSensitive(focused) &&
                (Uia.PidOf(focused) == expectedPid || IsSameNativeWindow(focused, windowHandle)))
            {
                string? direct = ReadText(focused, rawBudget) ?? ReadValue(focused);
                if (!string.IsNullOrWhiteSpace(direct))
                {
                    if (scope == ReadTextScope.Document && direct.Length >= 40)
                    {
                        var (docText, docTrunc) = WindowTextReaderHelpers.Assemble([direct], maxChars, redactSecrets);
                        if (!string.IsNullOrWhiteSpace(docText))
                        {
                            return new WindowTextReadResult(true, docText, "uia-document", docTrunc);
                        }
                    }
                    fragments.Add(direct);
                    collectedChars += direct.Length;
                }
            }
        }
        catch
        {
            // Continue with full window walk.
        }

        // 2. Everything on screen in the window, in reading order.
        if (collectedChars < rawBudget && !ct.IsCancellationRequested)
        {
            try
            {
                Walk(Uia.Read(windowHandle), 0);
            }
            catch
            {
            }
        }

        void Walk(ControlNode el, int depth)
        {
            if (collectedChars >= rawBudget || ct.IsCancellationRequested) return;
            if (depth > 0 && SkippedChromeTypes.Contains(el.Type)) return;
            if (IsSensitive(el)) return;
            if (depth > 0 && ReadableTextTypes.Contains(el.Type))
            {
                if (el.Type is UiaType.Document or UiaType.Edit)
                {
                    string? text = ReadText(el, rawBudget - collectedChars) ?? ReadValue(el);
                    Add(string.IsNullOrWhiteSpace(text) ? el.Name : text);
                    if (el.Type == UiaType.Document && text?.Length >= 80) return;
                }
                else
                {
                    Add(el.Name);
                    if (!string.Equals(el.Value, el.Name, StringComparison.Ordinal)) Add(el.Value);
                }
            }
            foreach (var child in el.Children) Walk(child, depth + 1);
        }

        void Add(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            fragments.Add(text);
            collectedChars += text.Length;
        }

        if (fragments.Count == 0)
        {
            return null;
        }

        var (assembled, truncated) = WindowTextReaderHelpers.Assemble(fragments, maxChars, redactSecrets);
        if (string.IsNullOrWhiteSpace(assembled))
        {
            return null;
        }

        return new WindowTextReadResult(true, assembled, "ui-automation", truncated);
    }

    private async Task<WindowTextReadResult?> TryReadViaCdpAsync(
        int maxChars,
        bool redactSecrets,
        CancellationToken ct)
    {
        try
        {
            int port = Math.Clamp(_getCdpPort?.Invoke() ?? 9222, 1024, 65535);
            int scriptMax = Math.Min(maxChars, SafeCdpPageChars);
            string script = WindowTextReaderHelpers.PageTextScript(scriptMax);
            var res = await _tools.BrowserEvalJsAsync(script, cdpPort: port, ct: ct).ConfigureAwait(false);
            if (!res.Ok || string.IsNullOrWhiteSpace(res.Output))
            {
                return null;
            }

            string? extracted = TryExtractCdpStringValue(res.Output);
            if (string.IsNullOrWhiteSpace(extracted))
            {
                return null;
            }

            var (assembled, truncated) = WindowTextReaderHelpers.Assemble([extracted], maxChars, redactSecrets);
            if (string.IsNullOrWhiteSpace(assembled))
            {
                return null;
            }

            bool wasCapped = truncated || extracted.Length >= scriptMax;
            return new WindowTextReadResult(true, assembled, "browser-cdp", wasCapped);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static string? TryExtractCdpStringValue(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson)) return null;

        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.String)
            {
                return root.GetString();
            }

            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("result", out var r1))
            {
                if (r1.ValueKind == JsonValueKind.Object &&
                    r1.TryGetProperty("result", out var r2) &&
                    r2.ValueKind == JsonValueKind.Object &&
                    r2.TryGetProperty("value", out var v2) &&
                    v2.ValueKind == JsonValueKind.String)
                {
                    return v2.GetString();
                }

                if (r1.ValueKind == JsonValueKind.Object &&
                    r1.TryGetProperty("value", out var v1) &&
                    v1.ValueKind == JsonValueKind.String)
                {
                    return v1.GetString();
                }
            }
        }
        catch
        {
            // Fall through to best-effort extraction if upstream output was clipped at 3000 chars.
        }

        const string marker = "\"value\":\"";
        int idx = rawJson.IndexOf(marker, StringComparison.Ordinal);
        if (idx >= 0)
        {
            string tail = rawJson[(idx + marker.Length)..];
            int end = tail.LastIndexOf('"');
            if (end > 0) tail = tail[..end];
            return tail
                .Replace("\\n", "\n", StringComparison.Ordinal)
                .Replace("\\r", "\r", StringComparison.Ordinal)
                .Replace("\\t", "\t", StringComparison.Ordinal)
                .Replace("\\\"", "\"", StringComparison.Ordinal)
                .Replace("\\\\", "\\", StringComparison.Ordinal);
        }

        return null;
    }

    private static string? ReadText(ControlNode el, int maxChars)
    {
        try
        {
            string? text = Uia.TextOf(el, Math.Clamp(maxChars, 128, 32_000));
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadValue(ControlNode el) => string.IsNullOrWhiteSpace(el.Value) ? null : el.Value;

    private static bool IsSameNativeWindow(ControlNode el, IntPtr rootHwnd) =>
        el.Window != IntPtr.Zero && (el.Window == rootHwnd || Win32.GetAncestor(el.Window, Win32.GA_ROOT) == rootHwnd);

    private static bool IsSensitive(ControlNode el) => ControlTree.IsSecret(el) || ControlTree.SaysASecretBesides(el);
}
