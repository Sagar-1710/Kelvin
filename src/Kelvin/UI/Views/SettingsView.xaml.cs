using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Kelvin.Core;
using Kelvin.Data;

namespace Kelvin.UI.Views;

public partial class SettingsView : UserControl
{
    private SettingsStore? _settings;
    private Logger? _logger;
    private HotkeyManager? _hotkeys;
    private HotkeyAction? _learningAction;
    private HotkeyAction? _conflictAction;
    private bool _loading;

    public event EventHandler? SettingsChanged;

    public SettingsView()
    {
        InitializeComponent();
    }

    public void Initialize(SettingsStore settings, Logger logger, HotkeyManager? hotkeys = null)
    {
        _settings = settings;
        _logger = logger;
        _hotkeys = hotkeys;
        if (_hotkeys is not null)
            _hotkeys.LearningFinished += OnHotkeyLearningFinished;

        _loading = true;
        LoadControls();
        _loading = false;
    }

    public void RefreshFromSettings()
    {
        if (_settings is null)
            return;
        _loading = true;
        LoadControls();
        _loading = false;
    }

    private void LoadControls()
    {
        if (_settings is null)
            return;

        AppSettings s = _settings.Snapshot();
        StartWithWindowsToggle.IsChecked = s.StartWithWindows;
        StartMinimizedToggle.IsChecked = s.StartMinimized;
        CelsiusRadio.IsChecked = s.Unit == TemperatureUnit.Celsius;
        FahrenheitRadio.IsChecked = s.Unit == TemperatureUnit.Fahrenheit;

        string unit = TemperatureMath.UnitSuffix(s.Unit);
        CpuPanicUnit.Text = unit;
        GpuPanicUnit.Text = unit;
        CpuPanicBox.Text = FormatTemp(s.CpuPanicC, s.Unit);
        GpuPanicBox.Text = FormatTemp(s.GpuPanicC, s.Unit);

        DefaultExitRadio.IsChecked = s.ExitBehavior == ExitBehavior.RestoreDefault;
        MaxExitRadio.IsChecked = s.ExitBehavior == ExitBehavior.MaxFans;

        UpdateHotkeyRows();
    }

    private void UpdateHotkeyRows()
    {
        if (_settings is null)
            return;

        AppSettings s = _settings.Snapshot();
        UpdateHotkeyRow(s, HotkeyAction.FanUp, HotkeyFanUpKey, HotkeyFanUpButton);
        UpdateHotkeyRow(s, HotkeyAction.FanDown, HotkeyFanDownKey, HotkeyFanDownButton);
        UpdateHotkeyRow(s, HotkeyAction.CycleProfile, HotkeyCycleKey, HotkeyCycleButton);
    }

    private void UpdateHotkeyRow(AppSettings settings, HotkeyAction action, Controls.SpacedText keyText, Button button)
    {
        HotkeyBinding? slot = settings.Hotkeys.FirstOrDefault(h => h.Action == action);
        bool learning = _learningAction == action;
        bool assigned = slot?.IsAssigned == true;

        keyText.Text = learning ? "PRESS A KEY" : assigned ? slot!.DisplayName.ToUpperInvariant() : "UNASSIGNED";
        keyText.Foreground = (Brush)FindResource(learning || assigned ? "TextPrimaryBrush" : "TextSecondaryBrush");
        button.Content = learning ? "CANCEL" : "ASSIGN KEY";
        button.IsEnabled = _learningAction is null || learning;
    }

    private static string FormatTemp(double celsius, TemperatureUnit unit) =>
        Math.Round(TemperatureMath.ToDisplay(celsius, unit), MidpointRounding.AwayFromZero)
            .ToString("0", CultureInfo.InvariantCulture);

    private void ShowStatus(string? message, bool error)
    {
        StatusText.Text = message ?? string.Empty;
        StatusText.Foreground = (Brush)FindResource(error ? "AccentBrush" : "TextSecondaryBrush");
        StatusText.ToolTip = string.IsNullOrEmpty(message) ? null : message;
    }

    private void ShowHotkeyMessage(string? message, bool error = false, HotkeyAction? conflictAction = null)
    {
        _conflictAction = conflictAction;
        bool visible = !string.IsNullOrEmpty(message);
        HotkeyMessagePanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        HotkeyMessageText.Text = message ?? string.Empty;
        HotkeyMessageText.Foreground = (Brush)FindResource(error
            ? "AccentBrush"
            : conflictAction.HasValue ? "TextPrimaryBrush" : "TextSecondaryBrush");
        HotkeyConflictButton.Visibility = conflictAction.HasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StartWithWindows_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings is null)
            return;

        bool want = StartWithWindowsToggle.IsChecked == true;
        if (!AutoStartService.TrySetEnabled(want, out string message))
        {
            _logger?.Warn($"Auto-start update failed: {message}");
            ShowStatus("TASK SCHEDULER: " + message, true);
            _loading = true;
            StartWithWindowsToggle.IsChecked = !want;
            _loading = false;
            return;
        }

