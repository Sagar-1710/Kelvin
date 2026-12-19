using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Kelvin.Core;
using Kelvin.Data;

namespace Kelvin.UI;

/// <summary>
/// Small topmost overlay shown for one second after a fan key action. It never
/// takes focus and does not receive mouse clicks, so keys and games keep focus.
/// </summary>
public partial class HotkeyOverlay : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private readonly DispatcherTimer _hideTimer;
    private bool _closing;

    public HotkeyOverlay()
    {
        InitializeComponent();

        _hideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _hideTimer.Tick += (_, _) => StartHide();

        SourceInitialized += OnSourceInitialized;
        Closing += (_, e) =>
        {
            if (_closing)
                return;
            e.Cancel = true;
            _hideTimer.Stop();
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
            Hide();
        };
    }

    public void ShowOutcome(HotkeyOutcome outcome)
    {
        if (_closing)
            return;

        _hideTimer.Stop();

        bool cycle = outcome.Action == HotkeyAction.CycleProfile;
        KindText.Text = cycle ? "Profile" : "Fan speed";
        ProfileText.Text = outcome.Profile;

        int cpu = Math.Clamp(outcome.CpuPercent, 0, 100);
        int gpu = Math.Clamp(outcome.GpuPercent, 0, 100);
        PercentText.Text = $"{Math.Max(cpu, gpu)}%";
        DetailText.Text = $"CPU {cpu}%  GPU {gpu}%";

        Rect work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left, work.Right - Width - 18);
        Top = Math.Max(work.Top, work.Bottom - Height - 18);

        if (!IsVisible)
            Show();

        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        _hideTimer.Start();
    }

    private void StartHide()
    {
        _hideTimer.Stop();
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(120));
        fade.Completed += (_, _) =>
        {
            if (_hideTimer.IsEnabled || _closing)
                return;
            Hide();
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
        };
        BeginAnimation(OpacityProperty, fade);
    }

    public void ClosePermanently()
    {
        _closing = true;
        _hideTimer.Stop();
        BeginAnimation(OpacityProperty, null);
        Close();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        int style = GetWindowLong(handle, GwlExStyle);
        style |= WsExNoActivate | WsExToolWindow | WsExTransparent;
        SetWindowLong(handle, GwlExStyle, style);
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
