using System.Globalization;
using System.IO;
using System.Text;

namespace Kelvin.Data;

public sealed record LogSample(
    DateTime Timestamp,
    double? CpuTempC,
    double? GpuTempC,
    int? CpuRpm,
    int? GpuRpm,
    int? CpuDuty,
    int? GpuDuty,
    string Profile,
    bool Fault);

/// <summary>
/// Appends events and one sample per minute to %AppData%\Kelvin\logs.
/// Keeps today and the six previous days.
/// </summary>
public sealed class Logger
{
    private const int RetentionDays = 7;
    private readonly object _gate = new();
    private readonly string _directory;
    private DateTime _lastPruneDate = DateTime.MinValue;

    public string DirectoryPath => _directory;
    public string? LastError { get; private set; }

    public Logger(string? directory = null, DateTime? now = null)
    {
        _directory = directory ?? Path.Combine(AppPaths.DataDirectory, "logs");
        AppPaths.EnsureDirectory(_directory);
        Prune(now ?? DateTime.Now);
    }

    public void Info(string message) => WriteEvent("INFO", message);

    public void Warn(string message) => WriteEvent("WARN", message);

    public void Error(string message) => WriteEvent("ERROR", message);

    public void Sample(DateTime timestamp, double? cpuTempC, double? gpuTempC, int? cpuRpm, int? gpuRpm,
        int? cpuDuty, int? gpuDuty, string profile, bool fault)
    {
        string line = string.Create(CultureInfo.InvariantCulture,
            $"{timestamp:yyyy-MM-dd HH:mm:ss} SAMPLE cpu={FmtTemp(cpuTempC)} gpu={FmtTemp(gpuTempC)} cpuRpm={FmtInt(cpuRpm)} gpuRpm={FmtInt(gpuRpm)} cpuDuty={FmtInt(cpuDuty)} gpuDuty={FmtInt(gpuDuty)} profile={profile} fault={(fault ? 1 : 0)}");

        lock (_gate)
        {
            DateTime today = timestamp.Date;
            if (today != _lastPruneDate)
                Prune(timestamp);
            AppendLine(timestamp, line);
        }
    }

    public IReadOnlyList<LogSample> ReadRecentSamples(int max = 300)
    {
        if (max <= 0)
            return Array.Empty<LogSample>();

        var result = new List<LogSample>(Math.Min(max, 300));
        lock (_gate)
        {
            try
            {
                var files = new DirectoryInfo(_directory)
                    .GetFiles("kelvin-*.log")
                    .OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (FileInfo file in files)
                {
                    string[] lines;
                    using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    }

                    for (int i = lines.Length - 1; i >= 0 && result.Count < max; i--)
                    {
                        LogSample? sample = ParseSampleLine(lines[i].TrimEnd('\r'));
                        if (sample is not null)
                            result.Add(sample);
                    }

                    if (result.Count >= max)
                        break;
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        return result;
    }

    public void Prune(DateTime now)
    {
        lock (_gate)
        {
            _lastPruneDate = now.Date;
            try
            {
                DateTime oldest = now.Date.AddDays(-(RetentionDays - 1));
                foreach (FileInfo file in new DirectoryInfo(_directory).GetFiles("kelvin-*.log"))
                {
                    if (file.LastWriteTime < oldest || TryGetFileDate(file.Name, out DateTime fileDate) && fileDate < oldest)
                        file.Delete();
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }
    }

    private static bool TryGetFileDate(string fileName, out DateTime date)
    {
        date = default;
        string name = Path.GetFileNameWithoutExtension(fileName);
        if (!name.StartsWith("kelvin-", StringComparison.OrdinalIgnoreCase))
            return false;
        return DateTime.TryParseExact(name["kelvin-".Length..], "yyyyMMdd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date);
    }

    private void WriteEvent(string level, string message)
    {
        string clean = message.Replace("\r", " ").Replace("\n", " ");
        DateTime now = DateTime.Now;
        string line = string.Create(CultureInfo.InvariantCulture, $"{now:yyyy-MM-dd HH:mm:ss} {level} {clean}");
        lock (_gate)
        {
            try
            {
                AppendLine(now, line);
            }
            catch
            {
                // Logging must never take the app down.
            }
        }
    }

    private void AppendLine(DateTime timestamp, string line)
    {
        try
        {
            string path = Path.Combine(_directory, $"kelvin-{timestamp:yyyyMMdd}.log");
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.WriteLine(line);
            LastError = null;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    private static string FmtTemp(double? value) =>
        value.HasValue && double.IsFinite(value.Value)
            ? value.Value.ToString("0.0", CultureInfo.InvariantCulture)
            : "n/a";

    private static string FmtInt(int? value) =>
        value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "n/a";

    private static LogSample? ParseSampleLine(string line)
    {
        int marker = line.IndexOf(" SAMPLE ", StringComparison.Ordinal);
        if (marker < 0)
            return null;

        if (!DateTime.TryParseExact(line[..marker], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime timestamp))
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string token in line[(marker + 8)..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = token.IndexOf('=');
            if (eq > 0)
                values[token[..eq]] = token[(eq + 1)..];
        }

        return new LogSample(
            timestamp,
            ParseDouble(values, "cpu"),
            ParseDouble(values, "gpu"),
            ParseInt(values, "cpuRpm"),
            ParseInt(values, "gpuRpm"),
            ParseInt(values, "cpuDuty"),
            ParseInt(values, "gpuDuty"),
            values.TryGetValue("profile", out string? profile) ? profile : string.Empty,
            values.TryGetValue("fault", out string? fault) && fault == "1");
    }

    private static double? ParseDouble(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out string? text) &&
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : null;

    private static int? ParseInt(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out string? text) &&
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : null;
}
