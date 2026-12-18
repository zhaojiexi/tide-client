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
    // UI-thread state. A stationary pointer gets a short, bounded burst;
    // keeping it parked on an icon does not leave OCR running.
    internal sealed class HeldTooltipGate
    {
        private Size screen;
        private Point anchor;
        private long next, sampled;
        private int remaining;
        private bool awaiting;
        private string previous;

        internal void Reset()
        {
            screen = Size.Empty;
            previous = null;
            awaiting = false;
            remaining = 0;
        }

        private bool Near(Point point)
        {
            int tolerance = Math.Max(3, screen.Height / 240);
            return Math.Abs(point.X - anchor.X) <= tolerance && Math.Abs(point.Y - anchor.Y) <= tolerance;
        }

        internal bool NeedsSampleSoon(Size size, Point cursor)
        {
            return HeldTooltipReader.InSlots(size,cursor) &&
                (screen != size || !Near(cursor) || remaining > 0);
        }

        internal bool Due(long now, Size size, Point cursor, bool eligible)
        {
            if (!eligible || HeldTooltipReader.Area(size, cursor).IsEmpty) { Reset(); return false; }
            if (screen != size || !Near(cursor))
            {
                Reset();
                screen = size;
                anchor = cursor;
                next = now + (HeldTooltipReader.InSlots(size, cursor) ? 100 : 440);
                remaining = 3;
                return false;
            }
            if (remaining == 0 || now < next) return false;
            if (awaiting || now - sampled > 2000) previous = null;
            sampled = now;
            next = now + (HeldTooltipReader.InSlots(size, cursor) ? 100 : 300);
            --remaining;
            awaiting = true;
            return true;
        }

        internal string Verify(long now, Point cursor, string id)
        {
            if (!awaiting) return null;
            awaiting = false;
            if (!Near(cursor) || now < sampled || now - sampled > 1800)
            {
                Reset();
                return null;
            }
            if (!String.IsNullOrEmpty(id) && previous == id)
            {
                remaining = 0;
                previous = null;
                return id;
            }
            previous = id;
            return null;
        }
    }

    // Worker only. No capture, input simulation or persistent image cache.
    // A candidate may share a glyph with other augments. Require both a full,
    // unique heading and its glyph, in the popup itself or under the pointer.
    internal sealed class HeldTooltipReader
    {
        private readonly Dictionary<string,string> titles = new Dictionary<string,string>();
        private readonly TitleTemplates templates;
        private readonly HeldIconReader icons;
        private readonly OcrEngine engine;

        internal HeldTooltipReader(Dictionary<string,string> names, HeldIconReader icons)
        {
            this.icons = icons;
            foreach (var entry in names)
            {
                string title = Key(entry.Value);
                if (title.Length != 0) titles[title] = titles.ContainsKey(title) ? null : entry.Key;
            }
            var unique = new Dictionary<string,string>();
            foreach (var entry in names)
            {
                string id;
                if (titles.TryGetValue(Key(entry.Value), out id) && id != null) unique[id] = entry.Value;
            }
            templates = new TitleTemplates(unique);
            try { engine = OcrEngine.TryCreateFromLanguage(new Language("zh-CN")); }
            catch (Exception) { } // The full-heading template check is still available.
        }

        // Keep punctuation: two distinct Chinese names differ only by a '!'.
        private static string Key(string text)
        {
            var key = new StringBuilder();
            foreach (char c in (text ?? "").Normalize(NormalizationForm.FormKC))
                if (!Char.IsWhiteSpace(c)) key.Append(Char.ToUpperInvariant(c));
            return key.ToString();
        }

        internal static bool InSlots(Size gameSize, Point cursor)
        {
            int h = gameSize.Height;
            int dx = gameSize.Width / 2 - cursor.X;
            return h >= 600 && h <= 8640 && dx >= .15*h && dx <= .425*h &&
                   cursor.Y >= .9*h && cursor.Y < h;
        }

        internal static Rectangle Area(Size gameSize, Point cursor)
        {
            int h = gameSize.Height;
            if (h < 600 || h > 8640 || gameSize.Width < 720 || !HeldIconReader.Area(gameSize).Contains(cursor))
                return Rectangle.Empty;
            int unit = Math.Min(h, 2160);
            Rectangle crop = Rectangle.FromLTRB(cursor.X - unit / 2, cursor.Y - unit / 3,
                                                cursor.X + unit / 2, cursor.Y + unit / 14);
            if (InSlots(gameSize, cursor)) {
                int cx = gameSize.Width / 2;
                crop = Rectangle.Union(crop, Rectangle.FromLTRB(cx - unit * 37 / 100,
                    h - unit * 56 / 100, cx + unit * 37 / 100, h - unit / 6));
            }
            return Rectangle.Intersect(new Rectangle(Point.Empty, gameSize), crop);
        }

        // The full heading plus the icon directly under the cursor are evidence
        // even if we started mid-game or never saw every card in the offer.
        internal string Read(Bitmap crop, Size gameSize, Point cursor)
        {
            Rectangle area = Area(gameSize, cursor);
            if (icons == null || crop == null || area.IsEmpty || crop.Size != area.Size) return null;
            bool slots = InSlots(gameSize, cursor);
            cursor.Offset(-area.X, -area.Y);
            int width = crop.Width, height = crop.Height;
            int[] pixels = new int[width * height];
            var bits = crop.LockBits(new Rectangle(Point.Empty, crop.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; ++y)
                    Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), pixels, y * width, width);
            }
            finally { crop.UnlockBits(bits); }
            if (slots) {
                string found = Centered(crop, pixels, area, gameSize);
                if (found != null) return found;
            }
            Rectangle header = Header(pixels, width, height, cursor, Math.Min(gameSize.Height, 2160));
            if (header.IsEmpty) return null;
            string id = Heading(crop, pixels, header, Math.Min(gameSize.Height, 2160));
            if (id == null) return null;
            return icons.SupportsTitle(crop, gameSize, cursor, id) ? id : null;
        }

        private string Heading(Bitmap crop, int[] pixels, Rectangle region, int unit)
        {
            // Heavy contrast can join strokes. Retry the same line more softly,
            // then compare the complete heading against rendered local names.
            // Never use fragments, body text or the icon alone as a title.
            string id;
            if (engine != null &&
                (titles.TryGetValue(Key(Recognize(pixels,crop.Width,region,2)),out id) ||
                 titles.TryGetValue(Key(Recognize(pixels,crop.Width,region,1)),out id))) return id;
            return templates.Match(crop,region,unit/54f);
        }

        // This layout is anchored to the HUD, not the cursor. Its bottom border
        // sits well above the hovered slot, and a large glyph precedes the title.
        private string Centered(Bitmap crop, int[] p, Rectangle area, Size screen)
        {
            int unit = Math.Min(screen.Height, 2160), w = crop.Width;
            int center = screen.Width / 2 - area.Left, bottom = screen.Height - area.Top;
            int pad = Math.Max(2, unit / 360);
            for (int y = 0; y < bottom - unit / 4; ++y) {
                if (center < 0 || center >= w || !Rim(p[y*w + center])) continue;
                int left = center, right = center;
                while (left > 0 && Rim(p[y*w + left-1])) --left;
                while (right+1 < w && Rim(p[y*w + right+1])) ++right;
                if (left == 0 || right == w-1 || right-left < unit*.53 ||
                    right-left > unit*.72 || Math.Abs(left+right-2*center) > unit/40) continue;
                int sides = 0, dark = 0, total = 0;
                for (int row = y+pad; row < y+unit/17; ++row) {
                    int at = row*w;
                    if ((Rim(p[at+left]) || Rim(p[at+left+1])) &&
                        (Rim(p[at+right]) || Rim(p[at+right-1]))) ++sides;
                    for (int x = left+unit/12; x < right-pad; x+=5) {
                        if (((p[at+x]>>8)&255) < 85) ++dark;
                        ++total;
                    }
                }
                if (sides < unit/40 || dark*10 < total*7) continue;
                // The bottom can be partly covered by the HUD. Require a gold
                // edge across the center in the narrow band above the skills.
                bool edge = false;
                for (int row=Math.Max(y+unit/14,bottom-unit/4); row<bottom-unit/6; ++row) {
                    int n=0;
                    for (int x=center-unit/8; x<center+unit/8; ++x)
                        if (Rim(p[row*w+x])) ++n;
                    if (n > unit/7) { edge=true; break; }
                }
                if (!edge) continue;
                int x1=right,x2=left,first=y+unit/28,last=y;
                for (int row=y+unit/180; row<y+unit/29; ++row)
                    for (int x=left+unit*63/1000; x<right-pad*2; ++x) {
                        if (((p[row*w+x]>>8)&255)<115) continue;
                        x1=Math.Min(x1,x);x2=Math.Max(x2,x);
                        first=Math.Min(first,row);last=Math.Max(last,row);
                    }
                if (x1-left>unit/10 || last-first<unit/100 || x2-x1<unit/50) return null;
                var title = Rectangle.FromLTRB(x1-1,first-1,x2+2,last+2);
                string id=Heading(crop,p,title,unit);
                if (id == null) return null;
                int side=(int)Math.Round(unit*.062);
                using (var tile=crop.Clone(new Rectangle(left+pad,y+pad,side,side),PixelFormat.Format32bppArgb))
                    return icons.SupportsHeader(tile,unit,id) ? id : null;
            }
            return null;
        }

        private static bool Rim(int color)
        {
            int r = (color >> 16) & 255, g = (color >> 8) & 255, b = color & 255;
            return r >= 62 && g >= 42 && r >= g - 6 && r - b > 16 && r - g < 90;
        }

        // Detect the top edge and sides of a nearby dark, gold-bordered popup.
        // Take only its first line. Never search for names in the entire box.
        private static Rectangle Header(int[] pixels, int w, int h, Point cursor, int unit)
        {
            int minWidth = unit / 7, pad = Math.Max(3, unit / 240), reach = unit / 16;
            for (int y = 0; y < cursor.Y - unit / 24; ++y)
            for (int x = 0; x < w; ++x)
            {
                if (!Rim(pixels[y * w + x])) continue;
                int left = x;
                while (x + 1 < w && Rim(pixels[y * w + x + 1])) ++x;
                int right = x;
                if (right - left < minWidth || left == 0 || right == w - 1 ||
                    cursor.X < left - reach || cursor.X > right + reach) continue;
                int sides = 0, dark = 0, total = 0;
                for (int row = y + pad; row < y + unit / 24; ++row)
                {
                    int offset = row * w;
                    if ((Rim(pixels[offset + left]) || Rim(pixels[offset + left + 1])) &&
                        (Rim(pixels[offset + right]) || Rim(pixels[offset + right - 1]))) ++sides;
                    for (int col = left + pad; col < right - pad; col += 5)
                    {
                        if (((pixels[offset + col] >> 8) & 255) < 85) ++dark;
                        ++total;
                    }
                }
                if (sides < unit / 50 || dark * 10 < total * 7) continue;
                // Reject a tooltip elsewhere on the HUD. Its bottom must be
                // near this pointer; a horizontal divider alone is insufficient.
                bool near = false;
                for (int row = Math.Max(y + unit / 24, cursor.Y - reach);
                     row < Math.Min(h, cursor.Y + reach); ++row)
                {
                    int edge = 0;
                    for (int col = left + pad; col < right - pad; ++col)
                        if (Rim(pixels[row*w+col])) ++edge;
                    if (edge > (right-left) * .8) { near = true; break; }
                }
                if (!near) continue;
                int first = -1, last = -1;
                for (int row = y + pad; row < Math.Min(h, y + unit / 16); ++row)
                {
                    int ink = 0;
                    for (int col = left + pad; col < right - pad; ++col)
                        if (((pixels[row*w+col] >> 8) & 255) >= 135) ++ink;
                    if (ink >= 3)
                    {
                        if (first < 0) first = row;
                        last = row;
                    }
                    else if (last >= 0 && row-last >= Math.Max(2, unit/420)) break;
                }
                // Do not skip a noisy or unreadable heading to try a line below.
                if (first < 0 || first-y > unit/36 || last-first < unit/130 || last-first > unit/26)
                    return Rectangle.Empty;
                int x1 = right, x2 = left;
                for (int row=first; row<=last; ++row)
                    for (int col=left+pad; col<right-pad; ++col)
                        if (((pixels[row*w+col]>>8)&255) >= 115)
                        {
                            x1 = Math.Min(x1,col);
                            x2 = Math.Max(x2,col);
                        }
                return Rectangle.FromLTRB(x1-1, first-1, x2+2, Math.Min(h,last+2));
            }
            return Rectangle.Empty;
        }

        private string Recognize(int[] pixels, int stride, Rectangle r, int contrast)
        {
            int zoom = r.Height >= 32 ? 1 : r.Height >= 18 ? 2 : 4;
            int w = (r.Width*zoom+27)&~3, h = r.Height*zoom+24;
            if (w > OcrEngine.MaxImageDimension || h > OcrEngine.MaxImageDimension) return null;
            var sheet = new byte[w*h];
            for (int i=0; i<sheet.Length; ++i) sheet[i]=255;
            for (int y=0; y<r.Height*zoom; ++y)
                for (int x=0; x<r.Width*zoom; ++x)
                {
                    int value = (pixels[(r.Top+y/zoom)*stride+r.Left+x/zoom] >> 8) & 255;
                    sheet[(y+12)*w+x+12]=(byte)Math.Min(255,Math.Max(0,(245-value)*contrast));
                }
            try
            {
                using (var writer = new DataWriter())
                {
                    writer.WriteBytes(sheet);
                    using (var image = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),
                               BitmapPixelFormat.Gray8,w,h,BitmapAlphaMode.Ignore))
                    {
                        var done = new TaskCompletionSource<bool>();
                        var task = engine.RecognizeAsync(image);
                        task.Completed = (op,status) => done.TrySetResult(true);
                        if (!done.Task.Wait(1200)) { task.Cancel(); return null; }
                        var result = task.GetResults();
                        return result.Lines.Count == 1 ? result.Lines[0].Text : null;
                    }
                }
            }
            catch (Exception) { return null; }
        }
    }
}
