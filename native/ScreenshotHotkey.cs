using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Tide
{
    // Local opt-in. Only register F7 while a recognized LoL window is active.
    // No keyboard hook, input simulation, background capture or upload.
    internal sealed class ScreenshotHotkey : IDisposable
    {
        private const int KeyId = 0x741, NoRepeat = 0x4000;
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, int modifiers, int key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        private readonly Form owner;
        private readonly NotifyIcon tray;
        private readonly Timer timer = new Timer { Interval = 120 };
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly F7Press press = new F7Press();
        private readonly string marker = Path.Combine(Program.AppHome, "screenshot-f7.enabled");
        private IntPtr observed, registered;
        private PassiveLabel notice;
        private long hideAt, nextRegistration;
        private bool busy, disposed;

        internal ScreenshotHotkey(Form owner, NotifyIcon tray, ToolStripMenuItem item)
        {
            this.owner = owner;
            this.tray = tray;
            item.Checked = File.Exists(marker);
            item.Click += delegate {
                try {
                    if (item.Checked) File.Delete(marker);
                    else File.WriteAllText(marker, "F7");
                    item.Checked = !item.Checked;
                    timer.Enabled = item.Checked;
                    if (!item.Checked) Release();
                } catch (Exception) { Notice("无法保存截图快捷键设置"); }
            };
            owner.HandleDestroyed += HandleLost;
            timer.Tick += CheckTarget;
            timer.Enabled = item.Checked;
        }

        private void Notice(string text)
        {
            if (!disposed && tray.Visible)
                tray.ShowBalloonTip(1800, Program.Title, text, ToolTipIcon.Info);
        }
        private void Feedback(IntPtr window, Rectangle area, string message, bool success)
        {
            if (disposed || window != observed || window != GameOverlay.GetForegroundWindow()) return;
            try {
                if (notice == null) notice = new PassiveLabel();
                using (var tile = OverlayArt.ScreenshotNotice(message, LabelLayout.Scale(area.Size), success))
                    notice.Present(tile, new Point(area.Left + (area.Width - tile.Width) / 2, area.Top + 16));
                hideAt = clock.ElapsedMilliseconds + 1600;
            } catch (Exception) { Notice(message); }
        }
        private static bool F7Down()
        {
            // Read only the current F7 state, never the shared pressed-since-last-call bit.
            return (GetAsyncKeyState((int)Keys.F7) & 0x8000) != 0;
        }
        private void CheckTarget(object sender, EventArgs args)
        {
            if (disposed || !timer.Enabled) return;
            IntPtr window = GameOverlay.GetForegroundWindow();
            if (window != observed && observed != IntPtr.Zero) Release();
            if (window == IntPtr.Zero || !owner.IsHandleCreated) return;
            long now = clock.ElapsedMilliseconds;
            if (notice != null && notice.Visible && now >= hideAt) notice.Hide();
            try {
                if (observed == IntPtr.Zero) {
                    Rectangle area;
                    // Restoring the same HWND can briefly return a zero-sized client.
                    if (GameOverlay.Target(window, out area) == 0) return;
                    observed = window;
                    press.Focus(F7Down());
                    timer.Interval = 24;
                }
                if (registered == IntPtr.Zero && now >= nextRegistration) {
                    nextRegistration = now + 1500;
                    if (RegisterHotKey(owner.Handle, KeyId, NoRepeat, (int)Keys.F7)) registered = owner.Handle;
                }
                // Some game/recording overlays consume WM_HOTKEY. Check just F7
                // while this game is foreground, using the same one-press latch.
                if (press.Poll(F7Down()) && Control.ModifierKeys == Keys.None && !busy) Capture();
            } catch (Exception) { Release(); }
        }
        internal bool HandleMessage(Message message)
        {
            if (message.Msg != 0x0312 || message.WParam.ToInt64() != KeyId) return false;
            if (!disposed && registered != IntPtr.Zero && message.HWnd == registered &&
                GameOverlay.GetForegroundWindow() == observed && press.Signal() && !busy) Capture();
            return true;
        }
        private async void Capture()
        {
            busy = true;
            Rectangle area = Rectangle.Empty;
            var window = GameOverlay.GetForegroundWindow();
            try {
                if (window != observed || GameOverlay.Target(window, out area) == 0) return;
                if (notice != null) notice.Hide();
                using (var shot = GameOverlay.Crop(window, area, new Rectangle(Point.Empty, area.Size))) {
                    await Task.Run(() => GameScreenshot.Save(shot, GameScreenshot.DirectoryPath));
                    if (disposed) return;
                    bool copied = false;
                    try { Clipboard.SetImage(shot); copied = true; }
                    catch (Exception) { } // A locked clipboard must not cost the user their file.
                    Feedback(window, area, copied ? "F7  截图已保存并复制" : "F7  已保存到图片，复制失败", true);
                }
            } catch (OperationCanceledException) { } // Foreground changed mid-capture.
              catch (IOException) { Feedback(window, area, "F7  保存失败，请检查图片目录", false); }
              catch (Exception) { Feedback(window, area, "F7  截图失败，请试无边框模式", false); }
            finally { busy = false; }
        }
        private void HandleLost(object sender, EventArgs args) { Release(); }
        private void Release()
        {
            if (registered != IntPtr.Zero) UnregisterHotKey(registered, KeyId);
            if (notice != null) notice.Hide();
            if (!disposed) timer.Interval = 120;
            nextRegistration = 0;
            registered = observed = IntPtr.Zero;
        }
        public void Dispose()
        {
            disposed = true;
            timer.Dispose();
            owner.HandleDestroyed -= HandleLost;
            Release();
            if (notice != null) notice.Dispose();
        }
    }

    // The message and the foreground check may see the same press in either order.
    internal sealed class F7Press
    {
        private bool held;
        internal void Focus(bool down) { held = down; }
        internal bool Poll(bool down)
        {
            if (down) return Signal();
            held = false;
            return false;
        }
        internal bool Signal()
        {
            if (held) return false;
            held = true;
            return true;
        }
    }
}
