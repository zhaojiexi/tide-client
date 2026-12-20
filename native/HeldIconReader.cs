using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace Tide
{
    // Examine the caller's HUD crops only. Offer checks and independent
    // slot recovery use separate evidence and never retain screen images.
    internal sealed class HeldIconReader
    {
        private const int Source = 50, Grid = 24;
        private readonly Dictionary<string, Icon> icons = new Dictionary<string, Icon>();

        private sealed class Icon
        {
            internal byte[] Ink;
            internal float[] Feature;
            internal bool Unique = true;
            internal bool BrightStrokes;
            internal readonly List<Icon> Similar = new List<Icon>();
        }

        internal static Rectangle Area(Size gameSize)
        {
            return Rectangle.FromLTRB((int)(gameSize.Width * .06), (int)(gameSize.Height * .78),
                                      (int)(gameSize.Width * .53), gameSize.Height);
        }

        internal HeldIconReader(string siteDirectory)
        {
            string root = Path.Combine(siteDirectory, "assets");
            var atlas = new JavaScriptSerializer().Deserialize<Dictionary<string, int>>(
                File.ReadAllText(Path.Combine(root, "overlay.json")));
            using (var image = new Bitmap(Path.Combine(root, "overlay.png")))
            {
                foreach (var entry in atlas)
                {
                    if (!entry.Key.StartsWith("augments/", StringComparison.Ordinal)) continue;
                    int x = entry.Value % 24 * 52 + 1, y = entry.Value / 24 * 52 + 1;
                    var icon = new Icon { Ink = new byte[Source * Source] };
                    var bits = image.LockBits(new Rectangle(x, y, Source, Source), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        int sum = 0, count = 0;
                        for (int row = 0; row < Source; ++row)
                            for (int col = 0; col < Source; ++col)
                            {
                                int offset = row * bits.Stride + col * 4;
                                byte alpha = Marshal.ReadByte(bits.Scan0, offset + 3);
                                // Predict the visible contrast against a dark HUD.
                                // A translucent white line and an opaque dark line
                                // do not have the same brightness, even at equal alpha.
                                int light = Marshal.ReadByte(bits.Scan0, offset) + 2 * Marshal.ReadByte(bits.Scan0, offset + 1)
                                    + Marshal.ReadByte(bits.Scan0, offset + 2);
                                icon.Ink[row * Source + col] = (byte)((Math.Max(0,light-128)*alpha+446)/892);
                                if (alpha <= 150) continue;
                                sum += light;
                                ++count;
                            }
                        icon.BrightStrokes = count > 0 && sum >= 4 * 155 * count;
                    }
                    finally { image.UnlockBits(bits); }
                    icon.Feature = Normalized(Resize(icon.Ink, Grid));
                    if (icon.Feature == null) continue;
                    // Some different IDs share the glyph, others differ only in
                    // very faint edge decorations. Never guess between them.
                    foreach (Icon other in icons.Values)
                    {
                        double score = Dot(icon.Feature, other.Feature);
                        if (score >= .975) icon.Unique = other.Unique = false;
                        if (score >= .70)
                        {
                            icon.Similar.Add(other);
                            other.Similar.Add(icon);
                        }
                    }
                    icons.Add(entry.Key.Substring(9), icon);
                }
            }
        }

        // Area average the atlas contrast, retaining thin strokes in small icons.
        private static byte[] Resize(byte[] src, int size)
        {
            var result = new byte[size * size];
            for (int y = 0; y < size; ++y)
                for (int x = 0; x < size; ++x)
                {
                    int x0 = x * Source, y0 = y * Source, sum = 0;
                    for (int row = y0 / size; row * size < y0 + Source; ++row)
                    {
                        int dy = Math.Min((row + 1) * size, y0 + Source) - Math.Max(row * size, y0);
                        for (int col = x0 / size; col * size < x0 + Source; ++col)
                        {
                            int dx = Math.Min((col + 1) * size, x0 + Source) - Math.Max(col * size, x0);
                            sum += src[row * Source + col] * dx * dy;
                        }
                    }
                    result[y * size + x] = (byte)((sum + Source * Source / 2) / (Source * Source));
                }
            return result;
        }

        private static float[] Normalized(byte[] signal)
        {
            double mean = 0, power = 0;
            foreach (byte value in signal) mean += value;
            mean /= signal.Length;
            foreach (byte value in signal) power += (value - mean) * (value - mean);
            if (power < signal.Length * 24 * 24) return null;
            var output = new float[signal.Length];
            double gain = 1 / Math.Sqrt(power);
            for (int i = 0; i < output.Length; ++i) output[i] = (float)((signal[i] - mean) * gain);
            return output;
        }

        private static double Dot(float[] a, float[] b)
        {
            double score = 0;
            for (int i = 0; i < a.Length; ++i) score += a[i] * b[i];
            return score;
        }

        // Pick spatially separated stroke locations. Start the search at bright
        // image pixels only and test a handful of probes before comparing a tile.
        private static int[] Probes(byte[] template, int size, int stride)
        {
            int[] selected = new int[5];
            for (int j = 0; j < selected.Length; ++j)
            {
                int best = -1, weight = -1;
                for (int i = 0; i < template.Length; ++i)
                {
                    if (template[i] < 155) continue;
                    int spread = size * size;
                    for (int k = 0; k < j; ++k)
                    {
                        int dx = i % size - selected[k] % size, dy = i / size - selected[k] / size;
                        spread = Math.Min(spread, dx * dx + dy * dy);
                    }
                    int merit = spread * template[i];
                    if (merit > weight) { weight = merit; best = i; }
                }
                if (weight <= 0) return null;
                selected[j] = best;
            }
            for (int i = 0; i < selected.Length; ++i)
                selected[i] = selected[i] / size * stride + selected[i] % size;
            return selected;
        }

        private static byte[] Gray(Bitmap crop, int scale, int width, int height)
        {
            var result = new byte[width * height];
            var bits = crop.LockBits(new Rectangle(Point.Empty, crop.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var line = new byte[crop.Width * 4];
                var sums = new int[width];
                for (int y = 0; y < height; ++y)
                {
                    Array.Clear(sums, 0, width);
                    for (int dy = 0; dy < scale; ++dy)
                    {
                        Marshal.Copy(IntPtr.Add(bits.Scan0, (y * scale + dy) * bits.Stride), line, 0, line.Length);
                        for (int x = 0, p = 0; x < width; ++x)
                            for (int dx = 0; dx < scale; ++dx, p += 4)
                                sums[x] += line[p] + 2 * line[p + 1] + line[p + 2];
                    }
                    for (int x = 0; x < width; ++x)
                        result[y * width + x] = (byte)(sums[x] / (4 * scale * scale));
                }
            }
            finally { crop.UnlockBits(bits); }
            return result;
        }

        // Reject solid UI rectangles and unrelated texture cheaply. Re-centre
        // both samples since the small grid need not have the full tile's mean.
        private static bool Plausible(byte[] img,int pos,int width,int size,float[] model,bool previous)
        {
            int step=Math.Max(2,size/7),half=step/2,n=0;
            double sx=0,sy=0,xx=0,yy=0,xy=0;
            for(int y=half;y<size;y+=step)
                for(int x=half;x<size;x+=step){
                    double a=img[pos+y*width+x],b=model[y*size+x];
                    sx+=a;sy+=b;xx+=a*a;yy+=b*b;xy+=a*b;n++;
                }
            double cov=n*xy-sx*sy;
            double norm=(n*xx-sx*sx)*(n*yy-sy*sy);
            return norm<=1e-7 || (cov>0 && cov*cov>norm*(previous ? .065 : .18));
        }

        private static double Correlation(byte[] img, int offset, int width, int size, float[] model, int minimum = 30, byte[] subtract = null)
        {
            int sum = 0, power = 0;
            double product = 0;
            for (int y = 0, i = 0; y < size; ++y, offset += width)
                for (int x = 0; x < size; ++x, ++i)
                {
                    int value = img[offset + x];
                    if (subtract != null) value = Math.Max(0, value - subtract[offset + x]);
                    sum += value;
                    power += value * value;
                    product += value * model[i];
                }
            int area = size * size;
            double contrast = power - (double)sum * sum / area;
            return contrast > area * minimum * minimum ? product / Math.Sqrt(contrast) : 0;
        }

        private static bool ClearWinner(Icon icon, byte[] img, int offset, int width, int size, double score, bool fixedSlot=false, bool clipped=false)
        {
            // At a known slot, the native-size strokes can separate variants
            // which look alike on the coarse grid. Exact copies still tie.
            if (!icon.Unique && (!fixedSlot || score<.98)) return false;
            foreach (Icon other in icon.Similar)
            {
                byte[] tile = Resize(other.Ink, size);
                bool soft=fixedSlot && score<.97;
                double margin=soft ? .035 : fixedSlot && score>=.99 ? .014 : .023;
                if (SlotScore(img,offset,width,size,tile,clipped,soft ? 11 : icon.BrightStrokes ? 30 : 18) > score - margin) return false;
            }
            return true;
        }

        // A short-lived grayscale snapshot with the original dimensions appended.
        // The caller owns it for the current offer only. Never retain a Bitmap.
        internal static byte[] Baseline(Bitmap crop, Size gameSize)
        {
            if (crop == null || gameSize.Height < 600 || gameSize.Height > 8640 ||
                crop.Size != Area(gameSize).Size) return null;
            int scale = (gameSize.Height + 1599) / 1600;
            int width = crop.Width / scale, height = crop.Height / scale;
            if (width < 30 || width > 3200) return null;
            byte[] image = Gray(crop, scale, width, height);
            if (!Usable(image, image.Length)) return null;
            int end = image.Length;
            Array.Resize(ref image, end + 8);
            BitConverter.GetBytes(gameSize.Width).CopyTo(image, end);
            BitConverter.GetBytes(gameSize.Height).CopyTo(image, end + 4);
            return image;
        }

        private static bool Usable(byte[] image, int length)
        {
            int bright = 0, sum = 0;
            for (int i = 0; i < length; ++i)
            {
                sum += image[i];
                if (image[i] > 150) ++bright;
            }
            return sum >= length * 9 && sum < length * 105 && bright < length / 8;
        }

        private sealed class Hit
        {
            internal double Score;
            internal int Origin, Size;
            internal float[] Model;
            internal bool Multiple, Clipped;
        }

        private static bool Separate(int a, int b, int width, int size)
        {
            return Math.Abs(a % width - b % width) > size / 3 || Math.Abs(a / width - b / width) > size / 3;
        }

        // A solid HUD bar can weakly resemble a small glyph. Exclude it only
        // if the entire patch is unchanged, two-tone and has a filled rectangle.
        private static bool StaticPanel(byte[] before, byte[] after, int start, int width, int size, byte foreground)
        {
            byte background = before[start];
            int left = size, right = -1, top = size, bottom = -1, count = 0;
            for (int y = 0; y < size; ++y)
                for (int x = 0; x < size; ++x)
                {
                    int pos = start + y * width + x;
                    if (before[pos] != after[pos]) return false;
                    if (before[pos] == background) continue;
                    if (before[pos] != foreground) return false;
                    left = Math.Min(left, x); right = Math.Max(right, x);
                    top = Math.Min(top, y); bottom = y;
                    ++count;
                }
            return count > 0 && count == (right - left + 1) * (bottom - top + 1);
        }

        private static Point FirstSlot(Size game, int scale)
        {
            var area=Area(game);
            double unit=game.Height/1080.0;
            return new Point((int)Math.Round((game.Width/2.0-428*unit-area.X)/scale),
                             (int)Math.Round((1002*unit-area.Y)/scale));
        }
        // The champion portrait overlaps the lower right edge of slot 3.
        // Compare exactly the same visible pixels in the HUD and the atlas.
        private static double SlotScore(byte[] frame, int start, int width, int side,
                                        byte[] tile, bool clipped, int minimum, byte[] background=null)
        {
            int n=0,masked=0;
            double a=0,b=0,aa=0,bb=0,ab=0;
            for(int y=0;y<side;++y,start+=width)
            {
                int limit=clipped ? Math.Min(side,side+side/20-y/4) : side;
                if(clipped && y==side-1)break;
                for(int x=0;x<limit;++x)
                {
                    // A stationary bright HUD detail can show through the
                    // transparent area of a glyph. Require most of the cell
                    // to remain usable, and still verify new strokes below.
                    if(background!=null && background[start+x]>=105){
                        if(++masked*8>side*side)return 0;
                        continue;
                    }
                    int u=frame[start+x],v=tile[y*side+x];
                    a+=u; b+=v; aa+=u*u; bb+=v*v; ab+=u*v; ++n;
                }
            }
            double contrast=n*aa-a*a, power=n*bb-b*b;
            if(contrast<=n*(double)n*minimum*minimum || power<=0)return 0;
            return (n*ab-a*b)/Math.Sqrt(contrast*power);
        }

        // A previous pick can resemble a new one. Ignore only cells whose
        // actual strokes stayed in place, even if the HUD got brighter.
        private static int StableSlots(byte[] before,byte[] after,Size game,int scale,int width,int height)
        {
            Point first=FirstSlot(game,scale);
            double unit=game.Height/(1080.0*scale);
            int side=(int)Math.Round(41*unit),stable=0;
            byte[] tile=new byte[side*side];
            for(int slot=0;slot<6;++slot)
            {
                int x=first.X+(int)Math.Round(46*(slot%3)*unit)-side/2;
                int y=first.Y+(int)Math.Round(46*(slot/3)*unit)-side/2;
                if(x<0 || y<0 || x+side>width || y+side>height)continue;
                int origin=y*width+x;
                bool unchanged=true;
                for(int row=0;row<side;++row){
                    int start=origin+row*width;
                    Array.Copy(before,start,tile,row*side,side);
                    if(!unchanged)continue;
                    for(int col=0;col<side;++col)
                        if(before[start+col]!=after[start+col]){unchanged=false;break;}
                }
                if(unchanged){stable|=1<<slot;continue;}
                if(SlotScore(after,origin,width,side,tile,slot==2,18)>=.90)stable|=1<<slot;
            }
            return stable;
        }

        // Some HUD symbols have an inset of one pixel per edge at 1080p.
        // Their visible ink scales to 39px inside the regular 41px cell.
        private static int SmallestSlot(int side)
        {
            return Math.Min(side-1,(int)Math.Round(side*39.0/41));
        }

        // Use the six anchored cells before trying the broad search for
        // custom HUD layouts. Moving scenery outside the grid cannot veto
        // a pick or exhaust the broad search's comparison budget here.
        private static Hit FindInSlots(Icon icon,byte[] after,byte[] before,Size game,int scale,int width,int height,int skipMask)
        {
            Point first=FirstSlot(game,scale);
            double unit=game.Height/(1080.0*scale);
            int side=(int)Math.Round(41*unit),radius=Math.Max(1,(int)Math.Round(2*unit));
            var hit=new Hit();
            for(int s=SmallestSlot(side);s<=side+1;++s)
            {
                byte[] tile=Resize(icon.Ink,s);
                for(int slot=0;slot<6;++slot)
                {
                    if((skipMask & (1<<slot))!=0)continue;
                    int left=first.X+(int)Math.Round(46*(slot%3)*unit)-s/2;
                    int top=first.Y+(int)Math.Round(46*(slot/3)*unit)-s/2;
                    if(left<radius || top<radius || left+s+radius>width || top+s+radius>height)continue;
                    for(int y=top-radius;y<=top+radius;++y)
                        for(int x=left-radius;x<=left+radius;++x)
                        {
                            int start=y*width+x;
                            if(before!=null && SlotScore(before,start,width,s,tile,slot==2,11)>=.74)hit.Multiple=true;
                            double score=SlotScore(after,start,width,s,tile,slot==2,icon.BrightStrokes?30:18);
                            if(before!=null && score>=.75 && score<.97)
                                score=Math.Max(score,SlotScore(after,start,width,s,tile,slot==2,icon.BrightStrokes?30:18,before));
                            if(score<.86)continue;
                            if(hit.Score>=.86 && Separate(start,hit.Origin,width,s))hit.Multiple=true;
                            if(score<=hit.Score)continue;
                            hit.Score=score;hit.Origin=start;hit.Size=s;hit.Model=Normalized(tile);
                            hit.Clipped=slot==2;
                        }
                }
            }
            return hit;
        }

        // Relax the old-frame test deliberately: dimming, moving or slightly
        // resizing a glyph already on screen must not turn it into a new pick.
        private static Hit Find(Icon icon, byte[] pixels, int width, int height, int basis, ref int budget, byte[] current = null, Point? grid = null)
        {
            bool old = current != null;
            // The old glyph may have been offset or resized before the HUD
            // reflowed. Check the whole grid plus a one-cell margin for it.
            int pitch=(int)Math.Ceiling(46*basis/1080.0);
            var bounds=grid.HasValue ? new Rectangle(grid.Value.X-pitch,grid.Value.Y-pitch,4*pitch,3*pitch)
                                     : new Rectangle(0,0,width,height);
            int[] points = new int[width * height / 3];
            int n = 0, light = old ? 84 : icon.BrightStrokes ? 144 : 110, stroke = old ? 68 : icon.BrightStrokes ? 112 : 86;
            for (int i = 0; i < width * height; ++i)
                if (pixels[i] >= light && (!grid.HasValue || bounds.Contains(i%width,i/width)))
                {
                    if (n == points.Length) return null;
                    points[n++] = i;
                }
            var hit = new Hit();
            if (n < 5) return hit;
            for (int size = Math.Max(15, basis / (grid.HasValue ? 34 : 55)); size <= basis / 20 && size <= width; ++size)
            {
                byte[] tile = Resize(icon.Ink, size);
                int[] p = Probes(tile, size, width);
                float[] model = Normalized(tile);
                if (p == null || model == null) continue;
                int last = (height - size) * width + width - size;
                for (int i = 0; i < n; ++i)
                {
                    int start = points[i] - p[0];
                    if (start < 0 || start > last || start % width > width - size ||
                        pixels[start + p[1]] < stroke || pixels[start + p[2]] < stroke ||
                        pixels[start + p[3]] < stroke || pixels[start + p[4]] < stroke ||
                        (old ? Math.Min(pixels[start], pixels[start + size - 1]) :
                               Math.Max(pixels[start], pixels[start + size - 1])) > 110) continue;
                    // Reject broad uniformly illuminated regions before the full comparison.
                    if (pixels[points[i]] - Math.Min(pixels[start],pixels[start + size - 1]) < (old ? 26 : 55)) continue;
                    if (!Plausible(pixels,start,width,size,model,old)) continue;
                    if (--budget <= 0) return null;
                    double score = Correlation(pixels, start, width, size, model, old ? 11 : icon.BrightStrokes ? 30 : 18);
                    // A weak patch outside all six cells is often scenery
                    // visible beside the HUD. It must not veto a strong
                    // anchored addition. Keep the full margin for moved
                    // glyphs with a clear match and for custom HUD layouts.
                    if (old && grid.HasValue && score >= .50 && score < .74 &&
                        (Math.Abs(start%width + size/2 - grid.Value.X - pitch) > pitch*1.5 ||
                         Math.Abs(start/width + size/2 - grid.Value.Y - pitch*.5) > pitch)) continue;
                    if (old && score >= .50 && score < .74 &&
                        (--budget <= 0 || Correlation(pixels, start, width, size, model, 11, current) >= .45))
                        return null;
                    if (old && score >= .74)
                    {
                        if(grid.HasValue && Correlation(pixels,start,width,size,model,11,current)<.45)continue;
                        if (score < .86 && StaticPanel(pixels, current, start, width, size, pixels[points[i]])) continue;
                        hit.Score = score; return hit;
                    }
                    if (score >= .86 && hit.Score >= .86 &&
                        Separate(start, hit.Origin, width, size)) hit.Multiple = true;
                    if (score > hit.Score)
                    {
                        hit.Score = score; hit.Origin = start; hit.Size = size; hit.Model = model;
                    }
                }
            }
            return hit;
        }

        // A recent card press supplies the identity. Look for exactly one
        // empty-to-occupied cell, independent of the artwork in the atlas.
        // A tint change, a moved old icon, text in the stats panel or a solid
        // flash must not count as an addition. Only the 8x8 mask survives this scan.
        private const int ConflictingCells=-2;
        private static int AddedCell(byte[] before,byte[] after,Size game,int scale,int width,int height,
                                     int stable,out ulong ink)
        {
            ink=0;
            Point first=FirstSlot(game,scale);
            double unit=game.Height/(1080.0*scale);
            int side=(int)Math.Round(41*unit),border=Math.Max(1,side/20),added=-1;
            for(int slot=0;slot<6;slot++){
                if((stable&(1<<slot))!=0)continue;
                int left=first.X+(int)Math.Round(46*(slot%3)*unit)-side/2;
                int top=first.Y+(int)Math.Round(46*(slot/3)*unit)-side/2;
                if(left<0 || top<0 || left+side>width || top+side>height)return -1;
                int total=0,bright=0,fresh=0,old=0,lost=0,edges=0;
                int minX=side,minY=side,maxX=-1,maxY=-1;
                ulong shape=0;
                for(int y=border;y<side-border;y++){
                    int end=side-border;
                    if(slot==2)end=Math.Min(end,side+side/20-y/4-border);
                    for(int x=border;x<end;x++){
                        int p=(top+y)*width+left+x;
                        int a=before[p],b=after[p];
                        total++;
                        if(a>=82){old++;if(a-b>=38)lost++;}
                        if(b>=95)bright++;
                        if(b>=95 && b-a>=44){
                            fresh++;
                            minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);
                            minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);
                            shape|=1UL<<((y*8/side)*8+x*8/side);
                        }
                        if(x>border && (b>=95)!=(after[p-1]>=95))edges++;
                        if(y>border && (b>=95)!=(after[p-width]>=95))edges++;
                    }
                }
                if(lost*40>total)return ConflictingCells;
                if(fresh*32<total)continue;
                if(added>=0)return ConflictingCells;
                if(old*32>total || bright*5>total*3 ||
                   fresh*10>=(maxX-minX+1)*(maxY-minY+1)*9 ||
                   fresh*4<bright*3 || edges<side*2 || shape==0)return -1;
                added=slot;ink=shape;
            }
            return added;
        }

        internal string MatchNew(Bitmap crop, Size gameSize, string[] candidates, string[] held, byte[] before, string pressed=null)
        {
            int slot;ulong ink;
            return MatchOffer(crop,gameSize,candidates,held,before,pressed,out slot,out ink);
        }

        internal string MatchOffer(Bitmap crop,Size gameSize,string[] candidates,string[] held,byte[] before,
                                   string pressed,out int addedSlot,out ulong addedInk)
        {
            addedSlot=-1;addedInk=0;
            if (crop == null || before == null || gameSize.Height < 600 || gameSize.Height > 8640 ||
                crop.Size != Area(gameSize).Size || candidates == null || candidates.Length < 3 || candidates.Length > 4) return null;
            int scale = (gameSize.Height + 1599) / 1600;
            int width = crop.Width / scale, height = crop.Height / scale, basis = gameSize.Height / scale;
            if (width < 30 || width > 3200) return null;
            int length = width * height;
            if (before.Length != length + 8 || BitConverter.ToInt32(before, length) != gameSize.Width ||
                BitConverter.ToInt32(before, length + 4) != gameSize.Height || !Usable(before, length)) return null;
            var choices = new Dictionary<string, Icon>();
            foreach (string id in candidates)
            {
                Icon icon;
                if (String.IsNullOrEmpty(id) || !icons.TryGetValue(id, out icon)) return null;
                if (choices.ContainsKey(id)) return null;
                choices.Add(id, icon);
            }
            byte[] after = Gray(crop, scale, width, height);
            if (!Usable(after, length)) return null;
            string found = null;
            Hit winner = null;
            Hit indicated = null;
            double runnerUp=0;
            int budget = 16000;
            int stable=StableSlots(before,after,gameSize,scale,width,height);
            foreach(var item in choices)
            {
                Hit hit=FindInSlots(item.Value,after,before,gameSize,scale,width,height,stable);
                if(hit.Score<.86)continue;
                if(hit.Multiple || hit.Model==null)return null;
                if(winner!=null && Separate(hit.Origin,winner.Origin,width,hit.Size))return null;
                if(item.Key==pressed)indicated=hit;
                if(winner==null || hit.Score>winner.Score){
                    if(winner!=null)runnerUp=winner.Score;
                    winner=hit;found=item.Key;
                }else runnerUp=Math.Max(runnerUp,hit.Score);
            }
            // A clear match for a different candidate vetoes the shortcut.
            // Low-confidence, shared and unrecognizable artwork may still
            // confirm a click when the same new HUD cell appears twice.
            if(pressed!=null && choices.ContainsKey(pressed) && (held==null || Array.IndexOf(held,pressed)<0) &&
               (winner==null || found==pressed || (indicated!=null && winner.Score-indicated.Score<=.01))){
                ulong ink;
                int slot=AddedCell(before,after,gameSize,scale,width,height,stable,out ink);
                if(slot==ConflictingCells)return null;
                if(slot>=0){
                    addedSlot=slot;addedInk=ink;
                    return pressed;
                }
            }
            bool anchored=winner!=null && winner.Score>=.97;
            // An inset or antialiased glyph can score below the normal
            // cutoff. Require the unmasked cell to beat both this offer and
            // all similar atlas icons. Never use a press to settle a weak tie.
            if(!anchored && winner!=null && winner.Score>=.93){
                Icon glyph=choices[found];
                double raw=SlotScore(after,winner.Origin,width,winner.Size,Resize(glyph.Ink,winner.Size),
                                     winner.Clipped,glyph.BrightStrokes?30:18);
                if(!glyph.Unique || raw<.93 || raw-runnerUp<.04 ||
                   (pressed!=null && pressed!=found) ||
                   !ClearWinner(glyph,after,winner.Origin,width,winner.Size,raw,true,winner.Clipped))return null;
                anchored=true;
            }
            // Compare at the actual HUD scale. Coarse atlas similarity alone
            // rejects distinct cards whose symbols differ only at the edges.
            // A click may break a tie only inside the same new cell. It can
            // never supply the glyph, beat a clear winner or waive verification.
            if(anchored && winner.Score-runnerUp<.015){
                if(indicated==null || indicated.Score<.97 || winner.Score-indicated.Score>.01)return null;
                winner=indicated;found=pressed;
            }
            if(!anchored)
            {
                winner=null;found=null;
                // Small glyphs generate more near matches on busy HUDs. Keep this
                // bounded, and run only after an offer closes.
                // Estimate the opacity of bright strokes over the previous HUD.
                // A stationary background behind a translucent icon then cancels out.
                byte[] delta = new byte[length];
                bool changed = false;
                for (int i = 0; i < length; ++i)
                {
                    if (after[i] <= before[i]) continue;
                    delta[i] = (byte)((after[i] - before[i]) * 255 / (255 - before[i]));
                    changed = true;
                }
                if (!changed) return null;
                foreach (var item in choices)
                {
                    Hit hit = Find(item.Value, after, width, height, basis, ref budget);
                    if (hit == null || hit.Multiple) return null;
                    Hit added = Find(item.Value, delta, width, height, basis, ref budget);
                    if (added == null || added.Multiple) return null;
                    if (hit.Score >= .86 && added.Score >= .86 &&
                        Separate(hit.Origin, added.Origin, width, added.Size)) return null;
                    if (added.Score > hit.Score) hit = added;
                    if (hit.Score < .86) continue;
                    if (winner != null || hit.Score < .945) return null;
                    winner = hit;
                    found = item.Key;
                }
            }
            if (winner == null) return null;
            Icon selected = choices[found];
            // Two unselected cards may share a glyph. Only the selected one must stand apart.
            if(!anchored)foreach (Icon other in choices.Values)
                if (other != selected && Dot(other.Feature, selected.Feature) >= .80) return null;
            foreach (string id in held ?? new string[0])
            {
                Icon prior;
                if (String.IsNullOrEmpty(id) || !icons.TryGetValue(id, out prior)) return null;
                double similarity=Dot(selected.Feature,prior.Feature);
                if(similarity<.80)continue;
                // A lookalike must itself be accounted for in an unchanged
                // cell. Identical glyphs still cannot disambiguate the pick.
                if(!anchored || stable==0 || id==found ||
                   FindInSlots(prior,after,null,gameSize,scale,width,height,~stable).Score<.95)return null;
            }
            Point? grid=anchored ? (Point?)FirstSlot(gameSize,scale) : null;
            Hit previous = Find(selected, before, width, height, basis, ref budget, after,grid);
            if (previous == null || previous.Score >= .74) return null;
            // Require new, bright strokes over a previously quiet patch. This
            // also vetoes a darkened version of the same icon at the same spot.
            if (Correlation(before, winner.Origin, width, winner.Size, winner.Model, 4) > .45) return null;
            int strokes = 0, fresh = 0;
            for (int y = 0; y < winner.Size; ++y)
                for (int x = 0; x < winner.Size; ++x)
                {
                    int pos = winner.Origin + y * width + x;
                    if (after[pos] < (selected.BrightStrokes ? 148 : 108) || winner.Model[y * winner.Size + x] <= 0) continue;
                    ++strokes;
                    if (before[pos] < 105 && after[pos] - before[pos] >= 70) ++fresh;
                }
            return strokes >= 8 && fresh * 5 >= strokes * 4 ? found : null;
        }

        // HUD slots are anchored to the bottom center, independently of the
        // offer. Cache just the atlas templates for the current HUD scale.
        private sealed class SlotTemplate
        {
            internal string Id;
            internal int Side;
            internal bool Bright;
            internal byte[] Tile;
            internal int[] Points;
            internal float[] Model;
        }
        private List<SlotTemplate> slotTemplates;
        private int slotSide, slotStride;

        private void PrepareSlots(int side, int width)
        {
            if (slotTemplates != null && slotSide == side && slotStride == width) return;
            var templates = new List<SlotTemplate>();
            foreach (var pair in icons)
            {
                Icon icon = pair.Value;
                if (!icon.Unique && icon.Similar.Exists(other => Dot(icon.Feature,other.Feature)>=.99)) continue;
                for (int s = SmallestSlot(side); s <= side + 1; ++s)
                {
                    byte[] tile = Resize(icon.Ink, s);
                    int[] points = Probes(tile, s, width);
                    float[] model = Normalized(tile);
                    if (points != null && model != null)
                        templates.Add(new SlotTemplate { Id = pair.Key, Side = s, Points = points, Model = model, Tile = tile, Bright = icon.BrightStrokes });
                }
            }
            slotSide = side;
            slotStride = width;
            slotTemplates = templates;
        }

        private string ReadSlot(byte[] image, int width, int cx, int cy, int radius, bool clipped=false)
        {
            SlotTemplate best = null;
            int origin = 0;
            double score = .97;
            foreach (SlotTemplate template in slotTemplates)
            {
                int s = template.Side;
                int[] p = template.Points;
                int light=template.Bright ? 144 : 110, stroke=template.Bright ? 112 : 86;
                int minimum=template.Bright ? 30 : 18;
                for (int y = cy - s / 2 - radius; y <= cy - s / 2 + radius; ++y)
                    for (int x = cx - s / 2 - radius; x <= cx - s / 2 + radius; ++x)
                    {
                        int start = y * width + x;
                        if (image[start] > 110 || image[start + s - 1] > 110 ||
                            image[start + p[0]] < light || image[start + p[1]] < stroke ||
                            image[start + p[2]] < stroke || image[start + p[3]] < stroke ||
                            image[start + p[4]] < stroke) continue;
                        if (!Plausible(image, start, width, s, template.Model, false)) continue;
                        double value = clipped ? SlotScore(image,start,width,s,template.Tile,true,minimum)
                                               : Correlation(image, start, width, s, template.Model,minimum);
                        if (value <= score) continue;
                        best = template;
                        origin = start;
                        score = value;
                    }
            }
            if (best == null || !ClearWinner(icons[best.Id], image, origin, width, best.Side, score,true,clipped)) return null;
            return best.Id;
        }

        // Read only the six held-augment cells, in row-major order. Preserve
        // holes so the next observation has to agree at the very same slot.
        internal string[] ReadSlots(Bitmap crop, Size gameSize)
        {
            var result = new string[6];
            int h = gameSize.Height;
            if (crop == null || h < 600 || h > 8640 || gameSize.Width < 720 ||
                crop.Size != Area(gameSize).Size) return result;
            int scale = (h + 2159) / 2160;
            double unit = h / 1080.0;
            int side = (int)Math.Round(41 * unit / scale);
            int radius = Math.Max(1, (int)Math.Round(2 * unit / scale));
            int pad = (side + 2) / 2 + radius + 1;
            Point first=FirstSlot(gameSize,1);
            int width = 2 * pad + (int)Math.Ceiling(92 * unit / scale);
            int height = 2 * pad + (int)Math.Ceiling(46 * unit / scale);
            var box = new Rectangle(first.X - pad * scale, first.Y - pad * scale, width * scale, height * scale);
            if (!new Rectangle(Point.Empty, crop.Size).Contains(box)) return result;
            byte[] image;
            using (var block = crop.Clone(box, PixelFormat.Format32bppArgb))
                image = Gray(block, scale, width, height);
            PrepareSlots(side, width);
            for (int i = 0; i < result.Length; ++i)
            {
                int x = pad + (int)Math.Round((i % 3) * 46 * unit / scale);
                int y = pad + (int)Math.Round((i / 3) * 46 * unit / scale);
                result[i] = ReadSlot(image, width, x, y, radius);
                if(i==2 && result[i]==null)result[i]=ReadSlot(image,width,x,y,radius,true);
            }
            // A repeated ID cannot establish which cell is trustworthy.
            for (int i = 0; i < result.Length; ++i)
            {
                string id = result[i];
                if (id == null) continue;
                for (int j = i + 1; j < result.Length; ++j)
                    if (result[j] == id) result[i] = result[j] = null;
            }
            return result;
        }

        // The caller has independently identified the full tooltip title.
        // Only test that one shape, and only directly under the pointer. This
        // is not a general fallback for MatchPending: shared glyphs alone
        // must never resolve an offer.
        internal bool SupportsTitle(Bitmap crop, Size gameSize, Point cursor, string id)
        {
            Icon icon;
            if (crop == null || id == null || !icons.TryGetValue(id, out icon) ||
                !new Rectangle(Point.Empty, crop.Size).Contains(cursor) ||
                gameSize.Height < 600 || gameSize.Height > 8640) return false;
            int scale = (gameSize.Height + 1199) / 1200;
            int radius = gameSize.Height / 20 + 2;
            var box = Rectangle.Intersect(new Rectangle(Point.Empty, crop.Size),
                new Rectangle(cursor.X - radius, cursor.Y - radius, 2 * radius + 1, 2 * radius + 1));
            int width = box.Width / scale, height = box.Height / scale;
            byte[] gray;
            using (var vicinity = crop.Clone(box, PixelFormat.Format32bppArgb))
                gray = Gray(vicinity, scale, width, height);
            int budget = 2000;
            Hit hit = Find(icon, gray, width, height, gameSize.Height / scale, ref budget);
            if (hit == null || hit.Multiple || hit.Score < .88) return false;
            var glyph = new Rectangle(box.X + hit.Origin % width * scale, box.Y + hit.Origin / width * scale,
                                      hit.Size * scale, hit.Size * scale);
            return glyph.Contains(cursor);
        }

        // The centered in-game popup repeats the selected slot's glyph next
        // to its full title. It is larger than the icon underneath the pointer.
        internal bool SupportsHeader(Bitmap tile, int unit, string id)
        {
            Icon icon;
            if (tile == null || id == null || !icons.TryGetValue(id, out icon))
                return false;
            int scale = (unit + 1199) / 1200;
            int w = tile.Width / scale, h = tile.Height / scale;
            int budget = 2000;
            Hit hit = Find(icon, Gray(tile, scale, w, h), w, h, unit * 135 / (100 * scale), ref budget);
            if (hit == null || hit.Multiple || hit.Score < .88 || hit.Size < unit * .042 / scale) return false;
            return Math.Abs(hit.Origin % w + hit.Size / 2 - w / 2) <= w / 8 &&
                   Math.Abs(hit.Origin / w + hit.Size / 2 - h / 2) <= h / 8;
        }

        // Delayed verification has no before-image. Require an unambiguous
        // glyph across the full atlas as well as a single match in this offer.
        internal string MatchPending(Bitmap crop, Size gameSize, string[] candidates, string[] held)
        {
            if (crop == null || gameSize.Height < 600 || gameSize.Height > 8640 ||
                crop.Size != Area(gameSize).Size || candidates == null ||
                candidates.Length == 0 || candidates.Length > 4) return null;
            var choices = new Dictionary<string, Icon>();
            bool possible = false;
            foreach (string id in candidates)
            {
                Icon icon;
                if (String.IsNullOrEmpty(id) || !icons.TryGetValue(id, out icon) ||
                    choices.ContainsKey(id)) return null;
                choices.Add(id, icon);
                possible |= icon.Unique;
            }
            if (!possible) return null;
            var known = new List<Icon>();
            foreach (string id in held ?? new string[0])
            {
                Icon owned;
                if (String.IsNullOrEmpty(id) || !icons.TryGetValue(id, out owned) || choices.ContainsKey(id)) return null;
                known.Add(owned);
            }
            int scale = (gameSize.Height + 1199) / 1200;
            int width = crop.Width / scale, height = crop.Height / scale, basis = gameSize.Height / scale;
            if (width < 30 || width > 3200) return null;
            byte[] image = Gray(crop, scale, width, height);
            if (!Usable(image, image.Length)) return null;
            int budget = 9000;
            string found = null;
            foreach (var item in choices)
            {
                Hit hit = Find(item.Value, image, width, height, basis, ref budget);
                if (hit == null || hit.Multiple) return null;
                if (hit.Score < .86) continue;
                if (found != null || hit.Score < .95 ||
                    !ClearWinner(item.Value, image, hit.Origin, width, hit.Size, hit.Score)) return null;
                foreach (Icon owned in known)
                    if (Dot(item.Value.Feature, owned.Feature) >= .80) return null;
                foreach (var other in choices)
                    if (other.Key != item.Key && Dot(item.Value.Feature, other.Value.Feature) >= .80) return null;
                found = item.Key;
            }
            return found;
        }

        internal string Match(Bitmap crop, Size gameSize, string[] candidates)
        {
            if (crop == null || gameSize.Height < 600 || gameSize.Height > 8640 ||
                crop.Size != Area(gameSize).Size || candidates == null || candidates.Length < 1 || candidates.Length > 4) return null;
            var choices = new Dictionary<string, Icon>();
            bool anyUnique = false;
            foreach (string id in candidates)
            {
                if (String.IsNullOrEmpty(id)) continue;
                Icon icon;
                if (!icons.TryGetValue(id, out icon) || choices.ContainsKey(id)) return null;
                choices.Add(id, icon);
                anyUnique |= icon.Unique;
            }
            if (!anyUnique) return null;
            int scale = Math.Max(1, (gameSize.Height + 1199) / 1200);
            int width = crop.Width / scale, height = crop.Height / scale, basis = gameSize.Height / scale;
            if (width < 30 || width > 3200) return null;
            byte[] img = Gray(crop, scale, width, height);
            int[] bright = new int[img.Length / 6];
            int n = 0;
            for (int i = 0; i < img.Length; ++i)
                if (img[i] > 151)
                {
                    if (n == bright.Length) return null;
                    bright[n++] = i;
                }
            if (n < 6) return null;
            int budget = 9000;
            string found = null;
            foreach (var item in choices)
            {
                int bestSize = 0, bestOffset = 0;
                double best = 0;
                for (int size = Math.Max(15, basis / 55); size <= basis / 20 && size <= width; ++size)
                {
                    byte[] tile = Resize(item.Value.Ink, size);
                    int[] p = Probes(tile, size, width);
                    float[] model = Normalized(tile);
                    if (p == null || model == null) continue;
                    int last = (height - size) * width + width - size;
                    for (int i = 0; i < n; ++i)
                    {
                        int origin = bright[i] - p[0];
                        if (origin < 0 || origin > last || img[origin] > 110 ||
                            img[origin + p[1]] < 117 || img[origin + p[2]] < 117 ||
                            img[origin + p[3]] < 117 || img[origin + p[4]] < 117 ||
                            img[origin + size - 1] > 110 || origin % width > width - size) continue;
                        if (!Plausible(img,origin,width,size,model,false)) continue;
                        if (--budget == 0) return null;
                        double score = Correlation(img, origin, width, size, model);
                        if (score > best) { best = score; bestOffset = origin; bestSize = size; }
                    }
                }
                if (best < .94) continue;
                if (found != null || !ClearWinner(item.Value, img, bestOffset, width, bestSize, best)) return null;
                found = item.Key;
            }
            return found;
        }
    }
}
