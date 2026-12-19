using System.Windows;
using System.Windows.Controls;
using Kelvin.Data;

namespace Kelvin.UI.Views;

public partial class CurvesView : UserControl
{
    private ProfileStore? _profiles;
    private SettingsStore? _settings;
    private Logger? _logger;
    private Action? _onChanged;
    private FanChannel _channel = FanChannel.Cpu;
    private bool _ready;
    private bool _suppressFan;

    public CurvesView()
    {
        InitializeComponent();
        Editor.CurveCommitted += (_, _) => SaveCustomCurve();
    }

    public void Initialize(ProfileStore profiles, SettingsStore settings, Logger logger, Action onChanged)
    {
        _profiles = profiles;
        _settings = settings;
        _logger = logger;
        _onChanged = onChanged;

        _suppressFan = true;
        CpuRadio.IsChecked = true;
        _suppressFan = false;
        _channel = FanChannel.Cpu;
        _ready = true;
        RefreshFromSettings();
    }

    public void RefreshFromSettings()
    {
        if (!_ready || _profiles is null || _settings is null)
            return;

        AppSettings settings = _settings.Snapshot();
        FanProfile custom = _profiles.GetProfile(ProfileNames.Custom);
        List<FanCurvePoint> curve = _channel == FanChannel.Cpu ? custom.CpuCurve : custom.GpuCurve;
        Editor.LoadCurve(curve, _channel, settings.Unit);
    }

    private void Fan_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressFan || !_ready)
            return;

        _channel = ReferenceEquals(sender, GpuRadio) ? FanChannel.Gpu : FanChannel.Cpu;
        RefreshFromSettings();
    }

    private void SaveCustomCurve()
    {
        if (!_ready || _profiles is null)
            return;

        List<FanCurvePoint> curve = Editor.GetCurve();
        if (!_profiles.UpdateCustomCurve(_channel, curve))
            _logger?.Warn("Could not save the custom curve: " + _profiles.LastError);

        _onChanged?.Invoke();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _profiles is null)
            return;

        if (!_profiles.ResetCustom())
            _logger?.Warn("Could not reset the custom curves: " + _profiles.LastError);

        RefreshFromSettings();
        _onChanged?.Invoke();
    }
}
