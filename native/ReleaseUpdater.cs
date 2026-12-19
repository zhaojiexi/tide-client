using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Tide
{
    // This channel is independent of the user-configurable statistics repository.
    internal static class ReleaseUpdater
    {
        internal const string Project = "https://github.com/zhaojiexi/tide-client";
        internal const string Releases = Project + "/releases";
        private const string FileName = "TideMayhem-win-x64.exe";
        private const int MaxMetadata = 8192;
        private const int MaxPackage = 64 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static string Self { get { return Process.GetCurrentProcess().MainModule.FileName; } }
        private static string Folder { get { return Path.GetDirectoryName(Self); } }
        private static string Prefix(string id) { return Path.Combine(Folder, ".tide-" + id); }
        private static string Signal(string id, string phase) { return @"Local\TideMayhem-" + id + "-" + phase; }
        internal static bool ValidId(string id) { return Regex.IsMatch(id ?? "", @"\A[a-f0-9]{32}\z"); }

        internal sealed class Package
        {
            public string version { get; set; }
            public int size { get; set; }
            public string sha256 { get; set; }
            public string signature { get; set; }
            internal byte[] Manifest;
        }

        private static Package VerifyManifest(byte[] raw)
        {
            if (raw == null || raw.Length > MaxMetadata) throw new InvalidDataException();
            var json = new JavaScriptSerializer { MaxJsonLength = MaxMetadata, RecursionLimit = 5 };
            var info = json.Deserialize<Package>(Utf8.GetString(raw));
            Version version;
            if (info == null || !Regex.IsMatch(info.version ?? "", @"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")
                || !Version.TryParse(info.version, out version) || version.ToString(3) != info.version
                || info.size <= 0 || info.size > MaxPackage || !Regex.IsMatch(info.sha256 ?? "", @"\A[a-f0-9]{64}\z"))
                throw new InvalidDataException();
            var body = Utf8.GetBytes("TideMayhem|stable|win-x64|" + FileName + "|" + info.version + "|"
                + info.size.ToString(CultureInfo.InvariantCulture) + "|" + info.sha256);
            using (var key = Assembly.GetExecutingAssembly().GetManifestResourceStream("update-key.xml"))
            using (var reader = new StreamReader(key))
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(reader.ReadToEnd());
                if (!rsa.VerifyData(body, "SHA256", Convert.FromBase64String(info.signature ?? "")))
                    throw new CryptographicException("签名校验失败。");
            }
            info.Manifest = raw;
            return info;
        }

        // Only the fixed, canonical COS object names are permitted. Neither a
        // release manifest nor a redirect can supply a host, path or query.
        private static Uri MirrorObject(string root, string file)
        {
            if (!Regex.IsMatch(root ?? "", @"\Ahttps://[a-z0-9][a-z0-9-]{0,62}\.cos\.[a-z0-9][a-z0-9-]{0,62}\.myqcloud\.com/tide/\z")
                || (file != "tide-update.json" && !Regex.IsMatch(file ?? "",
                    @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}/" + Regex.Escape(FileName) + @"\z")))
                throw new InvalidDataException();
            string address = root + "releases/" + file;
            var uri = new Uri(address, UriKind.Absolute);
            if (uri.AbsoluteUri != address) throw new InvalidDataException();
            return uri;
        }

        private static async Task<byte[]> Download(string address, string mirrorRoot, int limit, int seconds, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            bool mirror = mirrorRoot != null;
            var uri = mirror ? MirrorObject(mirrorRoot, address) : new Uri(address, UriKind.Absolute);
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            using (var client = new HttpClient(handler))
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("TideMayhem/" + Program.Version);
                client.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
                client.MaxResponseContentBufferSize = limit;
                for (int hop = 0; hop < (mirror ? 1 : 5); hop++)
                {
                    if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                        (!mirror && !(uri.Host == "github.com" || uri.Host == "release-assets.githubusercontent.com"
                          || uri.Host == "objects.githubusercontent.com" || uri.Host == "github-releases.githubusercontent.com")))
                        throw new InvalidDataException();
                    using (var response = await client.GetAsync(uri, timeout.Token).ConfigureAwait(false))
                    {
                        int code = (int)response.StatusCode;
                        if (!mirror && code >= 300 && code < 400 && response.Headers.Location != null)
                        {
                            uri = new Uri(uri, response.Headers.Location);
                            continue;
                        }
                        if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException();
                        return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    }
                }
                throw new InvalidDataException();
            }
        }

        private static async Task<T> FetchVerified<T>(string file, string github, int limit,
            Func<byte[], bool, T> verify, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            bool metadata = file == "tide-update.json";
            string root = CosMirror.Root;
            if (!String.IsNullOrEmpty(root))
            {
                try
                {
                    var raw = await Download(file, root, limit, metadata ? 4 : 25, cancel)
                        .ConfigureAwait(false);
                    cancel.ThrowIfCancellationRequested();
                    return verify(raw, true);
                }
                catch (Exception)
                {
                    // A mirror timeout is local to this attempt. A caller cancellation is final.
                    cancel.ThrowIfCancellationRequested();
                }
            }
            var fallback = await Download(github, null, limit, metadata ? 15 : 120, cancel)
                .ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            return verify(fallback, false);
        }

        // Reopening during the check interval may restore an offer without a
        // network request. Only the original, signed manifest is cached.
        private static string OfferPath { get { return Path.Combine(Program.AppHome, "client-offer.json"); } }

        internal static Package CachedOffer()
        {
            try
            {
                var file = new FileInfo(OfferPath);
                if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                using (var stream = file.OpenRead())
                using (var reader = new BinaryReader(stream))
                {
                    var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(file.FullName);
                    if (age < TimeSpan.Zero || age >= TimeSpan.FromHours(6) || stream.Length > MaxMetadata)
                        return null;
                    var info = VerifyManifest(reader.ReadBytes((int)stream.Length));
                    return new Version(info.version) > new Version(Program.Version) ? info : null;
                }
            }
            catch (Exception) { return null; } // An invalid or unavailable cache is a miss.
        }

        private static void SaveOffer(Package offer)
        {
            try
            {
                string path = OfferPath;
                if (offer == null) { Remove(path); return; }
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    Create(temp, offer.Manifest);
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                finally { Remove(temp); }
            }
            catch (Exception) { } // A cache write must not hide a verified online result.
        }

        internal static async Task<Package> Check(CancellationToken cancel)
        {
            var current = new Version(Program.Version);
            var info = await FetchVerified("tide-update.json", Releases + "/latest/download/tide-update.json",
                MaxMetadata, (raw, mirror) => {
                    var package = VerifyManifest(raw);
                    if (mirror && new Version(package.version) < current) throw new InvalidDataException();
                    return package;
                }, cancel).ConfigureAwait(false);
            var offer = new Version(info.version) > current ? info : null;
            SaveOffer(offer);
            return offer;
        }

        internal static async Task Install(Package info, CancellationToken cancel)
        {
            var checkedInfo = VerifyManifest(info.Manifest);
            if (new Version(checkedInfo.version) <= new Version(Program.Version)) throw new InvalidDataException();
            string file = "v" + checkedInfo.version + "/" + FileName;
            var bytes = await FetchVerified(file, Releases + "/download/" + file, checkedInfo.size,
                (raw, mirror) => {
                    // Keep fallback limited to fetching the exact signed bytes. Never retry
                    // after the local update transaction or its helper has started.
                    if (raw.Length != checkedInfo.size || Program.Sha256(new MemoryStream(raw, false)) != checkedInfo.sha256)
                        throw new InvalidDataException();
                    return raw;
                }, cancel).ConfigureAwait(false);
            await HandOff(info.Manifest, bytes, cancel).ConfigureAwait(false);
        }

        private static Process Launch(string file, string args)
        {
            return Process.Start(new ProcessStartInfo {
                FileName = file, Arguments = args, WorkingDirectory = Folder,
                UseShellExecute = false, CreateNoWindow = true
            });
        }

        private static string Hash(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
            using (var stream = File.OpenRead(path)) return Program.Sha256(stream);
        }

        private static void VerifyFile(string path, Package info)
        {
            if (new FileInfo(path).Length != info.size || Hash(path) != info.sha256 ||
                AssemblyName.GetAssemblyName(path).Version.ToString() != info.version + ".0")
                throw new InvalidDataException("程序内容和签名清单不一致。");
        }

        private static void Create(string path, byte[] bytes)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        private static void Remove(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static Task HandOff(byte[] manifest, byte[] exe, CancellationToken cancel)
        {
            return Task.Run(() => {
                var info = VerifyManifest(manifest);
                if (new Version(info.version) <= new Version(Program.Version) || exe.Length != info.size ||
                    Program.Sha256(new MemoryStream(exe, false)) != info.sha256) throw new InvalidDataException();
                string id = Guid.NewGuid().ToString("N");
                string prefix = Prefix(id);
                bool transferred = false;
                try
                {
                    cancel.ThrowIfCancellationRequested();
                    Create(prefix + ".new", exe);
                    VerifyFile(prefix + ".new", info);
                    Create(prefix + ".json", manifest);
                    File.Copy(Self, prefix + ".exe", false);
                    using (var parent = Process.GetCurrentProcess())
                    using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(id, "prepared")))
                    using (var go = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(id, "commit")))
                    using (var helper = Launch(prefix + ".exe", "--apply-update " + id + " " +
                        parent.Id.ToString(CultureInfo.InvariantCulture) + " " +
                        parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)))
                    {
                        if (WaitHandle.WaitAny(new WaitHandle[] { ready, cancel.WaitHandle }, 15000) != 0 || helper.HasExited)
                            throw new IOException("更新助手未能启动。");
                        cancel.ThrowIfCancellationRequested();
                        go.Set();
                        transferred = true;
                    }
                }
                finally
                {
                    if (!transferred) { Remove(prefix + ".new"); Remove(prefix + ".json"); Remove(prefix + ".exe"); }
                }
            }, cancel);
        }

        // No paths or command lines are accepted from the website, release metadata or caller.
        internal static int Apply(string[] args)
        {
            int pid;
            long ticks;
            if (args.Length != 4 || !ValidId(args[1]) || !int.TryParse(args[2], out pid) || pid <= 0 ||
                !long.TryParse(args[3], out ticks) || ticks <= 0) return 2;
            string id = args[1], prefix = Prefix(id);
            if (!string.Equals(Self, prefix + ".exe", StringComparison.OrdinalIgnoreCase)) return 2;
            string target = null, oldHash = null;
            bool committed = false, replaced = false;
            Package info = null;
            try
            {
                using (var parent = Process.GetProcessById(pid))
                {
                    if (parent.StartTime.ToUniversalTime().Ticks != ticks) return 2;
                    target = parent.MainModule.FileName;
                    if (!string.Equals(Path.GetDirectoryName(target), Folder, StringComparison.OrdinalIgnoreCase) ||
                        !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(Self, target, StringComparison.OrdinalIgnoreCase)) return 2;
                    oldHash = Hash(Self);
                    if (Hash(target) != oldHash || new FileInfo(prefix + ".json").Length > MaxMetadata) return 2;
                    info = VerifyManifest(File.ReadAllBytes(prefix + ".json"));
                    if (new Version(info.version) <= new Version(Program.Version)) return 2;
                    VerifyFile(prefix + ".new", info);
                    using (var ready = EventWaitHandle.OpenExisting(Signal(id, "prepared")))
                    using (var go = EventWaitHandle.OpenExisting(Signal(id, "commit")))
                    {
                        ready.Set();
                        if (!go.WaitOne(16000)) return 2;
                    }
                    if (!parent.WaitForExit(30000)) return 2;
                    committed = true;
                }
                if (Hash(target) != oldHash) return 2;
                VerifyFile(prefix + ".new", info);
                if (File.Exists(prefix + ".bak")) throw new IOException();
                using (var ok = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(id, "ready")))
                {
                    File.Replace(prefix + ".new", target, prefix + ".bak");
                    replaced = true;
                    VerifyFile(target, info);
                    using (var child = Launch(target, "--updated " + id))
                    {
                        for (int i = 0; i < 240; i++)
                        {
                            if (ok.WaitOne(250)) return 0;
                            if (child.HasExited) break;
                        }
                        if (!child.HasExited) return 3; // Never terminate a live application.
                    }
                }
            }
            catch (Exception) { if (!committed) return 2; }
            finally
            {
                if (committed) { Remove(prefix + ".new"); Remove(prefix + ".json"); }
            }
            try
            {
                if (replaced && Hash(prefix + ".bak") == oldHash && Hash(target) == info.sha256)
                    File.Replace(prefix + ".bak", target, null);
                if (Hash(target) == oldHash) Launch(target, "--rollback " + id);
            }
            catch (Exception) { return 4; }
            return 1;
        }

        internal static void Ready(string id)
        {
            if (!ValidId(id)) return;
            try
            {
                using (var ok = EventWaitHandle.OpenExisting(Signal(id, "ready"))) ok.Set();
                CleanHelper(id, false);
            }
            catch (WaitHandleCannotBeOpenedException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Only the child can retire a helper after Windows releases the executable.
        internal static void CleanHelper(string id, bool restored)
        {
            if (!ValidId(id)) return;
            Task.Run(async () => {
                string prefix = Prefix(id);
                string helper = prefix + ".exe";
                string reference = restored ? Self : prefix + ".bak";
                for (int i = 0; i < 20; i++)
                {
                    await Task.Delay(250).ConfigureAwait(false);
                    try
                    {
                        if (File.Exists(prefix + ".json")) continue;
                        if (!File.Exists(helper) || Hash(helper) != Hash(reference)) return;
                        File.Delete(helper);
                        if (!restored) Remove(reference);
                        return;
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { return; }
                }
            });
        }
    }
}
