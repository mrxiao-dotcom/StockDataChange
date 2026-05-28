using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace StockDataConverter;

public partial class MainWindow : Window
{
    private CancellationTokenSource? _cts;
    private readonly string _configPath;

    public MainWindow()
    {
        InitializeComponent();
        _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.txt");
        LoadSettings();
    }

    private void LoadSettings()
    {
        if (File.Exists(_configPath))
        {
            try
            {
                var lines = File.ReadAllLines(_configPath);
                foreach (var line in lines)
                {
                    var parts = line.Split('=', 2);
                    if (parts.Length == 2)
                    {
                        switch (parts[0].Trim())
                        {
                            case "SourcePath":
                                SourcePathBox.Text = parts[1].Trim();
                                break;
                            case "FactorPath":
                                FactorPathBox.Text = parts[1].Trim();
                                break;
                            case "OutputPath":
                                OutputPathBox.Text = parts[1].Trim();
                                break;
                        }
                    }
                }
            }
            catch { }
        }
    }

    private void SaveSettings()
    {
        try
        {
            var lines = new[]
            {
                $"SourcePath={SourcePathBox.Text}",
                $"FactorPath={FactorPathBox.Text}",
                $"OutputPath={OutputPathBox.Text}"
            };
            File.WriteAllLines(_configPath, lines);
        }
        catch { }
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择数据源目录" };
        if (dialog.ShowDialog() == true)
        {
            SourcePathBox.Text = dialog.FolderName;
            SaveSettings();
        }
    }

