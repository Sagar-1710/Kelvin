using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Kelvin.Data;

namespace Kelvin.Core;

public sealed record AwccConflictInfo(string Kind, string Message);

/// <summary>
/// Detects a hotkey that AWCC already owns. AWCC stores its overlay shortcut
/// in OrchestratorSettings.json as ShortcutKey (virtual key) and ModifierKeys
/// (Alt=1, Control=2, Shift=4). The default is Ctrl+Shift+O.
/// </summary>
public static class AwccConflictDetector
{
    private const int DefaultOverlayKey = 0x4F; // O
    private const int DefaultOverlayModifiers = 6; // Ctrl+Shift

    private static readonly string[] AwccProcesses =
    {
        "AWCC", "AWCCOverlay", "AlienFXSubAgent", "AWCC.UCSubAgent"
    };

    public static bool IsAwccRunning()
    {
        foreach (string name in AwccProcesses)
        {
            try
            {
                if (Process.GetProcessesByName(name).Length > 0)
                    return true;
            }
            catch
            {
            }
        }

        return false;
    }

    public static HotkeyBinding? ReadOverlayShortcut(string? localAppData = null)
    {
        int shortcutKey = DefaultOverlayKey;
        int modifierKeys = DefaultOverlayModifiers;

        try
        {
            string root = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string path = Path.Combine(root, "Alienware", "Alienware Command Center", "Core", "OrchestratorSettings.json");
            if (File.Exists(path))
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetInt(document.RootElement, "ShortcutKey", out int key))
                        shortcutKey = key;
                    if (TryGetInt(document.RootElement, "ModifierKeys", out int mods))
                        modifierKeys = mods;
                }
            }
        }
        catch
        {
        }

        if (shortcutKey <= 0 || shortcutKey > 255)
            return null;

        HotkeyModifiers modifiers = (HotkeyModifiers)(modifierKeys & 0x0F);
        return new HotkeyBinding
        {
            Source = HotkeySource.KeyboardHook,
            VirtualKey = shortcutKey,
            Modifiers = modifiers,
            DisplayName = HotkeyText.DescribeKeyboard(shortcutKey, 0, modifiers, false)
        };
    }

    public static AwccConflictInfo? Check(HotkeyBinding? binding, string? localAppData = null, bool? awccRunning = null)
    {
        if (binding is null || !binding.IsAssigned)
            return null;

        bool running = awccRunning ?? IsAwccRunning();
        if (!running)
            return null;

        HotkeyBinding? overlay = ReadOverlayShortcut(localAppData);
        if (overlay is null)
            return null;

        if (binding.Source is HotkeySource.WmiEvent or HotkeySource.RawInput &&
            !string.IsNullOrEmpty(binding.RawSignature))
        {
            return null;
        }

        if (binding.VirtualKey > 0 &&
            binding.VirtualKey == overlay.VirtualKey &&
            binding.Modifiers == overlay.Modifiers)
        {
            return new AwccConflictInfo(
                "AWCC overlay shortcut",
                $"AWCC also uses {overlay.DisplayName} for its overlay shortcut.");
        }

        return null;
    }

    private static bool TryGetInt(JsonElement element, string name, out int value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out JsonElement property))
            return false;
        if (property.ValueKind == JsonValueKind.Number)
            return property.TryGetInt32(out value);
        if (property.ValueKind == JsonValueKind.String)
            return int.TryParse(property.GetString(), out value);
        return false;
    }
}
