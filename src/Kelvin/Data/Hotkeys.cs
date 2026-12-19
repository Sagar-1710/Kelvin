using System.Globalization;
using System.Text.Json.Serialization;

namespace Kelvin.Data;

public enum HotkeyAction
{
    FanUp,
    FanDown,
    CycleProfile
}

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Win = 8
}

public enum HotkeySource
{
    None = 0,
    KeyboardHook = 1,
    RawInput = 2,
    WmiEvent = 3
}

public sealed class HotkeyBinding
{
    public HotkeyAction Action { get; set; }
    public HotkeySource Source { get; set; } = HotkeySource.None;
    public int ScanCode { get; set; }
    public int VirtualKey { get; set; }
    public bool Extended { get; set; }
    public HotkeyModifiers Modifiers { get; set; }
    public string? RawSignature { get; set; }
    public string? WmiFingerprint { get; set; }
    public string DisplayName { get; set; } = "Unassigned";

    [JsonIgnore]
    public bool IsAssigned => Source != HotkeySource.None;

    public HotkeyBinding Clone() => (HotkeyBinding)MemberwiseClone();

    public void Normalize(HotkeyAction action)
    {
        Action = action;

        if (!Enum.IsDefined(Source) || Source == HotkeySource.None)
        {
            MakeUnassigned();
            return;
        }

        Modifiers = (HotkeyModifiers)((int)Modifiers & 0x0F);

        switch (Source)
        {
            case HotkeySource.WmiEvent:
                if (string.IsNullOrWhiteSpace(WmiFingerprint))
                {
                    MakeUnassigned();
                    return;
                }

                WmiFingerprint = WmiFingerprint.Trim();
                if (WmiFingerprint.Length > 600)
                    WmiFingerprint = WmiFingerprint[..600];
                ScanCode = 0;
                VirtualKey = 0;
                Extended = false;
                Modifiers = HotkeyModifiers.None;
                RawSignature = null;
                DisplayName = HotkeyText.DescribeWmi(WmiFingerprint, DisplayName);
                break;

            case HotkeySource.RawInput when !string.IsNullOrWhiteSpace(RawSignature):
                RawSignature = RawSignature.Trim();
                if (RawSignature.Length > 160)
                    RawSignature = RawSignature[..160];
                ScanCode = 0;
                VirtualKey = 0;
                Extended = false;
                WmiFingerprint = null;
                DisplayName = HotkeyText.DescribeRaw(RawSignature);
                break;

            default:
                if (Source != HotkeySource.RawInput)
                    Source = HotkeySource.KeyboardHook;
                ScanCode = Math.Clamp(ScanCode, 0, 255);
                VirtualKey = Math.Clamp(VirtualKey, 0, 255);
                if (ScanCode == 0 && VirtualKey == 0)
                {
                    MakeUnassigned();
                    return;
                }

                Extended = ScanCode > 0 && Extended;
                RawSignature = null;
                WmiFingerprint = null;
                DisplayName = HotkeyText.DescribeKeyboard(VirtualKey, ScanCode, Modifiers, Extended);
                break;
        }
    }

    public void MakeUnassigned()
    {
        Source = HotkeySource.None;
        ScanCode = 0;
        VirtualKey = 0;
        Extended = false;
        Modifiers = HotkeyModifiers.None;
        RawSignature = null;
        WmiFingerprint = null;
        DisplayName = "Unassigned";
    }

    public bool SameKeyAs(HotkeyBinding? other)
    {
        if (other is null || !IsAssigned || !other.IsAssigned)
            return false;

        bool thisRawHid = !string.IsNullOrEmpty(RawSignature);
        bool otherRawHid = !string.IsNullOrEmpty(other.RawSignature);
        if (thisRawHid || otherRawHid)
        {
            return thisRawHid && otherRawHid &&
                   Modifiers == other.Modifiers &&
                   string.Equals(RawSignature, other.RawSignature, StringComparison.Ordinal);
        }

        if (Source == HotkeySource.WmiEvent || other.Source == HotkeySource.WmiEvent)
        {
            return Source == HotkeySource.WmiEvent && other.Source == HotkeySource.WmiEvent &&
                   string.Equals(WmiFingerprint, other.WmiFingerprint, StringComparison.Ordinal);
        }

        if (Modifiers != other.Modifiers)
            return false;

        if (ScanCode > 0 && other.ScanCode > 0)
            return ScanCode == other.ScanCode && Extended == other.Extended;

        return VirtualKey > 0 && other.VirtualKey > 0 &&
               VirtualKey == other.VirtualKey && Extended == other.Extended;
    }
}

