using System;
using System.IO;


using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kelvin.Core;
using Kelvin.Data;
using Kelvin.UI;
using Kelvin.UI.Views;

namespace UiSmoke;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        string outDir = Path.Combine(AppContext.BaseDirectory, "out");
        Directory.CreateDirectory(outDir);

        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Kelvin;component/UI/Styles/Theme.xaml", UriKind.Absolute)
            });

            string dataDir = Path.Combine(Path.GetTempPath(), "KelvinUiSmoke", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dataDir);
            SettingsStore settings = SettingsStore.Load(Path.Combine(dataDir, "data"));
            ProfileStore profiles = ProfileStore.Load(Path.Combine(dataDir, "data"));
            Logger logger = new(Path.Combine(dataDir, "data", "logs"));

            var view = new SettingsView();
            view.Initialize(settings, logger);
            Render(view, 802, 498, Path.Combine(outDir, "settings.png"));

            var overlay = new HotkeyOverlay();
            overlay.ShowOutcome(new HotkeyOutcome
            {
                Action = HotkeyAction.FanUp,
                Profile = ProfileNames.Manual,
                ManualDuty = 70,
                CpuPercent = 70,
                GpuPercent = 70
            });
            overlay.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            RenderElement((FrameworkElement)overlay.Content, 300, 100, Path.Combine(outDir, "overlay_manual.png"));

            overlay.ShowOutcome(new HotkeyOutcome
            {
                Action = HotkeyAction.CycleProfile,
                Profile = ProfileNames.Balanced,
                CpuPercent = 45,
                GpuPercent = 38
            });
            overlay.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            RenderElement((FrameworkElement)overlay.Content, 300, 100, Path.Combine(outDir, "overlay_profile.png"));

            overlay.ClosePermanently();
            Console.WriteLine("UI smoke render complete: " + outDir);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Render(FrameworkElement view, double width, double height, string path)
    {
        var host = new Border
        {
            Width = width,
            Height = height,
            Background = (Brush)Application.Current.FindResource("BgBrush"),
            Child = view
        };

        host.Measure(new Size(width, height));
        host.Arrange(new Rect(0, 0, width, height));
        host.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        host.UpdateLayout();

        RenderElement(host, width, height, path);
        host.Child = null;
    }

    private static void RenderElement(FrameworkElement element, double width, double height, string path)
    {
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (FileStream stream = File.Create(path))
        {
            encoder.Save(stream);
        }
        Console.WriteLine("rendered " + Path.GetFileName(path));
    }
}
