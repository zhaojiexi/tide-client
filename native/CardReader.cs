using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Tide
{
    // Single worker only. Read the title strip first; examine the icon strip
    // once per changed offer, not on each poll of a stationary selection.
    internal sealed class CardReader
    {
        private const int TileWidth = 464, TileHeight = 112;
        private readonly Dictionary<string, string> titles = new Dictionary<string, string>();
        private readonly OcrEngine engine;
        private ulong fingerprint;
        private string[] previous;
        private int approximateSlots;
        private OfferIconReader icons;
        private string[] checkedTitles, checkedSlots;
        private int checkedApproximate;
        private Size checkedSize;
        internal bool NeedsIconCheck { get; private set; }
        private static readonly string[] None = new string[0];
        internal string Status { get; private set; }

        internal CardReader(Dictionary<string, string> names)
        {
            foreach (var pair in names)
            {
                string key = Clean(pair.Value);
                if (key.Length != 0) titles[key] = titles.ContainsKey(key) ? "" : pair.Key;
            }
            try { engine = OcrEngine.TryCreateFromLanguage(new Language("zh-CN")); }
            catch (Exception) { Status = "无法启动 Windows 中文文字识别"; return; }
            Status = engine == null ? "请安装 Windows 简体中文 OCR 语言包" : "等待选牌";
        }

        internal static Rectangle Band(Size client)
        {
            int width = Math.Min(client.Width, (int)Math.Ceiling(client.Height * 1.32));
            return new Rectangle((client.Width - width) / 2, (int)(client.Height * .378),
                                 width, (int)Math.Ceiling(client.Height * .064));
        }

        internal static Point[] Anchors(Size client, int count)
        {
            Point[] row = new Point[count];
            for (int i = 0; i < count; ++i)
                row[i] = new Point((int)Math.Round(client.Width * .5 + (i - (count - 1) * .5) * client.Height * .342),
                                   (int)(client.Height * .30));
            return row;
        }

        // Reject ordinary scenes using sparse samples of the central glyphs and
        // the dark area above and below them. Do not call the OCR engine here.
        private static int Score(BitmapData data, Size client, int count)
        {
            int score = 0, h = client.Height, step = Math.Max(1, h / 360);
            int rx = (int)(h * .052), ry = (int)(h * .019);
            int left = Band(client).Left, cy = data.Height / 2;
            foreach (Point point in Anchors(client, count))
            {
                int cx = point.X - left;
                if (cx - rx < 0 || cx + rx >= data.Width) return -1;
                int bright = 0, dark = 0, total = 0, margin = 0, quiet = 0;
                for (int x = -rx; x <= rx; x += step)
                {
                    int side = (int)(h * .025);
                    if (Marshal.ReadByte(data.Scan0, (cy - side) * data.Stride + (cx + x) * 4 + 1) < 120) ++quiet;
                    if (Marshal.ReadByte(data.Scan0, (cy + side) * data.Stride + (cx + x) * 4 + 1) < 120) ++quiet;
                    margin += 2;
                }
                if (quiet * 5 < margin * 4) continue;
                for (int y = -ry; y <= ry; y += step)
                {
                    int offset = (cy + y) * data.Stride + cx * 4;
                    for (int x = -rx; x <= rx; x += step)
                    {
                        int green = Marshal.ReadByte(data.Scan0, offset + x * 4 + 1);
                        if (green > 154) ++bright;
                        if (green < 106) ++dark;
                        ++total;
                    }
                }
                if (dark * 2 > total && bright * 55 > total && bright * 2 < total)
                    ++score;
            }
            return score;
        }

        // Hash only the title area, excluding the animated gaps between cards.
        private static ulong Signature(BitmapData data, Size client, int count)
        {
            int step = Math.Max(1, client.Height / 500), left = Band(client).Left;
            int rx = (int)(client.Height * .111), ry = (int)(client.Height * .022);
            ulong hash = (ulong)count ^ ((ulong)client.Height << 16);
            foreach (Point point in Anchors(client, count))
            {
                int start = Math.Max(0, point.X - left - rx);
                int end = Math.Min(data.Width, point.X - left + rx);
                for (int y = -ry; y <= ry; y += step)
                {
                    int offset = (data.Height / 2 + y) * data.Stride;
                    for (int x = start; x < end; x += step)
                    {
                        uint ink = Marshal.ReadByte(data.Scan0, offset + x * 4 + 1) > 145 ? 1u : 0u;
                        hash = unchecked((hash ^ ink) * 1099511628211UL);
                    }
                }
            }
            return hash;
        }

        // Normalize to black-on-white and stack the titles in a single OCR job.
        // Ignore bright vertical strokes spanning the whole strip (card borders).
        private static byte[] Stack(BitmapData data, Size client, int count)
        {
            byte[] sheet = new byte[TileWidth * TileHeight * count];
            for (int j = 0; j < sheet.Length; ++j) sheet[j] = 255;
            Point[] centers = Anchors(client, count);
            int left = Band(client).Left;
            for (int slot = 0; slot < count; ++slot)
            {
                int cx = centers[slot].X - left;
                for (int x = 4; x < TileWidth - 4; ++x)
                {
                    double sourceX = cx + (x - TileWidth / 2) * client.Height / 1600.0;
                    int sx = (int)sourceX;
                    if (sx < 0 || sx + 1 >= data.Width) continue;
                    double dx = sourceX - sx;
                    int first = slot * TileHeight * TileWidth + x;
                    int bright = 0;
                    for (int y = 14; y < TileHeight - 14; ++y)
                    {
                        double sourceY = data.Height / 2 + (y - TileHeight / 2) * client.Height / 1600.0;
                        int sy = (int)sourceY, offset = sy * data.Stride + sx * 4 + 1;
                        double dy = sourceY - sy;
                        double top = Marshal.ReadByte(data.Scan0, offset) * (1 - dx) + Marshal.ReadByte(data.Scan0, offset + 4) * dx;
                        offset += data.Stride;
                        double bottom = Marshal.ReadByte(data.Scan0, offset) * (1 - dx) + Marshal.ReadByte(data.Scan0, offset + 4) * dx;
                        int value = (int)(top * (1 - dy) + bottom * dy);
                        sheet[first + y * TileWidth] = (byte)Math.Max(0, Math.Min(255, (205 - value) * 3));
                        if (value > 145) ++bright;
                    }
                    if (bright > 64)
                        for (int y = 14; y < TileHeight - 14; ++y) sheet[first + y * TileWidth] = 255;
                }
            }
            return sheet;
        }

        // Called on the same worker as Read. Never invalidate an in-flight OCR job.
        internal void ForgetOffer()
        {
            previous=checkedTitles=checkedSlots=null;
            fingerprint=0; NeedsIconCheck=false;
        }

        internal static Rectangle IconBand(Size client)
        {
            int width=Math.Min(client.Width,(int)Math.Ceiling(client.Height*1.18));
            int top=(int)(client.Height*.20);
            return new Rectangle((client.Width-width)/2,top,width,Band(client).Top-top);
        }

        private string[] ReuseIcons(Size client)
        {
            if(previous.Length==0){checkedTitles=checkedSlots=null;return None;}
            if(checkedTitles!=null && checkedSize==client && checkedApproximate==approximateSlots
               && Same(checkedTitles,previous))
                return (string[])checkedSlots.Clone();
            NeedsIconCheck=true;
            // A missing atlas or a failed capture must never turn tentative
            // one-character OCR corrections into confirmed offers.
            var exact=(string[])previous.Clone();
            for(int i=0;i<exact.Length;i++)if((approximateSlots&(1<<i))!=0)exact[i]="";
            return exact;
        }

        private static bool Same(string[] a,string[] b)
        {
            if(a==null || b==null || a.Length!=b.Length)return false;
            for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return false;
            return true;
        }

        internal string[] VerifyIcons(Bitmap strip,Size client,string[] ids,string siteDirectory)
        {
            if(!NeedsIconCheck || previous==null || ids==null || ids.Length!=previous.Length ||
               strip==null || strip.Size!=IconBand(client).Size)return ids;
            if(icons==null)icons=new OfferIconReader(siteDirectory);
            checkedSlots=icons.Verify(strip,client,previous,approximateSlots);
            checkedSize=client; checkedTitles=(string[])previous.Clone(); checkedApproximate=approximateSlots;
            NeedsIconCheck=false;
            return (string[])checkedSlots.Clone();
        }

        internal string[] Read(Bitmap band, Size client)
        {
            NeedsIconCheck=false;
            if (engine == null) return None;
            if (band == null || client.Height < 480 || band.Size != Band(client).Size)
            {
                Status = "选牌识别区域不可用";
                ForgetOffer();
                return None;
            }
            byte[] sheet;
            int count;
            ulong hash;
            BitmapData data = band.LockBits(new Rectangle(Point.Empty, band.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int three = Score(data, client, 3), four = Score(data, client, 4);
                if (three < 2 && four < 3)
                {
                    ForgetOffer();
                    Status = "等待选牌";
                    return None;
                }
                count = four >= 3 && four > three ? 4 : 3;
                hash = Signature(data, client, count);
                if (previous != null && fingerprint == hash) return ReuseIcons(client);
                sheet = Stack(data, client, count);
            }
            finally { band.UnlockBits(data); }

            previous = null;
            try
            {
                string[] found = Recognize(sheet, count);
                int matched = 0;
                foreach (string id in found) if (!String.IsNullOrEmpty(id)) ++matched;
                Status = matched >= 2 ? "识别到 " + matched + " 张候选牌" : "等待清晰的选牌标题";
                previous = matched >= 2 ? found : None;
                fingerprint = hash;
                return ReuseIcons(client);
            }
            catch (Exception)
            {
                ForgetOffer();
                Status = "Windows 中文文字识别暂时不可用";
                return None;
            }
        }

        private string[] Recognize(byte[] sheet, int count)
        {
            string[] read = new string[count];
            using (var writer = new DataWriter())
            {
                writer.WriteBytes(sheet);
                using (var image = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Gray8,
                                                                         TileWidth, TileHeight * count, BitmapAlphaMode.Ignore))
                {
                    var completed = new TaskCompletionSource<bool>();
                    var operation = engine.RecognizeAsync(image);
                    operation.Completed = (op, status) => completed.TrySetResult(true);
                    if (!completed.Task.Wait(5000)) { operation.Cancel(); throw new TimeoutException(); }
                    foreach (var line in operation.GetResults().Lines)
                        foreach (var word in line.Words)
                        {
                            var box = word.BoundingRect;
                            int slot = (int)((box.Y + box.Height * .5) / TileHeight);
                            if (slot >= 0 && slot < count) read[slot] += word.Text;
                        }
                }
            }
            var ids = new string[count];
            approximateSlots=0;
            var seen = new HashSet<string>();
            int exact = 0;
            for (int i = 0; i < count; ++i)
            {
                string key = Clean(read[i]);
                if (titles.TryGetValue(key, out ids[i])) { if (ids[i].Length > 0) ++exact; }
                else { ids[i] = Approximate(key); approximateSlots |= 1 << i; }
                if (ids[i].Length > 0 && !seen.Add(ids[i])) return None;
            }
            return exact > 0 ? ids : None;
        }

        private static string Clean(string raw)
        {
            if (String.IsNullOrEmpty(raw)) return "";
            var text = new StringBuilder();
            foreach (char c in raw.Normalize(NormalizationForm.FormKC))
                if (Char.IsLetterOrDigit(c) || c == '!') text.Append(Char.ToUpperInvariant(c));
            return text.ToString();
        }

        // Very short titles and ambiguous near-matches must stay unidentified.
        private string Approximate(string key)
        {
            if (key.Length < 3) return "";
            string best = null;
            foreach (var item in titles)
            {
                if (item.Key.Length < 4 || item.Key.Length < key.Length || item.Key.Length > key.Length + 1) continue;
                // Accept a single substitution or one missing glyph. A second
                // possible title is enough to discard the tentative match.
                int i = 0;
                while (i < key.Length && key[i] == item.Key[i]) ++i;
                int gap = item.Key.Length - key.Length;
                if (gap == 0) ++i;
                while (i < key.Length && key[i] == item.Key[i + gap]) ++i;
                if (i != key.Length) continue;
                if (best != null) return "";
                best = item.Value;
            }
            return best ?? "";
        }
    }
}
