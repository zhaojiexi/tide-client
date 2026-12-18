# Windows PowerShell 5.1. Load the built client in memory without running Main,
# signalling its single-instance event, or starting WebView2 and updates.
param([Parameter(Mandatory=$true)][string]$ExePath)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Use Windows PowerShell 5.1 (powershell.exe) for the .NET Framework client.'
}
$path = (Resolve-Path -LiteralPath $ExePath).Path

# Let a dedicated fixture process own both the WinForms STA and its private
# desktop. The last desktop handle is released when the fixture exits.
$source = @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

public static class TideTrayTest
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr CreateDesktop(string name, string device, IntPtr mode, int flags, int access, IntPtr security);
    [DllImport("user32.dll", SetLastError=true)] static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr handle, int command);

    static void Step(string name)
    {
        Console.WriteLine("Tray test: " + name);
    }

    // Keep initial COM windows on the entry STA. A second, fresh STA can
    // then bind to the private desktop without ERROR_BUSY.
    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        Step("load client and embedded WebView2 assemblies");
        var client = Assembly.Load(File.ReadAllBytes(args[0]));
        var program = client.GetType("Tide.Program", true);
        program.GetField("AppHome", Static).SetValue(null,
            Path.Combine(Path.GetTempPath(), "TideTray-" + Guid.NewGuid().ToString("N")));
        AppDomain.CurrentDomain.AssemblyResolve += (ResolveEventHandler)Delegate.CreateDelegate(
            typeof(ResolveEventHandler), program.GetMethod("LoadWebViewAssembly", Static));
        var window = client.GetType("Tide.MainWindow", true);
        // Wait for WinForms cleanup, not CLR teardown of the secondary STA.
        var done = new ManualResetEvent(false);
        int result = 1;
        var ui = new Thread(delegate() {
            try { Exercise(window); result = 0; }
            catch (Exception ex) { Console.WriteLine(ex.GetBaseException()); }
            finally { done.Set(); }
        });
        ui.IsBackground = true;
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        if (!done.WaitOne(12000)) { Step("UI timeout"); return 2; }
        return result;
    }

    static void Exercise(Type window)
    {
        // A transparent form can take focus. Never switch to this desktop.
        Step("create isolated desktop");
        // DESKTOP_READOBJECTS | CREATEWINDOW | CREATEMENU | WRITEOBJECTS
        var desktop = CreateDesktop("TideTray-" + Guid.NewGuid().ToString("N"), null,
            IntPtr.Zero, 0, 0x0087, IntPtr.Zero);
        if (desktop == IntPtr.Zero || !SetThreadDesktop(desktop))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, true);
        try {
            ExerciseWindow(window);
        } finally { Application.ExitThread(); }
        Step("WinForms cleanup complete");
    }

    static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    static void WaitFor(Func<bool> ready, string message)
    {
        var timer = Stopwatch.StartNew();
        do {
            Application.DoEvents(); // menu and second-launch handlers may use BeginInvoke
            if (ready()) return;
            Thread.Sleep(10);
        } while (timer.ElapsedMilliseconds < 1500);
        throw new Exception(message);
    }

    static bool CaptionVisible(Form form)
    {
        var caption = new Rectangle(form.Left, form.Top, form.Width, SystemInformation.CaptionHeight);
        foreach (var screen in Screen.AllScreens)
            if (screen.WorkingArea.IntersectsWith(caption)) return true;
        return false;
    }

    static void ExerciseWindow(Type type)
    {
        Step("construct MainWindow");
        using (var form = (Form)Activator.CreateInstance(type, true)) {
            form.Shown -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), form, type.GetMethod("Open", Instance));
            form.ShowInTaskbar = false;
            form.Opacity = 0;
            var tray = (NotifyIcon)type.GetField("tray", Instance).GetValue(form);
            var menu = tray.ContextMenuStrip;
            var stopping = (CancellationTokenSource)type.GetField("stopping", Instance).GetValue(form);
            bool trayDisposed = false;
            tray.Disposed += delegate { trayDisposed = true; };
            try {
                Step("initial show");
                form.Show();
                Application.DoEvents();
                Check(tray.Visible && tray.Icon != null && menu.Items.Count == 3, "Tray setup");
                var capture = (ToolStripMenuItem)menu.Items[1];
                Check(!capture.Checked && capture.Text.Contains("F7"), "Screenshot key must be opt-in");
                Step("F7 opt-in and single-press handling");
                var appHome = (string)type.Assembly.GetType("Tide.Program").GetField("AppHome", Static).GetValue(null);
                var marker = Path.Combine(appHome, "screenshot-f7.enabled");
                Directory.CreateDirectory(appHome);
                try {
                    capture.PerformClick();
                    Check(capture.Checked && File.Exists(marker), "Enable F7");
                    capture.PerformClick();
                    Check(!capture.Checked && !File.Exists(marker), "Disable F7");
                } finally {
                    if (File.Exists(marker)) File.Delete(marker);
                    Directory.Delete(appHome, false);
                }
                var pressType = type.Assembly.GetType("Tide.F7Press", true);
                var key = Activator.CreateInstance(pressType, true);
                Action<bool> focus = value => pressType.GetMethod("Focus", Instance).Invoke(key, new object[]{value});
                Func<bool,bool> poll = value => (bool)pressType.GetMethod("Poll", Instance).Invoke(key, new object[]{value});
                Func<bool> signal = () => (bool)pressType.GetMethod("Signal", Instance).Invoke(key,null);
                focus(true);
                Check(!poll(true) && !signal() && !poll(false), "Ignore F7 held on focus return");
                Check(poll(true) && !poll(true) && !signal() && !poll(false), "F7 fallback de-duplicates message");
                Check(signal() && !poll(true) && !signal() && !poll(false), "Message de-duplicates fallback");
                Check(signal() && !poll(false) && signal(), "Quick taps delivered between polls");
                focus(false);
                Check(poll(true) && !poll(false) && poll(true), "Repeated F7 without a message");
                var wndProc = type.GetMethod("WndProc", Instance);
                var reopen = (Action)Delegate.CreateDelegate(typeof(Action), form, type.GetMethod("Reopen", Instance));
                Action<bool> hide = keyboard => {
                    // X and Alt+F4 both deliver WM_SYSCOMMAND / SC_CLOSE.
                    var msg = Message.Create(form.Handle, 0x0112, new IntPtr(0xF060),
                        keyboard ? IntPtr.Zero : new IntPtr(0x00100010));
                    wndProc.Invoke(form, new object[]{msg});
                    WaitFor(() => !form.IsDisposed && !form.Visible && !IsWindowVisible(form.Handle)
                        && tray.Visible && !stopping.IsCancellationRequested, (keyboard ? "Alt+F4" : "X") + " must hide to tray");
                };
                Action<MouseButtons, int> click = (button, count) => {
                    var method = count == 2 ? "OnMouseDoubleClick" : "OnMouseClick";
                    typeof(NotifyIcon).GetMethod(method, Instance).Invoke(tray,
                        new object[]{new MouseEventArgs(button, count, 0, 0, 0)});
                };
                Action<string> restored = source => WaitFor(() => !form.IsDisposed && form.Visible
                    && IsWindowVisible(form.Handle) && !IsIconic(form.Handle) && !form.TopMost
                    && form.WindowState == FormWindowState.Normal && CaptionVisible(form) && tray.Visible,
                    source + " did not restore a visible, reachable, non-topmost window");

                restored("Initial show");
                Step("X, right click and tray menu");
                hide(false);
                click(MouseButtons.Right, 1);
                Application.DoEvents();
                Check(!form.Visible && !IsWindowVisible(form.Handle), "Right click must not restore");
                menu.Items[0].PerformClick();
                restored("Tray menu");
                Step("Alt+F4 and left click");
                hide(true);
                click(MouseButtons.Left, 1);
                restored("Left click");
                Step("double click");
                hide(false);
                click(MouseButtons.Left, 2);
                restored("Double click");
                Step("second launch");
                hide(true);
                form.BeginInvoke(reopen);
                restored("Second launch");

                Step("minimized window");
                form.WindowState = FormWindowState.Minimized;
                WaitFor(() => IsIconic(form.Handle), "Minimize setup");
                click(MouseButtons.Left, 1);
                restored("Minimized window");

                Step("off-screen window");
                hide(false);
                var bounds = SystemInformation.VirtualScreen;
                form.Location = new Point(bounds.Right + 100, bounds.Bottom + 100);
                Check(!CaptionVisible(form), "Off-screen setup");
                menu.Items[0].PerformClick();
                restored("Off-screen window");

                Step("native SW_HIDE and Reopen");
                ShowWindow(form.Handle, 0); // SW_HIDE outside the WinForms visibility setter
                Check(!IsWindowVisible(form.Handle), "Native hide setup");
                form.BeginInvoke(reopen);
                restored("Reopen after SW_HIDE");
                Check(type.GetField("stats", Instance).GetValue(form) == null, "Unexpected client initialization");

                Step("exit from hidden state");
                hide(false);
                menu.Items[2].PerformClick();
                WaitFor(() => form.IsDisposed && trayDisposed && !tray.Visible && menu.IsDisposed
                    && stopping.IsCancellationRequested, "Exit did not release the hidden form and tray");
            } finally {
                if (!form.IsDisposed) form.Close();
                if (!trayDisposed) tray.Dispose();
                if (!menu.IsDisposed) menu.Dispose();
            }
        }
    }
}
'@

