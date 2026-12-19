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
        private readonly NotifyIcon tray;
        private readonly CancellationTokenSource stopping = new CancellationTokenSource();
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private Statistics stats;
        private GameOverlay gameLayer;
        private OverlayPreview demo;
        private Task<OverlayData> pendingData;
        private string layerPath;
        private int optionsRevision;
        private OverlayOptions overlayOptions = new OverlayOptions { hero = "157", opacity = 1, held = new string[0], candidates = new string[0] };
        private bool busy;
        private bool clientBusy;
        private ReleaseUpdater.Package offered;
        private bool testing;
        private readonly string startupMarker=Path.Combine(Program.AppHome,Program.SmokeTest
            ? "mock-startup-"+Guid.NewGuid().ToString("N") : "startup-initialized");
        internal int ExitCode { get; private set; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);

        internal MainWindow()
        {
            Text = Program.Title + "  ·  局内版 " + Program.Version;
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
            if (!Program.SmokeTest)
            {
                var menu = new ContextMenuStrip();
                menu.Items.Add("打开" + Program.Title, null, (s, e) => BeginInvoke(new Action(RestoreWindow)));
                menu.Items.Add("退出" + Program.Title, null, (s, e) => Close());
                tray = new NotifyIcon { Text = Program.Title, Icon = Icon, ContextMenuStrip = menu };
                tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) RestoreWindow(); };
                tray.MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left) RestoreWindow(); };
                tray.Visible = true;
            }
            Shown += Open;
            VisibleChanged += NotifyClientVisibility;
            Resize += NotifyClientVisibility;
            Activated += NotifyClientVisibility;
            FormClosed += delegate {
                stopping.Cancel();
                if (tray != null)
                {
                    tray.Visible = false;
                    tray.ContextMenuStrip.Dispose();
                    tray.Dispose();
                }
                if (gameLayer != null) gameLayer.Dispose();
                if (demo != null && !demo.IsDisposed) demo.Close();
            };
        }

        protected override void WndProc(ref Message message)
        {
            // WebView timers may pause during sleep. Re-evaluate the saved
            // deadlines on resume or when Windows adjusts the wall clock.
            const int WM_POWERBROADCAST = 0x0218, PBT_APMRESUMEAUTOMATIC = 0x12, WM_TIMECHANGE = 0x001E;
            if ((message.Msg == WM_TIMECHANGE || (message.Msg == WM_POWERBROADCAST &&
                message.WParam.ToInt64() == PBT_APMRESUMEAUTOMATIC)) &&
                !stopping.IsCancellationRequested && browser.CoreWebView2 != null && IsPage(browser.CoreWebView2.Source))
                browser.CoreWebView2.PostWebMessageAsJson("{\"type\":\"clock-changed\"}");
            // Handle the title-bar X / Alt+F4 only. Close() for the tray's Exit
            // command, updates and fatal errors must still terminate the process.
            const int WM_SYSCOMMAND = 0x0112, SC_CLOSE = 0xF060;
            if (message.Msg == WM_SYSCOMMAND && (message.WParam.ToInt64() & 0xfff0) == SC_CLOSE &&
                tray != null && tray.Visible)
            {
                Hide();
                return;
            }
            base.WndProc(ref message);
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
                var dataTask = Task.Run(() => Program.SmokeTest ? new Statistics("") : Statistics.Open());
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
            var notification = new { type = "status", version = Program.Version, source = stats.Source,
                cos = CosMirror.Root.Length != 0, status = state, message = message };
            browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(notification));
            Program.SmokeLog("status=" + state + " " + message);
        }

        private Task<OverlayData> GetOverlayData()
        {
            string path=stats.DataPath;
            if(pendingData==null || pendingData.IsFaulted || layerPath!=path)
            {
                if(demo!=null && !demo.IsDisposed)demo.Close();
                layerPath=path;
                pendingData=Task.Run(()=>new OverlayData(path));
            }
            return pendingData;
        }

        private void OverlayStatus(string status,string hero,bool reset)
        {
            if (stopping.IsCancellationRequested) return;
            var message=new { type="overlay",status=status,hero=hero,reset=reset,
                              inSession=gameLayer!=null && gameLayer.InSession };
            browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(message));
            Program.SmokeLog("Overlay: "+status);
        }
        private void NotifyHeld(string hero,string[] ids,int revision)
        {
            if (stopping.IsCancellationRequested) return;
            var message=new { type="confirmed-held", hero=hero, ids=ids, revision=revision };
            browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(message));
        }
        private void NotifyOffer(string hero,string[] ids,int revision)
        {
            if(stopping.IsCancellationRequested)return;
            var message=new { type="last-offer", hero=hero, ids=ids, revision=revision };
            browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(message));
        }

        private async Task ConfigureOverlay(string input)
        {
            try
            {
                if(input.StartsWith("overlay:",StringComparison.Ordinal))
                {
                    if(input.Length>2048)return;
                    var value=json.Deserialize<OverlayOptions>(input.Substring(8));
                    if(value==null || value.stage<0 || value.stage>4 || value.opacity<0 || value.opacity>2)return;
                    overlayOptions=value;
                    int revision=++optionsRevision;
                    if(!value.enabled || Program.SmokeTest)
                    {
                        if(gameLayer!=null)gameLayer.Configure(value);
                        return;
                    }
                    var task=GetOverlayData();
                    var data=await task;
                    if(stopping.IsCancellationRequested || revision!=optionsRevision || task!=pendingData || layerPath!=stats.DataPath)return;
                    if(gameLayer==null){
                        gameLayer=new GameOverlay(data,OverlayStatus);
                        gameLayer.OpenMain+=RestoreWindow;
                        gameLayer.HeldConfirmed+=NotifyHeld;
                        gameLayer.LastOffer+=NotifyOffer;
                    } else gameLayer.UpdateData(data);
                    gameLayer.Configure(value);
                }
                else if(input=="preview:lobby" || input=="preview:panel" || input=="preview:cards")
                {
                    var task=GetOverlayData();
                    var data=await task;
                    if(stopping.IsCancellationRequested || task!=pendingData || layerPath!=stats.DataPath)return;
                    if(demo!=null && !demo.IsDisposed)demo.Close();
                    demo=new OverlayPreview(data,overlayOptions,input.Substring(8));
                    demo.Show(this);
                }
            }
            catch(Exception ex)
            {
                Program.SmokeLog(ex.ToString());
                OverlayStatus("浮窗加载失败，请检查本地数据和图标。",null,false);
            }
        }

        private bool clientWindowVisible;
        private bool CanShowClientPrompt()
        {
            return IsHandleCreated && Visible && WindowState != FormWindowState.Minimized && IsWindowVisible(Handle);
        }

        private void NotifyClientVisibility(object sender, EventArgs args)
        {
            if (stopping.IsCancellationRequested || Disposing || IsDisposed) return;
            bool visible = CanShowClientPrompt();
            if (visible == clientWindowVisible || browser.CoreWebView2 == null || !IsPage(browser.CoreWebView2.Source)) return;
            clientWindowVisible = visible;
            browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(new { type = "client-visibility", visible = visible }));
        }

        private void ClientStatus(string state, string message)
        {
            if (stopping.IsCancellationRequested) return;
            clientWindowVisible = CanShowClientPrompt();
            var payload = new { type = "client", version = Program.Version, latest = offered == null ? "" : offered.version,
                                status = state, message = message, visible = clientWindowVisible };
            browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(payload));
            Program.SmokeLog("client=" + state + " " + message);
        }

        private async Task ClientRequest(string request)
        {
            if (clientBusy) return;
            if (Program.SmokeTest) { ClientStatus("current","离线预览，未联网检查客户端。");return; }
            bool install = request == "client-install";
            if (request == "client-restore")
            {
                // A recent check can have an outstanding, signed update even
                // after the process exits. This path never contacts a server.
                offered = ReleaseUpdater.CachedOffer();
                if (offered != null) ClientStatus("available", "有新版本可用。");
                return;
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
                    : "暂时无法验证发布版本，可稍后再试。");
            }
            finally { clientBusy = false; }
        }

        private void RestoreWindow()
        {
            if(stopping.IsCancellationRequested || IsDisposed || Disposing)return;
            if(!Visible)Show();
            // A managed window can remain hidden at the OS level, e.g. after
            // a hidden launch. Activate alone cannot make that window visible.
            const int SW_RESTORE=9, SW_SHOW=5;
            if(WindowState==FormWindowState.Minimized)ShowWindow(Handle,SW_RESTORE);
            if(!IsWindowVisible(Handle))ShowWindow(Handle,SW_SHOW);
            if(WindowState==FormWindowState.Normal){
                var area=Screen.FromRectangle(Bounds).WorkingArea;
                var titleBar=new Rectangle(Left,Top,Width,SystemInformation.CaptionHeight);
                if(!area.IntersectsWith(titleBar))
                    Location=new Point(area.Left+Math.Max(0,(area.Width-Width)/2),area.Top+Math.Max(0,(area.Height-Height)/2));
            }
            BringToFront();
            Activate();
            SetForegroundWindow(Handle);
            NotifyClientVisibility(this, EventArgs.Empty);
        }

        internal void Reopen()
        {
            if(stopping.IsCancellationRequested)return;
            RestoreWindow();
            if(browser.CoreWebView2!=null && IsPage(browser.CoreWebView2.Source))
                browser.CoreWebView2.PostWebMessageAsJson("{\"type\":\"reopen\"}");
        }

        private void StartupRequest(string request)
        {
            bool enabled=false, available=false;
            bool initialize=request=="startup-default";
            if(initialize && File.Exists(startupMarker))return;
            string message="";
            try
            {
                string folder=Program.SmokeTest ? Path.Combine(Program.AppHome,"mock-startup")
                    : Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                var option=new StartupShortcut(folder,Application.ExecutablePath);
                if(initialize && !option.EnableOnce(startupMarker))return;
                enabled=option.Enabled;
                available=true;
                if(request=="startup-on" || request=="startup-off"){
                    option.SetEnabled(request=="startup-on");
                    enabled=option.Enabled;
                }
                if(option.DifferentCopy) message="开机启动指向另一份潮汐海斗。关闭后重新开启，即可改用当前程序。";
            }
            catch(InvalidDataException ex) { available=false; message=ex.Message; }
            catch(Exception ex)
            {
                Program.SmokeLog("Startup: "+ex.GetType().Name);
                message="无法读取或保存启动项，请检查当前用户的启动文件夹权限。";
            }
            var result=new {type="startup-option",enabled=enabled,available=available,message=message,
                            firstRun=initialize && !Program.SmokeTest};
            browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(result));
        }

        private async void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            if (!IsPage(args.Source)) return;
            string request;
            try { request = args.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; }
            if (string.IsNullOrEmpty(request)) return;
            if (request == "project-home")
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                        FileName = ReleaseUpdater.Project, UseShellExecute = true });
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    MessageBox.Show(this, "无法打开默认浏览器。项目地址为 " + ReleaseUpdater.Project, Program.Title);
                }
                return;
            }
            if (request=="startup-query" || request=="startup-on" || request=="startup-off")
            { StartupRequest(request);return; }
            if (request.StartsWith("client-", StringComparison.Ordinal)) { await ClientRequest(request); return; }
            if (request == "app-ready")
            {
                if(Program.UpdateId!=null){
                    ReleaseUpdater.Ready(Program.UpdateId);
                    Program.UpdateId = null;
                }
                StartupRequest("startup-default");
                return;
            }
            if (request.StartsWith("overlay:",StringComparison.Ordinal) || request.StartsWith("preview:",StringComparison.Ordinal))
            { await ConfigureOverlay(request); return; }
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
                    if(demo!=null && !demo.IsDisposed)demo.Close();
                    Status("saved", stats.Source.Length == 0 ? "已切回内置数据。" : "数据源已保存。");
                }
                else if (stats.Source.Length == 0)
                    Status("unconfigured", "添加公开项目地址后即可检查更新。");
                else
                {
                    Status("checking", "正在检查统计数据…");
                    bool changed = await stats.Update(stopping.Token);
                    if (changed) {
                        if(demo!=null && !demo.IsDisposed)demo.Close();
                        Status("updated", "已更新统计数据。");
                    }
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
                var overlayData=await GetOverlayData();
                using(var preview=new OverlayPreview(overlayData,overlayOptions,"panel")) preview.Export(Program.AppHome);
                await core.ExecuteScriptAsync("details('3081')");
                await Task.Delay(250);
                using(var image=File.Create(Path.Combine(Program.AppHome,"destiny.png")))
                    await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,image);
                var desktop=await core.ExecuteScriptAsync(@"(() => {
                    const get=s=>document.querySelector(s), click=s=>get(s).click();
                    const action=(key,value)=>click('[data-do='+key+'][data-value='+JSON.stringify(value)+']');
                    const result={};
                    const rows=hero().destinyItems || [];
                    result.destinyDetail=!!get('#modal .destiny') &&
                        document.querySelectorAll('#modal .destiny .item-row').length===rows.length;
                    click('#modal [data-do=close]');
                    receiveHeld({hero:state.hero,id:'3081',revision:sessionRevision});
                    result.destinyHeld=!!get('.right-panel .destiny') &&
                        document.querySelectorAll('.right-panel .destiny .item-row').length===Math.min(3,rows.length);
                    action('page','pairs');
                    result.destinyPairs=!!get('.collection .destiny');
                    action('page','rank');
                    click('[data-do=reset]');
                    result.destinyClear=!get('.destiny-summary') && state.held.length===0;
                    result.dataBar=!!get('.data-bar .data-check') && !!get('#home-auto-update') &&
                        get('.data-bar .data-times').innerText.includes(data.date) &&
                        get('.data-bar .data-times').innerText.includes(beijingTime(data.build));
                    const auto=get('#home-auto-update');
                    auto.click(); result.autoDataOff=!state.autoUpdate;
                    auto.click(); result.autoDataOn=state.autoUpdate;
                    localStorage.removeItem('autoUpdate');
                    click('[data-do=heroes]');
                    const search=get('#hero-search');
                    search.value='厄运小姐'; search.dispatchEvent(new Event('input',{bubbles:true}));
                    action('hero','21');
                    result.search=get('h1').innerText==='厄运小姐';
                    const topAugment=get('#ranking-rows [data-do=detail]').dataset.value;
                    result.overall=!get('[data-do=stage]') && get('.session h2').innerText.includes('综合胜率') &&
                        get('#ranking-rows .row .rate b').innerText===pct(hero().augments[topAugment][0][0]);
                    click('#ranking-rows [data-do=detail]');
                    result.single=document.querySelectorAll('.round-detail').length===5 &&
                        get('.round-detail.highlight span').innerText==='综合';
                    click('#modal [data-do=close]');
                    action('page','pairs'); result.pairs=!!get('.pairs .pair');
                    action('page','build'); result.build=!!get('.build-row') && !!get('.equipment .item-row');
                    action('buildPage','skills'); result.skill=!!get('.item-row.skill');
                    action('buildPage','boots'); result.boots=!!get('.build-details .item-row');
                    action('page','rank'); click('[data-do=heroes]'); action('hero','157');
                    const heldId=String(hero().pairs[0][0]);
                    const picked={hero:state.hero,id:heldId,revision:sessionRevision};
                    receiveOffer({hero:state.hero,ids:[heldId,String(hero().pairs[0][1])],revision:sessionRevision});
                    action('pick','held');
                    result.lastOffer=!!get('.recent-title') && get('.picker-row').dataset.value===heldId;
                    click('#modal [data-do=close]');
                    receiveHeld(picked); receiveHeld(picked);
                    result.heldOnce=state.held.length===1 && !!get('.held-icon') && lastOffer.length===0;
                    action('page','pairs');
                    result.heldPair=!!get('.collection .tagged') && !!get('.pairs .pair');
                    action('page','rank');
                    action('unhold',heldId); receiveHeld(picked);
                    result.removalWins=state.held.length===0;
                    const valid={hero:state.hero,id:heldId,revision:sessionRevision};
                    receiveHeld(valid);
                    receiveOverlay({inSession:false,reset:true});
                    receiveHeld(valid);
                    result.endClears=state.held.length===0 && lastOffer.length===0 && !get('.held-icon');
                    const revision=gameRevision;
                    const recovered=hero().pairs[0].slice(0,2).map(String);
                    receiveHeld({hero:state.hero,ids:[recovered[1]],revision:sessionRevision});
                    receiveHeld({hero:state.hero,ids:[...recovered,recovered[0]],revision:sessionRevision});
                    result.lateFirst=state.held.join(',')===recovered.join(',');
                    click('[data-do=reset]');
                    receiveHeld({hero:state.hero,ids:[...recovered,recovered[0]],revision:sessionRevision});
                    result.batch=state.held.length===2 && recovered.every(id=>state.held.includes(id));
                    click('[data-do=reset]');
                    result.resetHistory=gameRevision>revision && state.held.length===0;
                    click('#overlay-launch');
                    const live=get('[data-overlay=enabled]');
                    result.defaultOn=live.checked;
                    result.browseKeepsAuto=get('[data-do=heroMode][aria-pressed=true]').dataset.value==='auto';
                    result.noBanner=!get('.overlay-warning');
                    const dock=get('[data-overlay=dockLeft]');
                    result.defaultRight=!dock.checked && overlay.dockLeft===false;
                    dock.click();
                    result.dockLeft=dock.checked && overlay.dockLeft && localStorage.getItem('overlayDockLeft')==='true';
                    dock.click();
                    result.dockRight=!dock.checked && !overlay.dockLeft && localStorage.getItem('overlayDockLeft')==='false';
                    localStorage.removeItem('overlayDockLeft');
                    live.click();
                    result.rememberOff=!live.checked && localStorage.getItem('overlayEnabled')==='false';
                    live.click();
                    result.rememberOn=live.checked && localStorage.getItem('overlayEnabled')==='true';
                    localStorage.removeItem('overlayEnabled');
                    result.preview=document.querySelectorAll('[data-do=preview]').length===3;
                    action('heroMode','lock'); result.lock=get('[data-do=heroMode][aria-pressed=true]').dataset.value==='lock';
                    action('heroMode','auto'); result.auto=get('[data-do=heroMode][aria-pressed=true]').dataset.value==='auto';
                    return {pass:Object.values(result).every(Boolean),result};
                })()");
                Program.SmokeLog("desktop="+desktop);
                var opened=await core.ExecuteScriptAsync("document.querySelector('#modal').innerText");
                Program.SmokeLog("overlay-settings="+opened);
                await Task.Delay(180);
                using(var settingsImage=File.Create(Path.Combine(Program.AppHome,"overlay-settings.png")))
                    await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,settingsImage);
                await core.ExecuteScriptAsync("modal.close();document.querySelector('.data-bar .data-check').click()");
                bool startupOk=await WaitStartupOption(core,true);
                if(startupOk) {
                    using(var image=File.Create(Path.Combine(Program.AppHome,"settings.png")))
                        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,image);
                    await core.ExecuteScriptAsync("document.querySelector('#startup-option').click()");
                    startupOk=await WaitStartupOption(core,false);
                    if(startupOk) {
                        // Simulate another successful launch with the same profile.
                        StartupRequest("startup-default");
                        var actual=new StartupShortcut(Path.Combine(Program.AppHome,"mock-startup"),Application.ExecutablePath);
                        startupOk=File.Exists(startupMarker) && !actual.Enabled;
                        await core.ExecuteScriptAsync("document.querySelector('#startup-option').click()");
                        startupOk=await WaitStartupOption(core,true) && startupOk;
                        await core.ExecuteScriptAsync("document.querySelector('#startup-option').click()");
                        startupOk=await WaitStartupOption(core,false) && !actual.Enabled && startupOk;
                    }
                }
                File.Delete(startupMarker);
                Program.SmokeLog("startup-option="+startupOk);
                ExitCode = ready >= 3 && desktop.Contains("\"pass\":true") && startupOk ? 0 : 2;
                Close();
            }
            catch (Exception ex) { Fail(ex); }
        }

        private static async Task<bool> WaitStartupOption(CoreWebView2 core,bool enabled)
        {
            for(int i=0;i<25;i++){
                await Task.Delay(100);
                string result=await core.ExecuteScriptAsync("document.querySelector('#startup-option:enabled')?.checked");
                if(result==(enabled?"true":"false"))return true;
            }
            return false;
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
