using System.Globalization;

namespace KinBar.Core.Services;

public enum SmartActionKind
{
    CopyResult,
    LaunchUri,
    RunCommand
}

public sealed record SmartSearchAction(
    string Title,
    string Subtitle,
    string Badge,
    SmartActionKind Kind,
    string Payload);

/// <summary>
/// Fast, zero-dependency smart search engine for App Drawer and Home Overview:
/// inline arithmetic evaluator, Windows Settings shortcuts, and direct ">command" runner.
/// </summary>
public static class AppDrawerSmartSearch
{
    private static readonly (string Title, string Uri, string[] Keywords)[] SettingsShortcuts =
    [
        ("Display Settings", "ms-settings:display", ["display", "monitor", "screen", "resolution", "hdr", "brightness"]),
        ("Sound Settings", "ms-settings:sound", ["sound", "audio", "volume", "speaker", "mic", "microphone", "output"]),
        ("Bluetooth & Devices", "ms-settings:bluetooth", ["bluetooth", "bt", "headphones", "devices", "mouse", "keyboard"]),
        ("Wi-Fi Settings", "ms-settings:network-wifi", ["wifi", "wi-fi", "wireless", "wlan"]),
        ("Network & Internet", "ms-settings:network", ["network", "internet", "ethernet", "vpn", "proxy"]),
        ("Power & Battery", "ms-settings:powersleep", ["power", "battery", "sleep", "energy", "charge"]),
        ("Notifications", "ms-settings:notifications", ["notifications", "alerts", "dnd", "do not disturb", "focus"]),
        ("Storage", "ms-settings:storagesense", ["storage", "disk", "drive", "cleanup", "space"]),
        ("Windows Update", "ms-settings:windowsupdate", ["update", "windows update", "patch"]),
        ("Default Apps", "ms-settings:defaultapps", ["default", "default apps", "browser", "associations"]),
        ("Installed Apps", "ms-settings:appsfeatures", ["installed", "uninstall", "apps", "programs"]),
        ("Personalization", "ms-settings:personalization", ["theme", "wallpaper", "colors", "dark mode", "personalization"]),
        ("Taskbar Settings", "ms-settings:taskbar", ["taskbar", "tray", "icons"]),
        ("Startup Apps", "ms-settings:startupapps", ["startup", "boot", "autostart"]),
        ("Privacy & Security", "ms-settings:privacy", ["privacy", "security", "permissions", "camera"]),
        ("Time & Language", "ms-settings:dateandtime", ["time", "date", "clock", "language", "region", "timezone"]),
        ("Mouse Settings", "ms-settings:mousetouchpad", ["mouse", "pointer", "cursor", "touchpad"]),
        ("Printers & Scanners", "ms-settings:printers", ["printer", "scanner", "print"]),
        ("Multitasking", "ms-settings:multitasking", ["multitasking", "snap", "virtual desktop"]),
        ("About This PC", "ms-settings:about", ["about", "specs", "pc", "system info", "windows version"])
    ];

    public static IReadOnlyList<SmartSearchAction> Evaluate(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        string trimmed = query.Trim();
        var results = new List<SmartSearchAction>(4);

        if (trimmed.StartsWith('>'))
        {
            string cmd = trimmed[1..].Trim();
            if (cmd.Length > 0)
            {
                results.Add(new SmartSearchAction(
                    Title: $"Run {cmd}",
                    Subtitle: "Execute command or open path",
                    Badge: "RUN",
                    Kind: SmartActionKind.RunCommand,
                    Payload: cmd));
            }
            return results;
        }

        if (TryEvaluateMath(trimmed, out string formatted))
        {
            results.Add(new SmartSearchAction(
                Title: $"= {formatted}",
                Subtitle: $"Copy result of {trimmed}",
                Badge: "CALC",
                Kind: SmartActionKind.CopyResult,
                Payload: formatted));
        }

        foreach (var shortcut in MatchSettingsShortcuts(trimmed).Take(3))
        {
            results.Add(shortcut);
        }

        return results;
    }