        _settings.Update(s => s.StartWithWindows = want);
        ShowStatus(null, false);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StartMinimized_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings is null)
            return;

        bool value = StartMinimizedToggle.IsChecked == true;
        _settings.Update(s => s.StartMinimized = value);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Unit_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings is null)
            return;

        TemperatureUnit unit = ReferenceEquals(sender, FahrenheitRadio) ? TemperatureUnit.Fahrenheit : TemperatureUnit.Celsius;
        _settings.Update(s => s.Unit = unit);
        _loading = true;
        LoadControls();
        _loading = false;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Exit_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings is null)
            return;

        ExitBehavior behavior = ReferenceEquals(sender, MaxExitRadio) ? ExitBehavior.MaxFans : ExitBehavior.RestoreDefault;
        _settings.Update(s => s.ExitBehavior = behavior);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Panic_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
            CommitPanic(box);
    }

    private void Panic_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box)
            return;

        if (e.Key == Key.Enter)
        {
            CommitPanic(box);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _loading = true;
            LoadControls();
            _loading = false;
            e.Handled = true;
        }
    }

    private void CommitPanic(TextBox box)
    {
        if (_loading || _settings is null)
            return;

        if (!TryParseNumber(box.Text, out double typed))
        {
            _loading = true;
            LoadControls();
            _loading = false;
            return;
        }

        AppSettings s = _settings.Snapshot();
        double celsius = TemperatureMath.FromDisplay(typed, s.Unit);
        bool isCpu = ReferenceEquals(box, CpuPanicBox);

        if (isCpu)
            _settings.Update(x => x.CpuPanicC = Math.Round(Math.Clamp(celsius, 60, 105) * 2.0) / 2.0);
        else
            _settings.Update(x => x.GpuPanicC = Math.Round(Math.Clamp(celsius, 55, 105) * 2.0) / 2.0);

        _loading = true;
        LoadControls();
        _loading = false;
        ShowStatus(null, false);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AssignFanUp_Click(object sender, RoutedEventArgs e) => ToggleLearning(HotkeyAction.FanUp);

    private void AssignFanDown_Click(object sender, RoutedEventArgs e) => ToggleLearning(HotkeyAction.FanDown);

    private void AssignCycleProfile_Click(object sender, RoutedEventArgs e) => ToggleLearning(HotkeyAction.CycleProfile);

    private void ToggleLearning(HotkeyAction action)
    {
        if (_hotkeys is null)
        {
            ShowHotkeyMessage("Key capture is not available.", true);
            return;
        }

        if (_learningAction is HotkeyAction active)
        {
            if (active == action)
                CancelHotkeyLearning();
            return;
        }

        _learningAction = action;
        UpdateHotkeyRows();
        ShowHotkeyMessage($"Press the key for {HotkeyActions.Title(action)}. Esc cancels.");
        _hotkeys.BeginLearning(action);
    }

    public void CancelHotkeyLearning()
    {
        if (_learningAction is null)
            return;

        if (_hotkeys is not null)
        {
            _hotkeys.CancelLearning();
            return;
        }

        _learningAction = null;
        UpdateHotkeyRows();
        ShowHotkeyMessage(null);
    }

    private void OnHotkeyLearningFinished(HotkeyLearningResult result)
    {
        _learningAction = null;

        if (result.Success && result.Binding is HotkeyBinding binding)
        {
            UpdateHotkeyRows();
            if (result.Conflict is AwccConflictInfo conflict)
            {
                ShowHotkeyMessage(
                    $"{HotkeyActions.Title(binding.Action)} is set to {binding.DisplayName}. {conflict.Message} Disable this key to avoid the conflict.",
                    false,
                    binding.Action);
            }
            else
            {
                ShowHotkeyMessage($"{HotkeyActions.Title(binding.Action)} is set to {binding.DisplayName}.");
            }

            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (result.TimedOut)
        {
            UpdateHotkeyRows();
            ShowHotkeyMessage("This key is handled by firmware and is not visible to Windows.", true);
        }
        else if (result.Cancelled)
        {
            UpdateHotkeyRows();
            ShowHotkeyMessage(null);
        }
        else
        {
            UpdateHotkeyRows();
            ShowHotkeyMessage(result.Error ?? "Key capture failed.", true);
        }
    }

    private void DisableConflict_Click(object sender, RoutedEventArgs e)
    {
        if (_conflictAction is not HotkeyAction action || _hotkeys is null)
            return;

        if (!_hotkeys.DisableMapping(action))
        {
            ShowHotkeyMessage("Could not save the key setting.", true);
            return;
        }

        UpdateHotkeyRows();
        ShowHotkeyMessage($"{HotkeyActions.Title(action)} is now unassigned.");
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool TryParseNumber(string text, out double value)
    {
        string trimmed = text.Trim().TrimEnd('°', 'C', 'F').Trim();
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
               || double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }
}