public readonly record struct HotkeyInput(
    HotkeySource Source,
    int ScanCode,
    int VirtualKey,
    bool Extended,
    HotkeyModifiers Modifiers,
    string? RawSignature = null,
    string? WmiFingerprint = null);

public readonly record struct CapturedKey(
    HotkeySource Source,
    int ScanCode,
    int VirtualKey,
    bool Extended,
    HotkeyModifiers Modifiers,
    string? RawSignature,
    string? WmiFingerprint,
    bool IsKeyDown,
    bool IsRepeat = false,
    bool IsInjected = false)
{
    public HotkeyInput ToInput() => new(Source, ScanCode, VirtualKey, Extended, Modifiers, RawSignature, WmiFingerprint);
}

public static class HotkeyActions
{
    public static readonly HotkeyAction[] All =
    {
        HotkeyAction.FanUp,
        HotkeyAction.FanDown,
        HotkeyAction.CycleProfile
    };

    public static string Title(HotkeyAction action) => action switch
    {
        HotkeyAction.FanUp => "Fan speed up (+10%)",
        HotkeyAction.FanDown => "Fan speed down (-10%)",
        HotkeyAction.CycleProfile => "Cycle profile",
        _ => "Key"
    };

    public static string Label(HotkeyAction action) => Title(action).ToUpperInvariant();
}

public static class HotkeyDefaults
{
    public const int ManualDutyMin = 20;
    public const int ManualDutyMax = 100;
    public const int ManualStep = 10;

    public static HotkeyBinding DefaultBinding(HotkeyAction action) => action switch
    {
        HotkeyAction.FanUp => Create(action, 0x3B, 0x70, "F1"),
        HotkeyAction.FanDown => Create(action, 0x3C, 0x71, "F2"),
        HotkeyAction.CycleProfile => Create(action, 0x3D, 0x72, "F3"),
        _ => new HotkeyBinding { Action = action, Source = HotkeySource.None, DisplayName = "Unassigned" }
    };

    public static List<HotkeyBinding> CreateDefaults() =>
        HotkeyActions.All.Select(DefaultBinding).ToList();

    private static HotkeyBinding Create(HotkeyAction action, int scanCode, int virtualKey, string displayName) => new()
    {
        Action = action,
        Source = HotkeySource.KeyboardHook,
        ScanCode = scanCode,
        VirtualKey = virtualKey,
        Extended = false,
        Modifiers = HotkeyModifiers.None,
        DisplayName = displayName
    };
}

public static class HotkeyMatcher
{
    public static bool Matches(HotkeyBinding? binding, in HotkeyInput input)
    {
        if (binding is null || !binding.IsAssigned)
            return false;

        if (binding.Source == HotkeySource.WmiEvent)
        {
            return input.Source == HotkeySource.WmiEvent &&
                   !string.IsNullOrEmpty(binding.WmiFingerprint) &&
                   string.Equals(binding.WmiFingerprint, input.WmiFingerprint, StringComparison.Ordinal);
        }

        if (binding.Source == HotkeySource.RawInput && !string.IsNullOrEmpty(binding.RawSignature))
        {
            return input.Source == HotkeySource.RawInput &&
                   string.Equals(binding.RawSignature, input.RawSignature, StringComparison.Ordinal) &&
                   input.Modifiers == binding.Modifiers;
        }

        if (input.Source == HotkeySource.WmiEvent || !string.IsNullOrEmpty(input.RawSignature))
            return false;

        if (input.Modifiers != binding.Modifiers)
            return false;

        if (binding.ScanCode > 0)
            return input.ScanCode == binding.ScanCode && input.Extended == binding.Extended;

        return binding.VirtualKey > 0 &&
               input.VirtualKey == binding.VirtualKey &&
               input.Extended == binding.Extended;
    }

    public static HotkeyBinding? Find(IReadOnlyList<HotkeyBinding>? bindings, in HotkeyInput input)
    {
        if (bindings is null)
            return null;

        foreach (HotkeyBinding binding in bindings)
        {
            if (Matches(binding, input))
                return binding;
        }

        return null;
    }
}