$fixture = Join-Path ([IO.Path]::GetTempPath()) ('TideTray-' + [Guid]::NewGuid().ToString('N') + '.exe')
$process = [Diagnostics.Process]::new()
try {
    Add-Type -ReferencedAssemblies System,System.Drawing,System.Windows.Forms -TypeDefinition $source `
        -OutputType ConsoleApplication -OutputAssembly $fixture
    $process.StartInfo = [Diagnostics.ProcessStartInfo]::new($fixture, '"' + $path + '"')
    $process.StartInfo.UseShellExecute = $false
    $process.StartInfo.CreateNoWindow = $true
    $process.StartInfo.RedirectStandardOutput = $true
    $process.StartInfo.StandardOutputEncoding = [Text.Encoding]::UTF8
    [void]$process.Start()
    $log = $process.StandardOutput.ReadToEndAsync()
    $finished = $process.WaitForExit(15000)
    if (-not $finished) {
        # Only the temporary fixture owned by this script can be stopped here.
        $process.Kill()
        [void]$process.WaitForExit(1000)
    }
    if ($log.Wait(1000)) { Write-Output $log.Result.TrimEnd() }
    if (-not $finished) { throw 'Tray fixture timed out after 15 seconds.' }
    if ($process.ExitCode -ne 0) { throw "Tray fixture failed ($($process.ExitCode))." }
} finally {
    $process.Dispose()
    [IO.File]::Delete($fixture)
}
Write-Output 'PASS X/Alt+F4 hide, menu/click/double click/Reopen restore, minimized/off-screen/SW_HIDE recovery and tray exit'
