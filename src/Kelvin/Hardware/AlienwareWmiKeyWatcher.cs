using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;

namespace Kelvin.Hardware;

public sealed record WmiKeyNotification(string ClassName, string Fingerprint, string DisplayName);

/// <summary>
/// Fallback capture path for keys that Windows never sees. It looks for
/// keyboard notification classes in root\WMI whose names contain AWCC,
/// Alienware, AlienFX, or Dell plus Event, Key, Hotkey, Button, or Notify.
/// This model has no such class, so the watcher stays idle; the scan still
/// runs off the UI thread and never blocks normal hook/Raw Input capture.
/// </summary>
public sealed class AlienwareWmiKeyWatcher : IDisposable
{
    private const string WmiNamespace = @"root\WMI";

    private static readonly Regex EventClassPattern = new(
        @"^(?=.*(AWCC|Alienware|AlienFX|Dell))(?=.*(Event|Key|Hotkey|Button|Notify)).*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly object _gate = new();
    private readonly List<ManagementEventWatcher> _watchers = new();
    private CancellationTokenSource? _cts;
    private bool _listening;
    private bool _disposed;

    public event Action<WmiKeyNotification>? KeyEvent;

    public bool IsListening
    {
        get
        {
            lock (_gate)
            {
                return _listening;
            }
        }
    }

    public void BeginListening()
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_disposed || _listening)
                return;
            _listening = true;
            cts = new CancellationTokenSource();
            _cts = cts;
        }

        Task.Run(() => StartCore(cts.Token));
    }

    public void StopListening()
    {
        CancellationTokenSource? cts;
        List<ManagementEventWatcher> watchers;
        lock (_gate)
        {
            _listening = false;
            cts = _cts;
            _cts = null;
            watchers = new List<ManagementEventWatcher>(_watchers);
            _watchers.Clear();
        }

        try
        {
            cts?.Cancel();
        }
        catch
        {
        }

        foreach (ManagementEventWatcher watcher in watchers)
        {
            try
            {
                watcher.Stop();
            }
            catch
            {
            }

            try
            {
                watcher.Dispose();
            }
            catch
            {
            }
        }

        cts?.Dispose();
    }

    private void StartCore(CancellationToken token)
    {
        try
        {
            List<string> classes = DiscoverClasses(token);
            foreach (string className in classes)
            {
                if (token.IsCancellationRequested)
                    break;

                var scope = new ManagementScope(WmiNamespace);
                var query = new EventQuery(
                    "SELECT * FROM __InstanceOperationEvent WITHIN 0.5 WHERE TargetInstance ISA '" + className + "'");
                var watcher = new ManagementEventWatcher(scope, query);
                watcher.EventArrived += (_, args) => OnArrived(className, args);
                watcher.Start();

                bool keep;
                lock (_gate)
                {
                    keep = !token.IsCancellationRequested && _listening;
                    if (keep)
                        _watchers.Add(watcher);
                }

                if (!keep)
                {
                    try
                    {
                        watcher.Stop();
                    }
                    catch
                    {
                    }

                    watcher.Dispose();
                    break;
                }
            }
        }
        catch
        {
            // WMI is optional. A failure leaves the hook and Raw Input active.
        }
    }

    private static List<string> DiscoverClasses(CancellationToken token)
    {
        var result = new List<string>();
        try
        {
            var scope = new ManagementScope(WmiNamespace);
            var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM meta_class"));
            using ManagementObjectCollection collection = searcher.Get();
            foreach (ManagementBaseObject item in collection)
            {
                if (token.IsCancellationRequested)
                    break;
                try
                {
                    if (item["__CLASS"] is string name &&
                        EventClassPattern.IsMatch(name) &&
                        !result.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(name);
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        return result;
    }

    private void OnArrived(string className, EventArrivedEventArgs args)
    {
        try
        {
            string operation = args.NewEvent.ClassPath?.ClassName ?? string.Empty;
            if (operation.Contains("Deletion", StringComparison.OrdinalIgnoreCase))
                return;

            if (args.NewEvent["TargetInstance"] is not ManagementBaseObject target)
                return;

            var properties = new List<string>();
            foreach (PropertyData property in target.Properties)
            {
                string name = property.Name;
                if (name is "__CLASS" or "__PATH" or "__NAMESPACE" or "__SERVER" or "__DERIVATION" or "InstanceName" or "Active")
                    continue;

                object? value = null;
                try
                {
                    value = property.Value;
                }
                catch
                {
                }

                if (value is null)
                    continue;

                string text = value is Array array
                    ? string.Join(",", array.Cast<object?>().Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)))
                    : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                properties.Add($"{name}={text}");
            }

            properties.Sort(StringComparer.Ordinal);
            string fingerprint = className + "|" + string.Join(";", properties);
            if (fingerprint.Length > 600)
                fingerprint = fingerprint[..600];

            KeyEvent?.Invoke(new WmiKeyNotification(className, fingerprint, "WMI key"));
        }
        catch
        {
            // WMI callbacks run on background threads; never let one escape.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopListening();
        KeyEvent = null;
    }
}
