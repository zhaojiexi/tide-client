using System;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

namespace Tide
{
    internal static class Program
    {
        internal const string Title = "潮汐海斗";
        internal static readonly string Version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
        internal static string AppHome, SiteDirectory, SdkDirectory, ScreenshotPath;
        internal static bool SmokeTest;
        internal static string UpdateId;
        internal static bool RolledBack;
        private static readonly object SmokeLogGate = new object();

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length > 0 && args[0] == "--apply-update") return ReleaseUpdater.Apply(args);
                if (args.Length == 2 && ReleaseUpdater.ValidId(args[1]))
                {
                    if (args[0] == "--updated") UpdateId = args[1];
                    RolledBack = args[0] == "--rollback";
                    if (RolledBack) ReleaseUpdater.CleanHelper(args[1], true);
                }
                SmokeTest = args.Length > 0 && args[0] == "--smoke-test";
                var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var preview=Path.Combine(local,"TideMayhemPreview");
                // Keep an existing overlay profile, including explicit offline choices.
                AppHome = SmokeTest
                    ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "smoke-profile")
                    : Directory.Exists(preview) ? preview : Path.Combine(local,"TideMayhem");
                Directory.CreateDirectory(AppHome);
                if (SmokeTest)
                {
                    ScreenshotPath = Path.Combine(AppHome, "smoke.png");
                    if (args.Length == 2) ScreenshotPath = Path.GetFullPath(args[1]);
                    if (args.Length == 3 && args[1] == "--screenshot") ScreenshotPath = Path.GetFullPath(args[2]);
                    SmokeLog("Starting " + Version);
                }
                AppDomain.CurrentDomain.AssemblyResolve += LoadWebViewAssembly;
                ExtractResources();
                try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
                catch (EntryPointNotFoundException) { SetProcessDPIAware(); }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                return RunWindow();
            }
            catch (Exception ex)
            {
                ShowFailure(ex);
                return 1;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunWindow()
        {
            if(SmokeTest) return ShowWindow(null);
            bool first;
            using(var activate=new EventWaitHandle(false,EventResetMode.AutoReset,
                @"Local\TideMayhemPreview.Activate",out first))
            {
                if(!first){activate.Set();return 0;}
                SessionHero.Migrate(AppHome);
                return ShowWindow(activate);
            }
        }

        private static int ShowWindow(EventWaitHandle activate)
        {
            using (var window = new MainWindow())
            {
                RegisteredWaitHandle listener=null;
                if(activate!=null)window.Shown+=delegate {
                    listener=ThreadPool.RegisterWaitForSingleObject(activate,delegate {
                        try { window.BeginInvoke(new Action(window.Reopen)); }
                        catch(InvalidOperationException) { /* The window just closed. */ }
                    },null,Timeout.Infinite,false);
                };
                try { Application.Run(window); }
                finally { if(listener!=null)listener.Unregister(null); }
                return window.ExitCode;
            }
        }

        internal static void SmokeLog(string text)
        {
            if (!SmokeTest) return;
            lock (SmokeLogGate)
            {
                try { File.AppendAllText(Path.Combine(AppHome, "smoke.log"), text + Environment.NewLine); }
                catch (IOException) { /* Diagnostics must not interrupt a data update. */ }
            }
        }

        internal static void ShowFailure(Exception error)
        {
            if (SmokeTest) SmokeLog(error.ToString());
            else if (UpdateId == null) MessageBox.Show("启动失败。请确认能够写入本机缓存，并已安装 Microsoft Edge WebView2 运行时。\n\n"
                + error.GetBaseException().Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private static Assembly LoadWebViewAssembly(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            if (name != "Microsoft.Web.WebView2.Core" && name != "Microsoft.Web.WebView2.WinForms") return null;
            using (var source = Resource(name + ".dll"))
            using (var bytes = new MemoryStream())
            {
                source.CopyTo(bytes);
                return Assembly.Load(bytes.ToArray());
            }
        }

        private static Stream Resource(string name)
        {
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (stream == null) throw new FileNotFoundException(name);
            return stream;
        }

        internal static string Sha256(Stream stream)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        private static void ExtractResources()
        {
            using (var site = Resource("site.zip"))
            using (var loader = Resource("WebView2Loader.dll"))
            {
                string siteHash = Sha256(site);
                string loaderHash = Sha256(loader);
                string folder = Path.Combine(AppHome, "builds", siteHash.Substring(0, 24) + "-" + loaderHash.Substring(0, 12));
                SiteDirectory = Path.Combine(folder, "site");
                SdkDirectory = Path.Combine(folder, "sdk");
                string loaderFile = Path.Combine(SdkDirectory, "WebView2Loader.dll");
                Directory.CreateDirectory(Path.GetDirectoryName(folder));
                if (!Directory.Exists(folder))
                {
                    string staging = folder + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        site.Position = 0;
                        loader.Position = 0;
                        using (var zip = new ZipArchive(site, ZipArchiveMode.Read, true))
                            zip.ExtractToDirectory(Path.Combine(staging, "site"));
                        Directory.CreateDirectory(Path.Combine(staging, "sdk"));
                        using (var output = File.Create(Path.Combine(staging, "sdk", "WebView2Loader.dll")))
                            loader.CopyTo(output);
                        // A recently extracted file may still be open on Windows.
                        // Keep the atomic rename and the loader hash check below.
                        for (int attempt = 0; ; attempt++)
                        {
                            try { Directory.Move(staging, folder); break; }
                            catch (IOException ex)
                            {
                                if (Directory.Exists(folder)) break; // Another instance finished first.
                                int error = ex.HResult & 0xffff;
                                if (attempt >= 5 || (error != 5 && error != 32 && error != 33)) throw;
                                Thread.Sleep(50 << attempt);
                            }
                        }
                    }
                    finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                }
                using (var cached = File.OpenRead(loaderFile))
                    if (Sha256(cached) != loaderHash) throw new InvalidDataException("WebView2 组件校验失败。");
            }
        }
    }
}