    public static IReadOnlyList<SmartSearchAction> MatchSettingsShortcuts(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        string q = query.Trim().ToLowerInvariant();
        if (q.Length < 2) return [];

        var matches = new List<(int Score, SmartSearchAction Action)>();
        foreach (var (title, uri, keywords) in SettingsShortcuts)
        {
            int score = 0;
            if (title.Equals(q, StringComparison.OrdinalIgnoreCase)) score = 100;
            else if (title.StartsWith(q, StringComparison.OrdinalIgnoreCase)) score = 80;
            else if (title.Contains(q, StringComparison.OrdinalIgnoreCase)) score = 50;
            else if (keywords.Any(k => k.StartsWith(q, StringComparison.OrdinalIgnoreCase))) score = 70;
            else if (keywords.Any(k => k.Contains(q, StringComparison.OrdinalIgnoreCase))) score = 40;

            if (score > 0)
            {
                matches.Add((score, new SmartSearchAction(
                    Title: title,
                    Subtitle: uri,
                    Badge: "SETTINGS",
                    Kind: SmartActionKind.LaunchUri,
                    Payload: uri)));
            }
        }

        return matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Action.Title, StringComparer.OrdinalIgnoreCase)
            .Select(m => m.Action)
            .ToList();
    }

    public static bool TryEvaluateMath(string? input, out string formatted)
    {
        formatted = string.Empty;
        if (string.IsNullOrWhiteSpace(input)) return false;

        string expr = input.Trim()
            .Replace('×', '*')
            .Replace('÷', '/')
            .Replace('−', '-');

        // Must contain at least one arithmetic operator so plain numbers don't trigger calc.
        if (!expr.Any(c => c is '+' or '-' or '*' or '/' or '%' or '^'))
            return false;

        foreach (char c in expr)
        {
            if (!(char.IsDigit(c) || c is '.' or ',' or '+' or '-' or '*' or '/' or '%' or '^' or '(' or ')' or ' '))
                return false;
        }

        expr = expr.Replace(",", "");
        var parser = new MathParser(expr);
        if (!parser.TryParse(out double result) || double.IsNaN(result) || double.IsInfinity(result))
            return false;

        double rounded = Math.Abs(result - Math.Round(result)) < 1e-10 ? Math.Round(result) : Math.Round(result, 8);
        formatted = rounded.ToString("0.########", CultureInfo.InvariantCulture);
        return true;
    }

    private sealed class MathParser(string text)
    {
        private const int MaxInputLength = 256;
        private const int MaxDepth = 64;
        private int _pos;
        private int _depth;

        public bool TryParse(out double value)
        {
            value = 0;
            if (text.Length > MaxInputLength) return false;
            try
            {
                value = ParseExpression();
                SkipSpaces();
                return _pos == text.Length;
            }
            catch
            {
                return false;
            }
        }

        private void EnterDepth()
        {
            if (++_depth > MaxDepth)
                throw new FormatException("Expression nested too deeply");
        }

        private void ExitDepth() => _depth--;

        private double ParseExpression()
        {
            double left = ParseTerm();
            while (true)
            {
                SkipSpaces();
                if (Match('+')) left += ParseTerm();
                else if (Match('-')) left -= ParseTerm();
                else break;
            }
            return left;
        }

        private double ParseTerm()
        {
            double left = ParsePower();
            while (true)
            {
                SkipSpaces();
                if (Match('*')) left *= ParsePower();
                else if (Match('/'))
                {
                    double right = ParsePower();
                    if (Math.Abs(right) < double.Epsilon) throw new DivideByZeroException();
                    left /= right;
                }
                else if (Match('%'))
                {
                    double right = ParsePower();
                    if (Math.Abs(right) < double.Epsilon) throw new DivideByZeroException();
                    left %= right;
                }
                else break;
            }
            return left;
        }

        private double ParsePower()
        {
            EnterDepth();
            try
            {
                double baseVal = ParseUnary();
                SkipSpaces();
                if (Match('^'))
                {
                    double exp = ParsePower();
                    return Math.Pow(baseVal, exp);
                }
                return baseVal;
            }
            finally { ExitDepth(); }
        }

        private double ParseUnary()
        {
            SkipSpaces();
            EnterDepth();
            try
            {
                if (Match('+')) return ParseUnary();
                if (Match('-')) return -ParseUnary();
                return ParsePrimary();
            }
            finally { ExitDepth(); }
        }

        private double ParsePrimary()
        {
            SkipSpaces();
            if (Match('('))
            {
                EnterDepth();
                try
                {
                    double inner = ParseExpression();
                    SkipSpaces();
                    if (!Match(')')) throw new FormatException("Unclosed parenthesis");
                    return inner;
                }
                finally { ExitDepth(); }
            }

            int start = _pos;
            bool hasDot = false;
            while (_pos < text.Length)
            {
                char c = text[_pos];
                if (char.IsDigit(c)) _pos++;
                else if (c == '.' && !hasDot) { hasDot = true; _pos++; }
                else break;
            }

            if (_pos == start) throw new FormatException("Expected number");
            return double.Parse(text[start.._pos], CultureInfo.InvariantCulture);
        }

        private void SkipSpaces()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos])) _pos++;
        }

        private bool Match(char ch)
        {
            if (_pos < text.Length && text[_pos] == ch)
            {
                _pos++;
                return true;
            }
            return false;
        }
    }
}
