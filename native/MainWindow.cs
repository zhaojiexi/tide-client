using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Tide
{
    internal sealed class MainWindow : Form
    {
        private const string StartPage = "https://tide.local/www/index.html";
        private readonly WebView2 browser = new WebView2();
        private readonly CancellationTokenSource stopping = new CancellationTokenSource();
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private Statistics stats;
        private bool busy;
        private bool clientBusy, checkedOnLaunch;
        private ReleaseUpdater.Package offered;
        private bool testing;
        internal int ExitCode { get; private set; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        internal MainWindow()
        {
            Text = Program.Title;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            float scale;
            using (var graphics = Graphics.FromHwnd(IntPtr.Zero)) scale = graphics.DpiX / 96f;
            MinimumSize = new Size(Math.Min((int)(940 * scale), area.Width), Math.Min((int)(660 * scale), area.Height));
            Size = new Size(Math.Min((int)(1280 * scale), area.Width), Math.Min((int)(860 * scale), area.Height));
            BackColor = Color.FromArgb(8, 16, 30);
            browser.DefaultBackgroundColor = BackColor;
            browser.Dock = DockStyle.Fill;
            Controls.Add(browser);
            Shown += Open;
            FormClosed += delegate { stopping.Cancel(); };
        }

        protected override void OnHandleCreated(EventArgs args)
        {
            base.OnHandleCreated(args);
            int dark = 1;
            if (DwmSetWindowAttribute(Handle, 20, ref dark, 4) != 0)
                DwmSetWindowAttribute(Handle, 19, ref dark, 4);
        }

        private async void Open(object sender, EventArgs args)
        {
            try
            {
                if (Program.SmokeTest || Program.UpdateId != null) Watchdog();
                var dataTask = Task.Run(() => Statistics.Open());
                CoreWebView2Environment.SetLoaderDllFolderPath(Program.SdkDirectory);
                var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Program.AppHome, "webview"));
                if (stopping.IsCancellationRequested) return;
                await browser.EnsureCoreWebView2Async(environment);
                stats = await dataTask;
                if (stopping.IsCancellationRequested) return;
                var core = browser.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultScriptDialogsEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                // A static host-folder mapping bypasses WebResourceRequested. Serve this
                // origin here so /current/stats.json can switch without reloading the app.
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += HandleRequest;
                core.NavigationStarting += (s, e) => { e.Cancel = !IsPage(e.Uri); };
                core.FrameNavigationStarting += (s, e) => { e.Cancel = true; };
                core.NewWindowRequested += (s, e) => { e.Handled = true; };
                core.PermissionRequested += (s, e) => { e.State = CoreWebView2PermissionState.Deny; };
                core.DownloadStarting += (s, e) => { e.Cancel = true; };
                core.WebMessageReceived += OnMessage;
                core.NavigationCompleted += Loaded;
                core.Navigate(StartPage);
            }
            catch (Exception ex) { Fail(ex); }
        }

        private static bool IsPage(string url)
        {
            Uri uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri)
                && uri.GetLeftPart(UriPartial.Path).Equals(StartPage, StringComparison.Ordinal);
        }

        private void HandleRequest(object sender, CoreWebView2WebResourceRequestedEventArgs args)
        {
            var uri = new Uri(args.Request.Uri);
            if (Program.SmokeTest && uri.AbsolutePath.StartsWith("/current/")) Program.SmokeLog("GET " + uri.AbsolutePath);
            var environment = browser.CoreWebView2.Environment;
            if (uri.Scheme != "https" || uri.Host != "tide.local" || !uri.IsDefaultPort)
            {
                args.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                return;
            }
            string path;
            string mime;
            if (uri.AbsolutePath == "/current/stats.json")
            {
                path = stats.DataPath;
                mime = "application/json";
            }
            else
            {
                string relative = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
                if (relative.Contains(":") || relative.Contains("\\") || relative.Contains("..")
                    || relative.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || Path.IsPathRooted(relative))
                {
                    args.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                    return;
                }
                path = Path.Combine(Program.SiteDirectory, relative);
                switch (Path.GetExtension(path).ToLowerInvariant())
                {
                    case ".html": mime = "text/html; charset=utf-8"; break;
                    case ".js": case ".mjs": mime = "text/javascript; charset=utf-8"; break;
                    case ".css": mime = "text/css; charset=utf-8"; break;
                    case ".json": mime = "application/json"; break;
                    case ".webp": mime = "image/webp"; break;
                    case ".ico": mime = "image/x-icon"; break;
                    case ".png": mime = "image/png"; break;
                    case ".jpg": case ".jpeg": mime = "image/jpeg"; break;
                    case ".svg": mime = "image/svg+xml"; break;
                    case ".woff2": mime = "font/woff2"; break;
                    case ".woff": mime = "font/woff"; break;
                    case ".ttf": mime = "font/ttf"; break;
                    case ".txt": mime = "text/plain; charset=utf-8"; break;
                    default: mime = "application/octet-stream"; break;
                }
            }
            try
            {
                var stream = new MemoryStream(File.ReadAllBytes(path), false);
                args.Response = environment.CreateWebResourceResponse(stream, 200, "OK",
                    "Content-Type: " + mime + "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
            }
            catch (IOException) { args.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", ""); }
        }

        private void Status(string state, string message)
        {
            if (stopping.IsCancellationRequested) return;
            var notification = new { type = "status", version = Program.Version, source = stats.Source, status = state, message = message };
            browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(notification));
            Program.SmokeLog("status=" + state + " " + message);
        }

        private void ClientStatus(string state, string message)
        {
            if (stopping.IsCancellationRequested) return;
            var payload = new { type = "client", version = Program.Version, latest = offered == null ? "" : offered.version,
                                status = state, message = message };
            browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(payload));
            Program.SmokeLog("client=" + state + " " + message);
        }

        private async Task ClientRequest(string request)
        {
            if (clientBusy) return;
            bool install = request == "client-install";
            if (request == "client-check-auto")
            {
                if (checkedOnLaunch) return;
                checkedOnLaunch = true;
            }
            clientBusy = true;
            try
            {
                if (request == "client-releases")
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                        FileName = ReleaseUpdater.Releases + "/latest", UseShellExecute = true });
                }
                else if (install && offered != null && !Program.SmokeTest)
                {
                    ClientStatus("downloading", "正在下载并校验新版本…");
                    await ReleaseUpdater.Install(offered, stopping.Token);
                    if (stopping.IsCancellationRequested) return;
                    ClientStatus("installing", "已通过签名校验，正在重启…");
                    Close();
                }
                else if (request == "client-check" || request == "client-check-auto")
                {
                    offered = null;
                    ClientStatus("checking", "正在检查客户端更新…");
                    offered = await ReleaseUpdater.Check(stopping.Token);
                    if (offered == null) ClientStatus("current", "客户端已是最新版本。");
                    else ClientStatus("available", "有新版本可用。");
                }
            }
            catch (Exception ex)
            {
                if (stopping.IsCancellationRequested) return;
                Program.SmokeLog("Release check: " + ex.GetType().Name);
                ClientStatus("error", install ? "更新未完成，原程序已保留。请检查网络和程序目录写入权限。"
                    : "暂时无法验证 GitHub 发布版本，可稍后再试。");
            }
            finally { clientBusy = false; }
        }

        private async void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            if (!IsPage(args.Source)) return;
            string request;
            try { request = args.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; }
            if (string.IsNullOrEmpty(request)) return;
            if (request.StartsWith("client-", StringComparison.Ordinal)) { await ClientRequest(request); return; }
            if (request == "app-ready" && Program.UpdateId != null)
            {
                ReleaseUpdater.Ready(Program.UpdateId);
                Program.UpdateId = null;
                return;
            }
            if (busy) { Status("checking", "正在检查统计数据…"); return; }
            if (request == "settings")
            {
                Status("ready", stats.Source.Length == 0 ? "正在使用内置数据。" : "已加载本地统计。");
                if (Program.RolledBack)
                {
                    Program.RolledBack = false;
                    MessageBox.Show(this, "新版程序未能正常启动，已经恢复到上一个版本。", Program.Title);
                }
                return;
            }
            if (request != "update" && !request.StartsWith("source:", StringComparison.Ordinal)) return;
            bool saving = request != "update";
            busy = true;
            try
            {
                if (saving)
                {
                    var next = await Task.Run(() => new Statistics(request.Substring(7)));
                    if (stopping.IsCancellationRequested) return;
                    next.SaveSource();
                    stats = next;
                    Status("saved", stats.Source.Length == 0 ? "已切回内置数据。" : "数据源已保存。");
                }
                else if (stats.Source.Length == 0)
                    Status("unconfigured", "添加公开项目地址后即可检查更新。");
                else
                {
                    Status("checking", "正在检查统计数据…");
                    bool changed = await stats.Update(stopping.Token);
                    if (changed) Status("updated", "已更新统计数据。");
                    else Status("current", "本地统计数据已是最新。");
                }
            }
            catch (Exception ex)
            {
                if (stopping.IsCancellationRequested) return;
                Program.SmokeLog(ex.ToString());
                if (saving) Status("error", ex is ArgumentException ? ex.Message : "保存失败，请检查项目地址和本机缓存。");
                else Status("error", ex is InvalidDataException ? ex.Message : "更新失败，继续使用本地统计。请检查网络和项目地址。");
            }
            finally { busy = false; }
        }

        private async void Watchdog()
        {
            await Task.Delay(45000);
            if (!stopping.IsCancellationRequested && (Program.SmokeTest || Program.UpdateId != null))
                Fail(new TimeoutException("WebView2 启动超时。"));
        }

        private async void Loaded(object sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            if (stopping.IsCancellationRequested || testing) return;
            if (!args.IsSuccess)
            {
                Fail(new InvalidOperationException("主页面载入失败 " + args.WebErrorStatus));
                return;
            }
            if (!Program.SmokeTest) return;
            testing = true;
            try
            {
                var core = browser.CoreWebView2;
                const string probe = @"(() => {
                    const app = document.querySelector('#app');
                    const images = Array.from(document.images).filter(e => e.getBoundingClientRect().width > 0 && e.getBoundingClientRect().top < innerHeight);
                    const count = images.filter(e => e.complete && e.naturalWidth > 0).length;
                    return {ok: !!app && !app.querySelector('.loading') && app.innerText.trim().length>0 && count>0,
                        text: app ? app.innerText.slice(0,400) : '', images:images.length, loaded:count, width:innerWidth, height:innerHeight};
                })()";
                string result = "";
                int ready = 0;
                for (int attempt = 0; attempt < 100; attempt++)
                {
                    await Task.Delay(180);
                    if (stopping.IsCancellationRequested) return;
                    result = await core.ExecuteScriptAsync(probe);
                    if (result.Contains("\"ok\":true")) ready++; else ready = 0;
                    if (ready >= 3) break;
                }
                Program.SmokeLog(result);
                Directory.CreateDirectory(Path.GetDirectoryName(Program.ScreenshotPath));
                using (var image = File.Create(Program.ScreenshotPath))
                    await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, image);
                ExitCode = ready >= 3 ? 0 : 2;
                Close();
            }
            catch (Exception ex) { Fail(ex); }
        }

        private void Fail(Exception ex)
        {
            if (stopping.IsCancellationRequested) return;
            ExitCode = 1;
            Program.ShowFailure(ex);
            Close();
        }
    }
}
