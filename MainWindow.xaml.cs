using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tesseract;

namespace CODAKMarketSniper;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<Detection> _detections = new();
    private readonly DispatcherTimer _timer = new();
    private IntPtr _targetWindow = IntPtr.Zero;
    private TesseractEngine? _ocr;
    private string? _ocrSetupError;
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow()
    {
        InitializeComponent();
        ResultsGrid.ItemsSource = _detections;
        _timer.Tick += async (_, _) => await ScanOnceAsync();
        RefreshTargetWindow();
        try
        {
            _ocr = new TesseractEngine(PrepareTessdataDirectory(), "eng");
        }
        catch (Exception ex)
        {
            _ocrSetupError = ex.Message;
            StatusText.Text = "OCR SETUP NEEDED";
            Debug.WriteLine(ex);
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshTargetWindow();

    private void RefreshTargetWindow()
    {
        _targetWindow = FindBlueStacksWindow();
        WindowNameText.Text = _targetWindow == IntPtr.Zero ? "BlueStacks window not found — open the emulator" : GetWindowTitle(_targetWindow);
    }

    private static IntPtr FindBlueStacksWindow()
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;
            var title = GetWindowTitle(hWnd);
            if (title.Contains("BlueStacks", StringComparison.OrdinalIgnoreCase))
            { found = hWnd; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_ocr == null)
        {
            MessageBox.Show(
                $"OCR engine could not be initialized.{Environment.NewLine}{Environment.NewLine}{_ocrSetupError}",
                "OCR setup");
            return;
        }
        if (_targetWindow == IntPtr.Zero) RefreshTargetWindow();
        if (_targetWindow == IntPtr.Zero) { MessageBox.Show("Open BlueStacks first."); return; }
        if (!double.TryParse(MaxPriceBox.Text.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var max) || max < 0 ||
            !double.TryParse(IntervalBox.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var seconds) || seconds < 0.5)
        { MessageBox.Show("Enter a valid max price and interval (at least 0.5 sec)."); return; }

        _timer.Interval = TimeSpan.FromSeconds(seconds);
        StartButton.IsEnabled = false; StopButton.IsEnabled = true;
        StatusText.Text = "SCANNING";
        await ScanOnceAsync();
        _timer.Start();
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _timer.Stop(); StartButton.IsEnabled = true; StopButton.IsEnabled = false;
        StatusText.Text = "STOPPED";
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_targetWindow == IntPtr.Zero) RefreshTargetWindow();
        await ScanOnceAsync(showAll: true);
    }

    private async Task ScanOnceAsync(bool showAll = false)
    {
        if (_ocr == null || _targetWindow == IntPtr.Zero) return;
        try
        {
            var text = await Task.Run(() => CaptureAndRecognize(_targetWindow));
            if (text == null) { StatusText.Text = "CAPTURE FAILED"; return; }
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var max = double.TryParse(MaxPriceBox.Text.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var m) ? m : 0.03;
            var keywords = KeywordsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            int added = 0;

            foreach (var line in lines)
            {
                var match = Regex.Match(line, @"(?<!\d)(\d+[.,]\d{1,3})(?!\d)");
                if (!match.Success) continue;
                if (!double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var price)) continue;
                bool hasKeyword = keywords.Any(k => line.Contains(k, StringComparison.OrdinalIgnoreCase));
                bool isCheap = price <= max;
                if (!showAll && !isCheap && !hasKeyword) continue;
                var kind = isCheap && hasKeyword ? "PRICE + STICKER" : isCheap ? "LOW PRICE" : "STICKER KEYWORD";
                var key = $"{line}|{price.ToString(CultureInfo.InvariantCulture)}";
                if (!_seen.Add(key)) continue;
                _detections.Insert(0, new Detection(DateTime.Now.ToString("HH:mm:ss"), match.Groups[1].Value, kind, line));
                added++;
            }
            CountText.Text = $"{_detections.Count} found";
            StatusText.Text = added > 0 ? $"FOUND {added}" : "SCANNING";
            if (added > 0) System.Media.SystemSounds.Asterisk.Play();
        }
        catch (Exception ex) { StatusText.Text = "SCAN ERROR"; Debug.WriteLine(ex); }
    }

    private string? CaptureAndRecognize(IntPtr hwnd)
    {
        if (_ocr == null || !GetWindowRect(hwnd, out var r)) return null;
        int width = r.Right - r.Left, height = r.Bottom - r.Top;
        if (width <= 0 || height <= 0) return null;

        using var bitmap = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var hdc = graphics.GetHdc();
            try
            {
                if (!PrintWindow(hwnd, hdc, 0)) return null;
            }
            finally { graphics.ReleaseHdc(hdc); }
        }

        using var pix = PixConverter.ToPix(bitmap);
        using var page = _ocr.Process(pix);
        return page.GetText() ?? string.Empty;
    }

    private static string PrepareTessdataDirectory()
    {
        var executableDataPath = Path.Combine(AppContext.BaseDirectory, "Assets", "tessdata");
        if (File.Exists(Path.Combine(executableDataPath, "eng.traineddata")))
            return executableDataPath;

        const string resourceName = "CODAKMarketSniper.eng.traineddata";
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (resource == null)
            throw new FileNotFoundException(
                $"OCR model not found beside the application or embedded in it. Expected: {Path.Combine(executableDataPath, "eng.traineddata")}");

        var localDataPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CODAKMarketSniper",
            "tessdata");
        Directory.CreateDirectory(localDataPath);
        using var modelFile = File.Create(Path.Combine(localDataPath, "eng.traineddata"));
        resource.CopyTo(modelFile);
        return localDataPath;
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop(); _ocr?.Dispose();
        base.OnClosed(e);
    }

    public record Detection(string Time, string Price, string Match, string Text);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    private static string GetWindowTitle(IntPtr hWnd)
    {
        var sb = new System.Text.StringBuilder(512); GetWindowText(hWnd, sb, sb.Capacity); return sb.ToString();
    }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
}