public static class HotkeyText
{
    public static bool IsModifierKey(int virtualKey) => virtualKey is
        0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0x5D or
        0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    public static string FormatCombo(HotkeyModifiers modifiers, string keyName)
    {
        var parts = new List<string>(5);
        if ((modifiers & HotkeyModifiers.Control) != 0)
            parts.Add("CTRL");
        if ((modifiers & HotkeyModifiers.Alt) != 0)
            parts.Add("ALT");
        if ((modifiers & HotkeyModifiers.Shift) != 0)
            parts.Add("SHIFT");
        if ((modifiers & HotkeyModifiers.Win) != 0)
            parts.Add("WIN");
        parts.Add(keyName.ToUpperInvariant());
        return string.Join("+", parts);
    }

    public static string DescribeKeyboard(int virtualKey, int scanCode, HotkeyModifiers modifiers, bool extended) =>
        FormatCombo(modifiers, KeyName(virtualKey, scanCode, extended));

    public static string KeyName(int virtualKey, int scanCode, bool extended = false)
    {
        if (virtualKey >= 0x70 && virtualKey <= 0x87)
            return "F" + (virtualKey - 0x6F).ToString(CultureInfo.InvariantCulture);
        if (virtualKey >= 0x30 && virtualKey <= 0x39)
            return ((char)virtualKey).ToString(CultureInfo.InvariantCulture);
        if (virtualKey >= 0x41 && virtualKey <= 0x5A)
            return ((char)virtualKey).ToString(CultureInfo.InvariantCulture);
        if (virtualKey >= 0x60 && virtualKey <= 0x69)
            return "NUM " + (virtualKey - 0x60).ToString(CultureInfo.InvariantCulture);

        return virtualKey switch
        {
            0x08 => "BACKSPACE",
            0x09 => "TAB",
            0x0D => "ENTER",
            0x13 => "PAUSE",
            0x14 => "CAPS LOCK",
            0x1B => "ESC",
            0x20 => "SPACE",
            0x21 => "PAGE UP",
            0x22 => "PAGE DOWN",
            0x23 => "END",
            0x24 => "HOME",
            0x25 => "LEFT",
            0x26 => "UP",
            0x27 => "RIGHT",
            0x28 => "DOWN",
            0x2C => "PRINT SCREEN",
            0x2D => "INSERT",
            0x2E => "DELETE",
            0x5B or 0x5C => "WIN",
            0x5D => "MENU",
            0x6A => "NUM *",
            0x6B => "NUM +",
            0x6D => "NUM -",
            0x6E => "NUM .",
            0x6F => "NUM /",
            0x90 => "NUM LOCK",
            0x91 => "SCROLL LOCK",
            0xA6 => "BROWSER BACK",
            0xA7 => "BROWSER FORWARD",
            0xA8 => "BROWSER REFRESH",
            0xA9 => "BROWSER STOP",
            0xAA => "BROWSER SEARCH",
            0xAB => "BROWSER FAVORITES",
            0xAC => "BROWSER HOME",
            0xAD => "MUTE",
            0xAE => "VOLUME DOWN",
            0xAF => "VOLUME UP",
            0xB0 => "MEDIA NEXT",
            0xB1 => "MEDIA PREVIOUS",
            0xB2 => "MEDIA STOP",
            0xB3 => "MEDIA PLAY",
            0xB4 => "LAUNCH MAIL",
            0xB5 => "LAUNCH MEDIA",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => scanCode > 0 ? $"KEY {scanCode:X2}" : "KEY"
        };
    }

    public static string DescribeRaw(string? signature)
    {
        if (string.IsNullOrWhiteSpace(signature))
            return "RAW KEY";
        string value = signature.Trim();
        if (value.StartsWith("HID:", StringComparison.OrdinalIgnoreCase))
            value = value[4..];
        return "HID " + value.Replace('-', ' ').ToUpperInvariant();
    }

    public static string DescribeWmi(string? fingerprint, string? fallbackName = null)
    {
        if (!string.IsNullOrWhiteSpace(fallbackName) &&
            !fallbackName.Equals("WMI key", StringComparison.OrdinalIgnoreCase))
        {
            return fallbackName.ToUpperInvariant();
        }

        if (string.IsNullOrWhiteSpace(fingerprint))
            return "WMI KEY";

        int split = fingerprint.IndexOf('|');
        string className = split > 0 ? fingerprint[..split] : fingerprint;
        return ("WMI " + className).ToUpperInvariant();
    }
}
