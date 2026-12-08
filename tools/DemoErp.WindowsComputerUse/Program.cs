// Windows'ta ekran üzerinde sınırlı, denetimli işlem yapan yardımcı araç.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using Drawing = System.Drawing;
using Wpf = System.Windows;
using Controls = System.Windows.Controls;

namespace DemoErp.WindowsComputerUse;

// The native provider is an interactive Windows diagnostic. It owns its one
// synthetic window and exposes no TCP listener, login automation or business write.
internal static class Program
{
    private const string Title = "DemoERP Local Windows Test";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> ControlsAllowed = ["sample-input", "sample-preview", "sample-result"];

    [STAThread]
    private static int Main(string[] args)
    {
        try {
            if (args is ["--fixture"]) { Fixture(); return 0; }
            if (args is ["--self-test"]) { SelfTest(); return 0; }
            Console.Error.WriteLine("Usage: DemoErp.WindowsComputerUse --self-test");
            return 2;
        } catch (Exception ex) when (ex is not OutOfMemoryException) {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static void Fixture()
    {
        var input = new Controls.TextBox { Margin = new Wpf.Thickness(8) };
        var preview = new Controls.Button { Content = "Preview synthetic reference", Margin = new Wpf.Thickness(8) };
        var result = new Controls.TextBlock { Text = "Waiting", Margin = new Wpf.Thickness(8) };
        AutomationProperties.SetAutomationId(input, "sample-input");
        AutomationProperties.SetName(input, "Synthetic reference");
        AutomationProperties.SetAutomationId(preview, "sample-preview");
        AutomationProperties.SetAutomationId(result, "sample-result");
        preview.Click += (_, _) => result.Text = "Reviewed " + input.Text;
        var panel = new Controls.StackPanel();
        panel.Children.Add(input);
        panel.Children.Add(preview);
        panel.Children.Add(result);
        new Wpf.Application().Run(new Wpf.Window { Title = Title, Width = 420, Height = 200, Content = panel });
    }

    private static void SelfTest()
    {
        var timer = Stopwatch.StartNew();
        using var parent = Process.GetCurrentProcess();
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--fixture");
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not launch the synthetic window.");
        try {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Wait(() => { child.Refresh(); return child.HasExited ? null : Window(child); }, timeout.Token);
            var provider = new WindowsComputerUseProvider(child, timeout.Token);
            var controls = provider.Inspect();
            provider.SetValue("sample-input", "LOCAL-001");
            if (provider.Read("sample-input") != "LOCAL-001") throw new InvalidOperationException("Native write verification failed.");
            provider.Click("sample-preview");
            Wait(() => provider.Read("sample-result") == "Reviewed LOCAL-001" ? "verified" : null, timeout.Token);
            var screenshot = provider.Capture();
            child.Refresh();
            Console.WriteLine(JsonSerializer.Serialize(new {
                provider = "Windows UI Automation", durationMs = timer.ElapsedMilliseconds,
                controls, actions = 2, verified = true, screenshotBytes = screenshot,
                workerCpuMs = parent.TotalProcessorTime.TotalMilliseconds, workerWorkingSetBytes = parent.WorkingSet64
            }, Json));
        } finally {
            if (!child.HasExited && (!child.CloseMainWindow() || !child.WaitForExit(2000))) child.Kill();
        }
    }

    private static AutomationElement? Window(Process process)
    {
        if (process.MainWindowHandle == IntPtr.Zero || process.MainWindowTitle != Title) return null;
        var root = AutomationElement.FromHandle(process.MainWindowHandle);
        return root.Current.ProcessId == process.Id ? root : null;
    }

    private static T Wait<T>(Func<T?> read, CancellationToken ct) where T : class
    {
        while (true) {
            ct.ThrowIfCancellationRequested();
            if (read() is T result) return result;
            if (ct.WaitHandle.WaitOne(50)) ct.ThrowIfCancellationRequested();
        }
    }

    private sealed class WindowsComputerUseProvider(Process process, CancellationToken ct)
    {
        private AutomationElement Root()
        {
            ct.ThrowIfCancellationRequested();
            process.Refresh();
            return !process.HasExited && Window(process) is { } root ? root : throw new InvalidOperationException("The allowed desktop window changed.");
        }
        public string[] Inspect() => ControlsAllowed.Where(id => Find(id) is not null).Order().ToArray();
        private AutomationElement? Find(string id)
        {
            if (!ControlsAllowed.Contains(id)) throw new InvalidOperationException("The native control is outside the allowlist.");
            return Root().FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        }
        private AutomationElement Control(string id) => Wait(() => Find(id) is { } element && element.Current.IsEnabled &&
            !element.Current.IsOffscreen ? element : null, ct);
        public string Read(string id)
        {
            var element = Control(id);
            return element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
                ? ((ValuePattern)pattern).Current.Value : element.Current.Name;
        }
        public void SetValue(string id, string value)
        {
            if (id != "sample-input" || value.Length > 50) throw new InvalidOperationException("Value action rejected.");
            ((ValuePattern)Control(id).GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        }
        public void Click(string id)
        {
            if (id != "sample-preview") throw new InvalidOperationException("Click action rejected.");
            ((InvokePattern)Control(id).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            _ = Root();
        }
        public int Capture()
        {
            var root = Root();
            var bounds = root.Current.BoundingRectangle;
            if (bounds.Width is < 1 or > 1600 || bounds.Height is < 1 or > 1200) throw new InvalidOperationException("Window bounds rejected.");
            using var bitmap = new Drawing.Bitmap((int)bounds.Width, (int)bounds.Height);
            using var graphics = Drawing.Graphics.FromImage(bitmap);
            var handle = graphics.GetHdc();
            try {
                if (!Native.PrintWindow(process.MainWindowHandle, handle, 2)) throw new InvalidOperationException("Window capture failed.");
            } finally { graphics.ReleaseHdc(handle); }
            _ = Root();
            using var image = new MemoryStream();
            bitmap.Save(image, Drawing.Imaging.ImageFormat.Png);
            return checked((int)image.Length);
        }
    }

    private static class Native
    {
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PrintWindow(nint hwnd, nint hdc, uint flags);
    }
}