    private void BrowseFactor_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择复权因子目录" };
        if (dialog.ShowDialog() == true)
        {
            FactorPathBox.Text = dialog.FolderName;
            SaveSettings();
        }
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择输出目录" };
        if (dialog.ShowDialog() == true)
        {
            OutputPathBox.Text = dialog.FolderName;
            SaveSettings();
        }
    }

    private async void StartConversion_Click(object sender, RoutedEventArgs e)
    {
        var sourceDir = SourcePathBox.Text;
        var factorDir = FactorPathBox.Text;
        var outputDir = OutputPathBox.Text;

        if (string.IsNullOrWhiteSpace(sourceDir) ||
            string.IsNullOrWhiteSpace(factorDir) ||
            string.IsNullOrWhiteSpace(outputDir))
        {
            Log("错误: 请填写所有路径");
            return;
        }

        SaveSettings();
        StartButton.IsEnabled = false;
        _cts = new CancellationTokenSource();

        try
        {
            await Task.Run(() => ConvertData(sourceDir, factorDir, outputDir, _cts.Token), _cts.Token);
        }
        catch (OperationCanceledException)
        {
            Log("已取消转换");
        }
        catch (Exception ex)
        {
            Log($"错误: {ex.Message}");
        }
        finally
        {
            StartButton.IsEnabled = true;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void StopConversion_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
    }

    private void Log(string message)
    {
        Dispatcher.Invoke(() =>
        {
            LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\n");
            LogBox.ScrollToEnd();
        });
    }

    private void UpdateProgress(int current, int total, string? itemName = null)
    {
        Dispatcher.Invoke(() =>
        {
            if (total > 0)
                ProgressBar.Value = (double)current / total * 100;
            ProgressText.Text = itemName != null
                ? $"正在处理: {current}/{total} - {itemName}"
                : $"进度: {current}/{total}";
        });
    }

    private void ConvertData(string sourceDir, string factorDir, string outputDir, CancellationToken ct)
    {
        Log("开始转换...");

        if (!Directory.Exists(outputDir))
            Directory.CreateDirectory(outputDir);

        var csvFiles = Directory.GetFiles(sourceDir, "*.csv");
        if (csvFiles.Length == 0)
        {
            Log("未找到CSV文件");
            return;
        }

        Log($"找到 {csvFiles.Length} 个CSV文件");
        int processed = 0;

        foreach (var csvFile in csvFiles)
        {
            ct.ThrowIfCancellationRequested();

            var fileName = Path.GetFileNameWithoutExtension(csvFile);
            Log($"处理: {fileName}");

            try
            {
                ConvertFile(csvFile, factorDir, outputDir);
                Log($"完成: {fileName}");
            }
            catch (Exception ex)
            {
                Log($"错误 {fileName}: {ex.Message}");
            }

            processed++;
            UpdateProgress(processed, csvFiles.Length, fileName);
        }

        Log("转换完成!");
        UpdateProgress(csvFiles.Length, csvFiles.Length);
    }

    private void ConvertFile(string csvFile, string factorDir, string outputDir)
    {
        var lines = File.ReadAllLines(csvFile);
        if (lines.Length < 2) return;

        var header = lines[0].Split(',');
        int timeIdx = Array.IndexOf(header, "时间");
        int codeIdx = Array.IndexOf(header, "代码");
        int openIdx = Array.IndexOf(header, "开盘价");
        int closeIdx = Array.IndexOf(header, "收盘价");
        int highIdx = Array.IndexOf(header, "最高价");
        int lowIdx = Array.IndexOf(header, "最低价");
        int volIdx = Array.IndexOf(header, "成交量");
        int amountIdx = Array.IndexOf(header, "成交额");

        var code = lines[1].Split(',')[codeIdx].ToUpper();
        var factorFile = FindFactorFile(code, factorDir);
        var factors = LoadFactors(factorFile);

        var records = new List<string>();
        var sortedDates = factors.Keys.OrderByDescending(d => d).ToList();

        // 获取最新因子（因子文件中日期最大的那个）作为基准
        double latestFactor = sortedDates.Count > 0 ? factors[sortedDates[0]] : 1.0;

        for (int i = 1; i < lines.Length; i++)
        {
            var values = lines[i].Split(',');
            if (values.Length <= Math.Max(Math.Max(Math.Max(Math.Max(Math.Max(openIdx, closeIdx), highIdx), lowIdx), volIdx), amountIdx))
                continue;

            var timeStr = values[timeIdx];
            if (!DateTime.TryParse(timeStr, out var dt))
                continue;

            var dateStr = dt.ToString("yyyyMMdd");
            var dateInt = int.Parse(dateStr);

            // 获取当日因子
            var currentFactor = GetFactorForDate(dateInt, sortedDates, factors);

            // 前复权公式: factor = 当日因子 / 最新因子
            // 前复权价格 = 原始价格 × factor
            double ratio = latestFactor > 0 ? currentFactor / latestFactor : 1.0;

            var open = double.Parse(values[openIdx]) * ratio;
            var close = double.Parse(values[closeIdx]) * ratio;
            var high = double.Parse(values[highIdx]) * ratio;
            var low = double.Parse(values[lowIdx]) * ratio;
            var vol = double.Parse(values[volIdx]);
            var amount = double.Parse(values[amountIdx]) * ratio;

            var beginTime = dt.AddMinutes(-30);
            var timestamp = new DateTimeOffset(beginTime).ToUnixTimeSeconds();

            records.Add($@"  {{
    ""S"": ""{code.ToUpper()}"",
    ""T"": {timestamp},
    ""O"": {open:F2},
    ""H"": {high:F2},
    ""L"": {low:F2},
    ""C"": {close:F2},
    ""V"": {(long)vol},
    ""A"": {amount:F2},
    ""B"": ""{beginTime:yyyy-MM-dd HH:mm:ss}"",
    ""E"": ""{dt:yyyy-MM-dd HH:mm:ss}"",
    ""BeginTime"": ""{beginTime:yyyy-MM-ddTHH:mm:ss}"",
    ""EndTime"": ""{dt:yyyy-MM-ddTHH:mm:ss}""
  }}");
        }

        if (records.Count > 0)
        {
            var outputFile = Path.Combine(outputDir, $"{code.ToUpper().Replace("SZ", "").Replace("SH", "")}.json");
            var json = "[\n" + string.Join(",\n", records) + "\n]";
            File.WriteAllText(outputFile, json);
        }
    }

    private string FindFactorFile(string code, string factorDir)
    {
        var cleanCode = code.ToUpper().Replace("SZ", "").Replace("SH", "");
        var suffix = code.ToUpper().Contains("SZ") ? ".SZ" : (code.ToUpper().Contains("SH") ? ".SH" : ".SZ");

        var possibleNames = new[]
        {
            $"{cleanCode}{suffix}",
            $"{code.ToUpper()}",
            $"{cleanCode}.SZ",
            $"{cleanCode}.SH"
        };

        foreach (var name in possibleNames)
        {
            var path = Path.Combine(factorDir, $"{name}.csv");
            if (File.Exists(path))
                return path;
        }

        return string.Empty;
    }

    private Dictionary<int, double> LoadFactors(string factorFile)
    {
        var factors = new Dictionary<int, double>();

        if (string.IsNullOrEmpty(factorFile) || !File.Exists(factorFile))
            return factors;

        var lines = File.ReadAllLines(factorFile);
        foreach (var line in lines.Skip(1))
        {
            var parts = line.Split(',');
            if (parts.Length >= 3 && int.TryParse(parts[1], out var date) && double.TryParse(parts[2], out var factor))
            {
                factors[date] = factor;
            }
        }

        return factors;
    }

    private double GetFactorForDate(int date, List<int> sortedDates, Dictionary<int, double> factors)
    {
        foreach (var d in sortedDates)
        {
            if (d <= date)
                return factors[d];
        }

        if (sortedDates.Count > 0)
            return factors[sortedDates[^1]];

        return 1.0;
    }
}
