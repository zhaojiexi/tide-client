using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Tide
{
    internal sealed class Statistics
    {
        private const string DefaultSource = "https://github.com/zhaojiexi/tide-data";
        private const int MaxManifest = 32768;
        private const int MaxData = 32 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly string Settings = Path.Combine(Program.AppHome, "source.txt");
        private static readonly string Bundled = Path.Combine(Program.SiteDirectory, "data");
        private readonly Manifest builtin;
        private readonly string cache;
        private Manifest active;
        internal string Source { get; private set; }
        internal string DataPath { get; private set; }

        private sealed class Manifest
        {
            public int schema { get; set; }
            public string patch { get; set; }
            public string date { get; set; }
            public string publicDate { get; set; }
            public long build { get; set; }
            public int publicSeq { get; set; }
            public string file { get; set; }
            public int size { get; set; }
            public string sha256 { get; set; }
            internal byte[] Raw { get; private set; }

            internal static Manifest Parse(byte[] bytes)
            {
                var json = new JavaScriptSerializer { RecursionLimit = 16, MaxJsonLength = MaxManifest };
                Manifest value = json.Deserialize<Manifest>(Utf8.GetString(bytes));
                DateTime parsedDate;
                Version parsedPatch;
                if (value == null || value.schema != 1 || value.file != "stats.json"
                    || !Regex.IsMatch(value.patch ?? "", @"^\d{1,5}\.\d{1,5}$")
                    || !Version.TryParse(value.patch, out parsedPatch)
                    || !DateTime.TryParseExact(value.date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedDate)
                    || !DateTime.TryParseExact(value.publicDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedDate)
                    || value.size <= 0 || value.size > MaxData || value.build < 0 || value.publicSeq < 0
                    || !Regex.IsMatch(value.sha256 ?? "", @"\A[0-9a-f]{64}\z"))
                    throw new InvalidDataException("数据清单格式不正确。");
                value.Raw = bytes;
                return value;
            }

            internal int CompareTo(Manifest other)
            {
                int patchOrder = new Version(patch).CompareTo(new Version(other.patch));
                if (patchOrder != 0) return patchOrder;
                int dateOrder = string.CompareOrdinal(date, other.date);
                if (dateOrder != 0) return dateOrder;
                int publicOrder = string.CompareOrdinal(publicDate, other.publicDate);
                if (publicOrder != 0) return publicOrder;
                int buildOrder = build.CompareTo(other.build);
                return buildOrder != 0 ? buildOrder : publicSeq.CompareTo(other.publicSeq);
            }

            internal bool Replaces(Manifest current, bool primary)
            {
                // The CDN can lag behind a correction under the same batch number.
                int order = CompareTo(current);
                return sha256 != current.sha256 && (order > 0 || (order == 0 && primary));
            }

            internal void Verify(byte[] bytes, bool checkStructure)
            {
                if (bytes.Length != size || Program.Sha256(new MemoryStream(bytes)) != sha256)
                    throw new InvalidDataException("下载内容与数据清单不匹配。");
                if (!checkStructure) return;
                var json = new JavaScriptSerializer { MaxJsonLength = MaxData, RecursionLimit = 40 };
                var data = json.DeserializeObject(Utf8.GetString(bytes)) as Dictionary<string, object>;
                if (data == null || !object.Equals(1, data["schema"]) || !patch.Equals(data["patch"]) || !date.Equals(data["date"])
                    || !publicDate.Equals(data["publicDate"]) || !IsBatchNumber(data, "build", build)
                    || !IsBatchNumber(data, "publicSeq", publicSeq))
                    throw new InvalidDataException("数据日期或版本与清单不匹配。");
                object matches;
                if (!data.TryGetValue("matches",out matches) || !(matches is int) || (int)matches<=0)
                    throw new InvalidDataException("统计总场次无效。");
                var heroes = Records(data["heroes"]);
                var augs = Records(data["augments"]);
                var items = Records(data["items"]);
                foreach (object label in items.Values)
                    if (!(label is string)) throw new InvalidDataException("装备资料格式不正确。");
                foreach (object item in augs.Values)
                {
                    var row = item as Dictionary<string, object>;
                    if (row == null || !(row["name"] is string) || !(row["rarity"] is string))
                        throw new InvalidDataException("海克斯资料格式不正确。");
                }
                foreach (object item in heroes.Values)
                {
                    var row = item as Dictionary<string, object>;
                    if (row == null || !(row["name"] is string) || !(row["title"] is string))
                        throw new InvalidDataException("英雄资料格式不正确。");
                    CheckStat(row["win"], row["games"]);
                    var available = Records(row["augments"]);
                    foreach (var entry in available)
                    {
                        var rates = entry.Value as object[];
                        if (!augs.ContainsKey(entry.Key) || rates == null || rates.Length != 5 || rates[0] == null)
                            throw new InvalidDataException("单卡数据缺少综合胜率或轮次。");
                        foreach (object rate in rates)
                            if (rate != null) StatRow(rate, 2);
                    }
                    foreach (object pair in Rows(row, "pairs"))
                    {
                        var fields = StatRow(pair, 4);
                        if (!HasId(available, fields[0]) || !HasId(available, fields[1]) || fields[0].Equals(fields[1]))
                            throw new InvalidDataException("搭配含有无效的海克斯编号。");
                    }
                    CheckEquipment(row, items);
                }
            }

            private static bool IsBatchNumber(Dictionary<string, object> data, string name, long expected)
            {
                object number;
                if (!data.TryGetValue(name, out number)) return expected == 0;
                return (number is int || number is long) && Convert.ToInt64(number) == expected;
            }

            private static bool HasId(Dictionary<string, object> records, object value)
            {
                return value is int && records.ContainsKey(((int)value).ToString(CultureInfo.InvariantCulture));
            }

            private static object[] Rows(Dictionary<string, object> row, string name)
            {
                object raw;
                if (!row.TryGetValue(name, out raw) || !(raw is object[]))
                    throw new InvalidDataException("英雄统计缺少搭配、出装或加点列表。");
                return (object[])raw;
            }

            private static void CheckStat(object win, object games)
            {
                if (!(games is int) || (int)games <= 0 || !(win is double || win is decimal || win is int))
                    throw new InvalidDataException("胜率或场次格式不正确。");
                double rate = Convert.ToDouble(win);
                if (double.IsNaN(rate) || rate < 0 || rate > 1)
                    throw new InvalidDataException("胜率超出有效范围。");
            }

            private static object[] StatRow(object value, int length)
            {
                var row = value as object[];
                if (row == null || row.Length != length)
                    throw new InvalidDataException("统计记录格式不正确。");
                CheckStat(row[length - 2], row[length - 1]);
                return row;
            }

            private static void CheckEquipment(Dictionary<string, object> hero, Dictionary<string, object> items)
            {
                foreach (string group in new[] { "items", "boots" })
                    foreach (var entry in Rows(hero, group))
                        if (!HasId(items, StatRow(entry, 3)[0])) throw new InvalidDataException("装备编号无效。");
                foreach (var entry in Rows(hero, "builds"))
                {
                    var ids = StatRow(entry, 3)[0] as object[];
                    if (ids == null || ids.Length != 3) throw new InvalidDataException("三件套记录格式不正确。");
                    foreach (object id in ids)
                        if (!HasId(items, id)) throw new InvalidDataException("三件套含有无效的装备编号。");
                }
                foreach (var entry in Rows(hero, "skills"))
                {
                    var skill = StatRow(entry, 4);
                    if (!IsAbility(skill[0]) || !IsAbility(skill[1]) || skill[0].Equals(skill[1]))
                        throw new InvalidDataException("加点记录格式不正确。");
                }
            }

            private static bool IsAbility(object value)
            {
                string name = value as string;
                return name == "Q" || name == "W" || name == "E" || name == "R";
            }

            private static Dictionary<string, object> Records(object value)
            {
                var rows = value as Dictionary<string, object>;
                if (rows == null || rows.Count == 0) throw new InvalidDataException("数据缺少必要记录。");
                foreach (string id in rows.Keys)
                    if (!Regex.IsMatch(id, @"\A[1-9][0-9]{0,9}\z")) throw new InvalidDataException("资料编号异常。");
                return rows;
            }
        }

        internal static Statistics Open()
        {
            // A saved empty string is an explicit offline choice.
            string source = DefaultSource;
            if (File.Exists(Settings))
            {
                try { source = Normalize(File.ReadAllText(Settings, Utf8)); }
                catch (ArgumentException) { source = ""; }
            }
            return new Statistics(source);
        }

        internal Statistics(string source)
        {
            Source = Normalize(source);
            builtin = Manifest.Parse(ReadSmallFile(Path.Combine(Bundled, "manifest.json"), MaxManifest));
            DataPath = Path.Combine(Bundled, "stats.json");
            builtin.Verify(ReadSmallFile(DataPath, builtin.size), false);
            active = builtin;
            if (Source.Length == 0) return;
            string projectKey = Program.Sha256(new MemoryStream(Utf8.GetBytes(Source)));
            cache = Path.Combine(Program.AppHome, "data", projectKey.Substring(0, 32));
            SelectCache();
        }

        private static string Normalize(string raw)
        {
            string input = raw.Trim().TrimEnd('/');
            if (input.Length == 0) return "";
            Uri uri;
            if (!Uri.TryCreate(input, UriKind.Absolute, out uri) || uri.Scheme != "https"
                || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0
                || uri.Fragment.Length != 0 || input.Length > 500
                || (uri.Host != "github.com" && uri.Host != "gitlab.com" && uri.Host != "jihulab.com"))
                throw new ArgumentException("请填写 GitHub、GitLab 或极狐 GitLab 的 HTTPS 项目地址。");
            string path = uri.AbsolutePath.Trim('/');
            string[] parts = path.Split('/');
            if (parts.Length > 2 && parts[parts.Length - 1] == "data")
                path = path.Substring(0, path.Length - 5);
            if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                path = path.Substring(0, path.Length - 4);
            parts = path.Split('/');
            if (parts.Length < 2 || (uri.Host == "github.com" && parts.Length != 2))
                throw new ArgumentException("项目地址需要包含用户名和仓库名。");
            foreach (string part in parts)
                if (!Regex.IsMatch(part, @"\A[a-zA-Z0-9_][a-zA-Z0-9._-]*\z"))
                    throw new ArgumentException("请复制仓库首页地址。");
            return "https://" + uri.Host + "/" + path;
        }

        private string[] Feeds()
        {
            Uri uri = new Uri(Source);
            if (uri.Host != "github.com") return new[] { Source + "/-/raw/main/data/" };
            // The two valid GitHub branch URLs may have independently cached responses.
            string raw = "https://raw.githubusercontent.com" + uri.AbsolutePath;
            return new[] {
                raw + "/refs/heads/main/data/",
                "https://cdn.jsdelivr.net/gh" + uri.AbsolutePath + "@main/data/",
                raw + "/main/data/"
            };
        }

        private static byte[] ReadSmallFile(string path, int limit)
        {
            if (new FileInfo(path).Length > limit) throw new InvalidDataException("文件过大。");
            return File.ReadAllBytes(path);
        }

        private void SelectCache()
        {
            string manifestPath = Path.Combine(cache, "manifest.json");
            if (!File.Exists(manifestPath)) return;
            try
            {
                var manifest = Manifest.Parse(ReadSmallFile(manifestPath, MaxManifest));
                if (manifest.CompareTo(active) < 0 || manifest.sha256 == active.sha256) return;
                string file = Path.Combine(cache, manifest.sha256 + ".json");
                manifest.Verify(ReadSmallFile(file, manifest.size), true);
                DataPath = file;
                active = manifest;
            }
            catch (Exception ex)
            {
                Program.SmokeLog("Invalid local statistics: " + ex.Message);
            }
        }

        internal void SaveSource()
        {
            AtomicWrite(Settings, Utf8.GetBytes(Source));
        }

        private static void AtomicWrite(string path, byte[] body)
        {
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            // Keep the temporary name independent of the 64-character snapshot hash.
            string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temp, body);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private static async Task<byte[]> Download(string address, int limit, CancellationToken cancel)
        {
            var handler = new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            using (var client = new HttpClient(handler))
            {
                client.Timeout = TimeSpan.FromSeconds(limit == MaxManifest ? 6 : 20);
                client.MaxResponseContentBufferSize = limit;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("TideMayhem/" + Program.Version);
                client.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                using (var response = await client.GetAsync(address, cancel).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
        }

        // The framework's HTTP timeout can outlive the requested deadline during DNS lookup.
        // Stop waiting for COS even if the network stack is still cancelling the request.
        private static async Task<byte[]> DownloadMirror(string name, int limit, int seconds, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                var request = Download(CosMirror.Root + "data/" + name, limit, stop.Token);
                var deadline = Task.Delay(TimeSpan.FromSeconds(seconds), stop.Token);
                var first = await Task.WhenAny(request, deadline).ConfigureAwait(false);
                stop.Cancel();
                if (first != request)
                {
                    ObserveLateFailure(request);
                    cancel.ThrowIfCancellationRequested();
                    throw new TimeoutException("COS 数据请求超时。");
                }
                cancel.ThrowIfCancellationRequested();
                return await request.ConfigureAwait(false);
            }
        }

        private static void ObserveLateFailure(Task request)
        {
            request.ContinueWith(t => Program.SmokeLog("COS request ended: " + t.Exception.GetBaseException().Message),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        private static async Task<Manifest> ReadManifest(string feed, CancellationToken cancel)
        {
            try
            {
                var raw = await Download(feed + "manifest.json", MaxManifest, cancel).ConfigureAwait(false);
                return Manifest.Parse(raw);
            }
            catch (Exception ex)
            {
                cancel.ThrowIfCancellationRequested();
                Program.SmokeLog("Manifest unavailable: " + ex.Message);
                return null;
            }
        }

        private static async Task<Manifest[]> CheckFeeds(string[] feeds,CancellationToken cancel)
        {
            if(feeds.Length==1)return new[]{await ReadManifest(feeds[0],cancel).ConfigureAwait(false)};
            // Both official GitHub paths have independent caches. When they agree,
            // a stalled CDN shouldn't hold up the update for the entire timeout.
            using(var fallback=CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                var primary=ReadManifest(feeds[0],cancel);
                var mirror=ReadManifest(feeds[1],fallback.Token);
                var alternate=ReadManifest(feeds[2],cancel);
                var raw=await Task.WhenAll(primary,alternate).ConfigureAwait(false);
                if(raw[0]!=null && raw[1]!=null && raw[0].sha256==raw[1].sha256 &&
                   raw[0].CompareTo(raw[1])==0 && !mirror.IsCompleted)
                {
                    await Task.WhenAny(mirror,Task.Delay(350,cancel)).ConfigureAwait(false);
                    cancel.ThrowIfCancellationRequested();
                    if(!mirror.IsCompleted) {
                        fallback.Cancel();
                        return new[]{raw[0],null,raw[1]};
                    }
                }
                return new[]{raw[0],await mirror.ConfigureAwait(false),raw[1]};
            }
        }

        private static async Task<byte[]> ReadSnapshot(string[] feeds, int best, Manifest incoming, CancellationToken cancel)
        {
            for (int attempt = 0; attempt < feeds.Length; attempt++)
            {
                string feed = feeds[(best + attempt) % feeds.Length];
                try
                {
                    var bytes = await Download(feed + "stats.json", incoming.size, cancel).ConfigureAwait(false);
                    // Both endpoints must satisfy the same newest manifest, even on retry.
                    incoming.Verify(bytes, true);
                    return bytes;
                }
                catch (Exception ex)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (attempt + 1 == feeds.Length) throw;
                    Program.SmokeLog("Retrying statistics on alternate host: " + ex.Message);
                }
            }
            throw new InvalidDataException("没有可用的数据源。");
        }

        internal async Task<bool> Update(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (Source.Length == 0) return false;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            Manifest incoming = null;
            byte[] bytes = null;
            bool primary = false;
            if (Source == DefaultSource && !string.IsNullOrEmpty(CosMirror.Root))
            {
                try
                {
                    var raw = await DownloadMirror("manifest.json", MaxManifest, 3, cancel).ConfigureAwait(false);
                    var mirror = Manifest.Parse(raw);
                    cancel.ThrowIfCancellationRequested();
                    if (mirror.CompareTo(active) == 0 && mirror.sha256 == active.sha256 && mirror.size == active.size)
                        return false;
                    // A mirror must never overwrite a same-batch correction from GitHub.
                    if (mirror.Replaces(active, false))
                    {
                        var body = await DownloadMirror(mirror.sha256 + ".json", mirror.size, 12, cancel).ConfigureAwait(false);
                        mirror.Verify(body, true);
                        incoming = mirror;
                        bytes = body;
                    }
                }
                catch (Exception ex)
                {
                    cancel.ThrowIfCancellationRequested();
                    Program.SmokeLog("COS statistics unavailable: " + ex.Message);
                }
            }
            if (incoming == null)
            {
                cancel.ThrowIfCancellationRequested();
                string[] feeds = Feeds();
                Manifest[] manifests = await CheckFeeds(feeds,cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                int best = 0;
                for (int i = 1; i < manifests.Length; i++)
                    if (manifests[i] != null && (manifests[best] == null || manifests[i].CompareTo(manifests[best]) > 0))
                        best = i;
                incoming = manifests[best];
                if (incoming == null) throw new IOException("暂时无法读取统计清单。");
                primary = best == 0;
                if (!incoming.Replaces(active, primary)) return false;
                bytes = await ReadSnapshot(feeds, best, incoming, cancel).ConfigureAwait(false);
            }
            cancel.ThrowIfCancellationRequested();

            // Publish the small manifest last so an interruption keeps the last valid snapshot.
            using (var gate = new Mutex(false, @"Local\TideStats-" + Path.GetFileName(cache)))
            {
                try
                {
                    int result = WaitHandle.WaitAny(new WaitHandle[] { gate, cancel.WaitHandle }, 4000);
                    if (result == WaitHandle.WaitTimeout) throw new IOException("另一个窗口正在更新。");
                    if (result == 1) cancel.ThrowIfCancellationRequested();
                }
                catch (AbandonedMutexException) { }
                try
                {
                    string previousHash = active.sha256;
                    SelectCache();
                    cancel.ThrowIfCancellationRequested();
                    if (!incoming.Replaces(active, primary))
                        return active.sha256 != previousHash;
                    string path = Path.Combine(cache, incoming.sha256 + ".json");
                    AtomicWrite(path, bytes);
                    cancel.ThrowIfCancellationRequested();
                    AtomicWrite(Path.Combine(cache, "manifest.json"), incoming.Raw);
                    DataPath = path;
                    active = incoming;
                    return true;
                }
                finally { gate.ReleaseMutex(); }
            }
        }
    }
}
