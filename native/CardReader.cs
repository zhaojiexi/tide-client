using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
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
        // Pentakill's Q/W/E/R choices have a shared icon and their own stats.
        // Their names must be available even with an older ordinary augment list.
        private static readonly string[] PentakillIds = {"3170","3171","3172","3173"};
        private static readonly string[] PentakillNames = {"重型","力量","鞭挞","厄运"};
        internal static bool IsPentakillId(string id) { return Array.IndexOf(PentakillIds,id)>=0; }
        internal static bool IsPentakill(string[] offer) { return offer!=null && offer.Any(IsPentakillId); }
        internal static string PentakillLabel(string id)
        {
            int key=Array.IndexOf(PentakillIds,id);
            return key<0 ? "技能强化" : "QWER"[key]+" "+PentakillNames[key];
        }
        private readonly Dictionary<string, string> titles = new Dictionary<string, string>();
        private readonly Dictionary<string,string> dashReadings = new Dictionary<string,string>();
        private readonly Dictionary<string,HashSet<string>> longerHeadings = new Dictionary<string,HashSet<string>>();
        private readonly Dictionary<string,string> markedTitles=new Dictionary<string,string>();
        private readonly Dictionary<string,string> punctuationRivals=new Dictionary<string,string>();
        private readonly OcrEngine engine;
        private readonly Func<byte[],int,int,string[]> readText;
        private readonly TitleTemplates templates;
        private ulong[] fingerprints;
        private Size lastSize;
        private bool lastDetected, canCheckIcons, retried;
        private string[] previous;
        // Approximate text and second-pass text both require a unique icon.
        private int tentativeSlots,templateSlots;
        private int exactBatchSlots;
        private byte[] pendingSheet;
        private OfferIconReader icons;
        private string[] checkedTitles, checkedSlots;
        private int checkedTentative,checkedTemplates;
        private Size checkedSize;
        internal bool NeedsIconCheck { get; private set; }
        private static readonly string[] None = new string[0];
        internal string Status { get; private set; }

        internal CardReader(Dictionary<string, string> names, Func<byte[],int,int,string[]> ocr=null)
        {
            foreach (var pair in names)
            {
                if (IsPentakillId(pair.Key)) continue;
                string key = Clean(pair.Value);
                if (key.Length != 0) titles[key] = titles.ContainsKey(key) ? "" : pair.Key;
                // Windows sometimes reads a printed dash as the character 一.
                // Only accept it at a separator present in a catalog heading.
                if(key.Length!=0 && pair.Value.IndexOfAny(Dashes)>=0){
                    string variant=Clean(new string(pair.Value.Select(c=>Array.IndexOf(Dashes,c)>=0?'一':c).ToArray()));
                    string other;
                    dashReadings[variant]=dashReadings.TryGetValue(variant,out other) && other!=key ? "" : key;
                }
            }
            foreach(var title in titles){
                if(title.Value=="")continue;
                // OCR can drop a prefix and still return a real, shorter name
                // (e.g. 灵魂虹吸 -> 虹吸). Punctuation pairs have their own check.
                var longer=titles.Where(t=>t.Value!="" && t.Key.Length>title.Key.Length+1 &&
                    t.Key.Contains(title.Key)).Select(t=>t.Value).ToArray();
                if(longer.Length>0)longerHeadings[title.Value]=new HashSet<string>(longer);
                string marked;
                if(!titles.TryGetValue(title.Key+"!",out marked) || marked=="")continue;
                markedTitles[title.Value]=marked;
                punctuationRivals[title.Value]=marked;
                punctuationRivals[marked]=title.Value;
            }
            for(int i=0;i<PentakillIds.Length;i++)titles[PentakillNames[i]]=PentakillIds[i];
            if (ocr != null) { readText=ocr; return; }
            templates=new TitleTemplates(names.Where(p=>!IsPentakillId(p.Key)).ToDictionary(p=>p.Key,p=>p.Value));
            try { engine = OcrEngine.TryCreateFromLanguage(new Language("zh-CN")); }
            catch (Exception) { Status = "无法启动 Windows 中文文字识别"; return; }
            if (engine != null) readText=ReadText;
            Status = engine == null ? "请安装 Windows 简体中文 OCR 语言包" : "等待选牌";
        }

        internal static Rectangle Band(Size client)
        {
            int width = Math.Min(client.Width, (int)Math.Ceiling(client.Height * 1.32));
            return new Rectangle((client.Width - width) / 2, (int)(client.Height * .353),
                                 width, (int)Math.Ceiling(client.Height * .114));
        }

        internal static Point[] Anchors(Size client, int count)
        {
            Point[] row = new Point[count];
            for (int i = 0; i < count; ++i)
                row[i] = new Point((int)Math.Round(client.Width * .5 + (i - (count - 1) * .5) * client.Height * .342),
                                   (int)(client.Height * .30));
            return row;
        }

        // The long bright sides distinguish three cards from four even when
        // short names, tags or animations confuse the title margins.
        private static bool HasEdge(BitmapData data,int cx,int direction,int h)
        {
            int step=Math.Max(1,h/650);
            for(int dx=(int)(h*.128);dx<=h*.154;dx+=step){
                int x=cx+direction*dx;
                if(x<0 || x>=data.Width)continue;
                int bright=0;
                for(int i=1;i<=9;i++)
                    if(Marshal.ReadByte(data.Scan0,(data.Height*i/10)*data.Stride+x*4+1)>155)bright++;
                if(bright>=8)return true;
            }
            return false;
        }

        private static bool Framed(BitmapData data, Size client,int count)
        {
            int left=Band(client).Left, missing=0;
            foreach(var anchor in Anchors(client,count)){
                int x=anchor.X-left;
                if(HasEdge(data,x,-1,client.Height) && HasEdge(data,x,1,client.Height))continue;
                if(++missing>1)return false;
            }
            return true;
        }

        // Find a common line of title-sized strokes. Category tags beneath a
        // title are smaller, and do not occupy all the same columns as the name.
        private static int TitleCenter(BitmapData data, Size client, int count)
        {
            int h=client.Height, middle=data.Height/2, left=Band(client).Left;
            int radius=(int)(h*.052), step=Math.Max(1,h/480), reach=(int)(h*.039);
            int start=0, best=0, center=middle;
            var anchors=Anchors(client,count);
            for(int y=middle-reach;y<=middle+reach;y++){
                int active=0;
                foreach(var anchor in anchors){
                    int x0=anchor.X-left-radius, x1=x0+radius*2;
                    if(x0<0 || x1>=data.Width)continue;
                    int ink=0, total=0;
                    for(int x=x0;x<=x1;x+=step){
                        if(Marshal.ReadByte(data.Scan0,y*data.Stride+x*4+1)>154)ink++;
                        total++;
                    }
                    if(ink*20>=total && ink*5<total*4)active++;
                }
                if(active>=count-1){
                    if(start==0)start=y;
                    continue;
                }
                if(start==0)continue;
                int length=y-start, mid=(start+y)/2;
                if(length>best && length>=h*.011 && length<=h*.029 && Math.Abs(mid-middle)<=h*.026){
                    center=mid;best=length;
                }
                start=0;
            }
            return Math.Abs(center-middle)<=h*.003 ? middle : center;
        }

        // Reject ordinary scenes using sparse samples of the central glyphs and
        // the dark area above and below them. Do not call the OCR engine here.
        private static int Score(BitmapData data, Size client, int count, int cy)
        {
            int score = 0, h = client.Height, step = Math.Max(1, h / 360);
            int rx = (int)(h * .052), ry = (int)(h * .019);
            int left = Band(client).Left;
            foreach (Point point in Anchors(client, count))
            {
                int cx = point.X - left;
                if (cx - rx < 0 || cx + rx >= data.Width) return -1;
                int bright = 0, dark = 0, total = 0, margin = 0, above = 0, below = 0, gap = 0;
                for (int x = -rx; x <= rx; x += step)
                {
                    int side = (int)(h * .025);
                    if (Marshal.ReadByte(data.Scan0, (cy - side) * data.Stride + (cx + x) * 4 + 1) < 120) ++above;
                    if (Marshal.ReadByte(data.Scan0, (cy + side) * data.Stride + (cx + x) * 4 + 1) < 120) ++below;
                    if (Marshal.ReadByte(data.Scan0, (cy + (int)(h*.015)) * data.Stride + (cx + x) * 4 + 1) < 120) ++gap;
                    margin += 2;
                }
                // The bright type tags can occupy the lower margin. In that
                // case require a dark separator immediately below the title.
                if ((above + Math.Max(below,gap)) * 5 < margin * 4) continue;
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

        // A reroll can change any subset of the cards. Fingerprint the ink in
        // each title independently, excluding the animated gaps between cards.
        private static ulong[] Signatures(BitmapData data, Size client, int count)
        {
            int step = Math.Max(1, client.Height / 500), left = Band(client).Left;
            int rx = (int)(client.Height * .135), ry = (int)(client.Height * .022);
            var marks = new ulong[count];
            var centers = Anchors(client, count);
            for (int i=0; i<count; i++)
            {
                ulong hash = 14695981039346656037UL;
                int strokes = 0;
                int start = Math.Max(0, centers[i].X - left - rx);
                int end = Math.Min(data.Width, centers[i].X - left + rx);
                for (int y = -ry; y <= ry; y += step)
                {
                    int offset = (data.Height / 2 + y) * data.Stride;
                    for (int x = start; x < end; x += step)
                    {
                        uint ink = Marshal.ReadByte(data.Scan0, offset + x * 4 + 1) > 145 ? 1u : 0u;
                        hash = unchecked((hash ^ ink) * 1099511628211UL);
                        strokes += (int)ink;
                    }
                }
                if(strokes>=12)marks[i]=hash;
            }
            return marks;
        }

        // Only reuse a label already confirmed by the overlay, in the same
        // slot of the immediately preceding frame. Never fill a changed title.
        private string[] Unchanged(ulong[] marks, Size client, string[] confirmed)
        {
            if(confirmed==null || confirmed.Length!=marks.Length || lastSize!=client || IsPentakill(confirmed) ||
               previous==null || previous.Length!=marks.Length)return null;
            string[] kept=null;
            for(int i=0;i<marks.Length;i++){
                if(marks[i]==0 || marks[i]!=fingerprints[i] || String.IsNullOrEmpty(confirmed[i]) ||
                   confirmed[i]!=previous[i])continue;
                if(kept==null)kept=Enumerable.Repeat("",marks.Length).ToArray();
                kept[i]=confirmed[i];
            }
            return kept;
        }

        // Normalize to black-on-white and stack the titles in a single OCR job.
        // Ignore bright vertical strokes spanning the whole strip (card borders).
        private static byte[] Stack(BitmapData data, Size client, int count, int cy)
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
                        double sourceY = cy + (y - TileHeight / 2) * client.Height / 1600.0;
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
                // Do not append the line of type tags to the recognized title.
                for(int y=TileHeight/2+19;y<TileHeight-14;y++){
                    int pos=(slot*TileHeight+y)*TileWidth, ink=0;
                    for(int x=12;x<TileWidth-12;x++)if(sheet[pos+x]<128)ink++;
                    if(ink>5)continue;
                    for(int i=pos;i<(slot+1)*TileHeight*TileWidth;i++)sheet[i]=255;
                    break;
                }
            }
            return sheet;
        }

        // Called on the same worker as Read. Never invalidate an in-flight OCR job.
        internal void ForgetOffer()
        {
            pendingSheet=null;
            previous=checkedTitles=checkedSlots=null;
            fingerprints=null; NeedsIconCheck=false; retried=false;
        }

        internal static Rectangle IconBand(Size client)
        {
            int width=Math.Min(client.Width,(int)Math.Ceiling(client.Height*1.18));
            int top=(int)(client.Height*.20);
            return new Rectangle((client.Width-width)/2,top,width,(int)(client.Height*.378)-top);
        }

        private string[] ReuseIcons(Size client)
        {
            if(previous.Length==0){checkedTitles=checkedSlots=null;return None;}
            if(IsPentakill(previous))return (string[])previous.Clone();
            if(canCheckIcons && checkedTitles!=null && checkedSize==client && checkedTentative==tentativeSlots
               && checkedTemplates==templateSlots
               && Same(checkedTitles,previous))
                return (string[])checkedSlots.Clone();
            NeedsIconCheck=canCheckIcons;
            // Never expose a retry if the atlas or the icon capture is missing.
            var exact=(string[])previous.Clone();
            for(int i=0;i<exact.Length;i++)if((tentativeSlots&(1<<i))!=0)exact[i]="";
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
            var sheet=pendingSheet;
            pendingSheet=null;
            var elapsed=Stopwatch.StartNew();
            checkedSlots=icons.Verify(strip,client,previous,tentativeSlots,punctuationRivals,templateSlots,slot=>{
                // Never rescue a retained badge, a correction or a punctuation
                // rival this way. Read the same frame, not a later reroll.
                if(sheet==null || (exactBatchSlots&(1<<slot))==0 || punctuationRivals.ContainsKey(previous[slot]))return false;
                var tile=ZoomTitle(sheet,slot,1.5);
                int remaining=300-(int)elapsed.ElapsedMilliseconds;
                if(tile==null || remaining<=0)return false;
                try{
                    string key=ReadKey(readText(tile,1,remaining)[0]),id;
                    return key.Length>=3 && titles.TryGetValue(key,out id) && id==previous[slot];
                }catch(Exception){return false;}
            });
            checkedTemplates=templateSlots;
            checkedSize=client; checkedTitles=(string[])previous.Clone(); checkedTentative=tentativeSlots;
            NeedsIconCheck=false;
            return (string[])checkedSlots.Clone();
        }

        internal string[] Read(Bitmap band, Size client, bool iconsCurrent=true, string[] confirmed=null,
                               bool rescan=false, bool alternateLayout=false, Action beforeOcr=null)
        {
            pendingSheet=null;
            NeedsIconCheck=false;
            if (readText == null) return None;
            if (canCheckIcons != iconsCurrent) { ForgetOffer(); canCheckIcons=iconsCurrent; }
            if (band == null || client.Height < 480 || band.Size != Band(client).Size)
            {
                Status = "选牌识别区域不可用";
                ForgetOffer();
                return None;
            }
            byte[] sheet;
            bool detected, isolated=false, alternateZoom=false, partialRetry=false;
            int count;
            ulong[] marks;
            string[] kept;
            BitmapData data = band.LockBits(new Rectangle(Point.Empty, band.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int cy3=TitleCenter(data,client,3), cy4=TitleCenter(data,client,4);
                int three = Score(data, client, 3, cy3), four = Score(data, client, 4, cy4);
                detected = three >= 2 || four >= 3;
                count = four >= 3 && four > three ? 4 : 3;
                bool frame3=Framed(data,client,3), frame4=Framed(data,client,4);
                if(frame3!=frame4){
                    count=frame3?3:4;
                    detected=true;
                }
                // When the borders are inconclusive, give the other layout
                // two frames on a manual retry. Require two exact names.
                if(rescan && frame3==frame4 && (!detected || alternateLayout)){
                    if(!detected)count=four>three?4:3;
                    if(alternateLayout)count=7-count;
                    if(confirmed!=null && (confirmed.Length==3 || confirmed.Length==4))count=confirmed.Length;
                    detected=isolated=true;
                }
                if(!detected) count = confirmed==null ? 0 : confirmed.Length;
                marks = count==3 || count==4 ? Signatures(data,client,count) : null;
                // The margins can finish animating after the ink is stable.
                if (marks!=null && previous!=null && lastSize==client && lastDetected==detected &&
                    fingerprints.SequenceEqual(marks)){
                    var cached=ReuseIcons(client);
                    // A stable partial offer would otherwise stay incomplete
                    // until a reroll. Retry missing text once, after the
                    // overlay confirms the other slots. Respect icon vetoes.
                    int hits=cached.Count(id=>!String.IsNullOrEmpty(id));
                    partialRetry=hits>=2 && hits<count && !retried && checkedSlots!=null &&
                        !IsPentakill(cached) && confirmed!=null && confirmed.Length==count &&
                        Enumerable.Range(0,count).All(i=>String.IsNullOrEmpty(cached[i])
                            ? String.IsNullOrEmpty(confirmed[i]) && String.IsNullOrEmpty(previous[i])
                            : confirmed[i]==cached[i]);
                    if(!detected || (hits>=2 && !partialRetry) || (!rescan && retried))
                        return cached;
                    isolated=true;
                    alternateZoom=retried;
                    NeedsIconCheck=false;
                    checkedTitles=checkedSlots=null;
                }
                kept = marks==null ? null : Unchanged(marks,client,confirmed);
                // While the other cards animate, a single unchanged title may
                // remain. It can sustain its own badge, never start a new offer.
                if(!detected && kept==null){
                    ForgetOffer();
                    Status = "等待选牌";
                    return None;
                }
                sheet = detected ? Stack(data, client, count, count==4 ? cy4 : cy3) : null;
            }
            finally { band.UnlockBits(data); }

            // The offer can disappear while Windows OCR runs. Collect any
            // dependent regions now, only on a new/changed title strip.
            if(detected && beforeOcr!=null)beforeOcr();
            previous = null;
            try
            {
                exactBatchSlots=tentativeSlots=templateSlots=0;
                retried=isolated;
                string[] found = sheet==null ? kept : isolated ? ReadSeparately(sheet,count,alternateZoom?1.25:1.5,kept) :
                    Recognize(sheet, count, kept, client.Height);
                if(partialRetry)
                    for(int i=0;i<found.Length;i++)
                        if((kept==null || String.IsNullOrEmpty(kept[i])) && !String.IsNullOrEmpty(found[i]))
                            tentativeSlots|=1<<i;
                if(IsPentakill(found))found=CheckPentakill(found,sheet);
                else if(engine!=null && detected && found.Length==count &&
                        (tentativeSlots!=0 || found.Any(String.IsNullOrEmpty)))
                    RecoverTitles(band,client,found);
                if(detected && canCheckIcons && templates!=null && !IsPentakill(found) &&
                   (found.Length==0 || tentativeSlots!=0 || found.Any(id=>String.IsNullOrEmpty(id) || longerHeadings.ContainsKey(id)))){
                    if(found.Length==0)found=new string[count];
                    MatchTitles(band,client,found);
                }
                if(sheet!=null && tentativeSlots!=0){
                    for(int slot=0;slot<found.Length;slot++){
                        string marked;
                        if((tentativeSlots&(1<<slot))!=0 && !String.IsNullOrEmpty(found[slot]) &&
                           markedTitles.TryGetValue(found[slot],out marked) && EndsInExclamation(sheet,slot))
                            found[slot]=found.Contains(marked) ? "" : marked;
                    }
                }
                int matched = 0;
                foreach (string id in found) if (!String.IsNullOrEmpty(id)) ++matched;
                bool valid = matched >= 2 || (matched==1 && kept!=null && found.SequenceEqual(kept));
                Status = valid ? "识别到 " + matched + " 张候选牌" : "等待清晰的选牌标题";
                previous = valid ? found : None;
                fingerprints = marks;
                lastSize = client;
                lastDetected = detected;
                var result=ReuseIcons(client);
                if(NeedsIconCheck && exactBatchSlots!=0)pendingSheet=sheet;
                return result;
            }
            catch (Exception)
            {
                ForgetOffer();
                Status = "Windows 中文文字识别暂时不可用";
                return None;
            }
        }

        // A short, lost or garbled line may still have a distinctive full
        // shape. Require the icon on the same card before showing a match.
        // Only expand an exact name when the whole longer heading is visible.
        private void MatchTitles(Bitmap band,Size client,string[] ids)
        {
            int h=client.Height,left=Band(client).Left;
            int rx=(int)(h*.112),ry=(int)(h*.018);
            Point[] centers=Anchors(client,ids.Length);
            var seen=new HashSet<string>(ids);
            for(int i=0;i<ids.Length;i++){
                int bit=1<<i;
                HashSet<string> longer=null;
                if(!String.IsNullOrEmpty(ids[i]) && (tentativeSlots&bit)==0 &&
                   !longerHeadings.TryGetValue(ids[i],out longer))continue;
                var region=new Rectangle(centers[i].X-left-rx,band.Height/2-ry,2*rx,2*ry);
                string id=templates.Match(band,region,(float)(h*20/1080.0),(float)(h*21/1080.0),(float)(h*26/1080.0));
                if(id==null || (longer!=null && !longer.Contains(id)) || (id!=ids[i] && !seen.Add(id)))continue;
                ids[i]=id;
                exactBatchSlots&=~bit;
                tentativeSlots|=bit;
                templateSlots|=bit;
            }
        }

        // OCR can reduce the final ! to a comma or omit it. In the normalized
        // title, require a narrow isolated stem, a gap and a separate dot.
        // This reading stays tentative until its own icon also matches.
        private static bool EndsInExclamation(byte[] sheet,int slot)
        {
            int offset=slot*TileWidth*TileHeight;
            int right=-1,left=-1;
            bool[] rows=new bool[TileHeight];
            for(int x=TileWidth-14;x>TileWidth/2;x--){
                bool ink=false;
                for(int y=TileHeight/2-20;y<=TileHeight/2+20;y++){
                    if(sheet[offset+y*TileWidth+x]>=140)continue;
                    ink=true;rows[y]=true;
                }
                if(!ink){
                    if(right>=0 && left-x>=4)break;
                    continue;
                }
                if(right<0)right=x;
                left=x;
                if(right-left>=9)return false;
            }
            if(left<0 || right==left)return false;
            int start=Array.IndexOf(rows,true);
            int gap=Array.IndexOf(rows,false,start);
            if(gap-start<8 || gap-start>25)return false;
            int dot=Array.IndexOf(rows,true,gap);
            if(dot<gap+1 || dot>gap+9 || dot<TileHeight/2)return false;
            int end=Array.IndexOf(rows,false,dot);
            return end-dot<=8 && Array.IndexOf(rows,true,end)<0;
        }

        // Three panels may omit one of the four abilities. Any confirmed
        // choice must be in its native order and fit the remaining positions.
        // Never turn a mixed list or a single short OCR hit into a map offer.
        private string[] CheckPentakill(string[] ids, byte[] sheet)
        {
            if(sheet==null || ids.Any(id=>!String.IsNullOrEmpty(id) && !IsPentakillId(id)))return None;
            int count=ids.Length;
            var ink=new bool[count];
            for(int i=0;i<count;i++){
                int strokes=0;
                for(int y=TileHeight/2-24;y<TileHeight/2+24;y++)
                    for(int x=TileWidth/2-48;x<TileWidth/2+48;x++)
                        if(sheet[(i*TileHeight+y)*TileWidth+x]<128)++strokes;
                ink[i]=strokes>=24;
                if(!ink[i] || ids[i]==null)ids[i]="";
            }
            // At 720p these short titles are only ~14 pixels high. A single
            // narrow and broad threshold pass separates fused or faint strokes.
            // Do not accept approximate spellings or use the shared glyph.
            var elapsed=Stopwatch.StartNew();
            foreach(int threshold in new[]{100,224}){
                if(!Enumerable.Range(0,count).Any(i=>ink[i] && ids[i]==""))break;
                var retry=new byte[sheet.Length];
                for(int i=0;i<count;i++){
                    byte[] tile=ZoomTitle(sheet,i,1.5);
                    for(int j=0;j<TileWidth*TileHeight;j++)
                        retry[i*TileWidth*TileHeight+j]=(byte)(tile!=null && tile[j]<threshold?0:255);
                }
                int remaining=300-(int)elapsed.ElapsedMilliseconds;
                if(remaining<=0)break;
                string[] read;
                try{read=readText(retry,count,remaining);}catch(TimeoutException){break;}
                for(int i=0;i<count;++i){
                    int key=Array.IndexOf(PentakillNames,Clean(read[i]));
                    if(key<0 || !ink[i])continue;
                    if(ids[i]!="" && ids[i]!=PentakillIds[key])return None;
                    ids[i]=PentakillIds[key];
                }
            }
            if(ids.Count(id=>id!="")<2)return None;
            // Enumerate the ordered choices. For example ? / W / E implies Q,
            // but Q / W / ? admits E or R and must leave the last badge blank.
            string[] agreed=null;
            for(int skip=count==4?4:0;skip<=4;skip++){
                var order=PentakillIds.Where((id,i)=>i!=skip).ToArray();
                if(order.Length!=count || ids.Where((id,i)=>id!="" && id!=order[i]).Any())continue;
                if(agreed==null)agreed=order;
                else for(int i=0;i<count;i++)if(agreed[i]!=order[i])agreed[i]="";
            }
            if(agreed==null)return None;
            for(int i=0;i<count;i++)if(!ink[i])agreed[i]="";
            return agreed;
        }

        // Re-read each card on its own so one bad line cannot change how
        // Windows segments its neighbors. Never promote a fuzzy or repeated
        // name from this fallback. Icon conflicts are still checked afterwards.
        private string[] ReadSeparately(byte[] sheet,int count,double zoom,string[] kept)
        {
            // Unchanged slots have already passed the title fingerprint and
            // overlay checks. Preserve them even if the new OCR times out.
            var ids=kept==null ? new string[count] : (string[])kept.Clone();
            var seen=new HashSet<string>();
            var elapsed=Stopwatch.StartNew();
            for(int slot=0;slot<count;slot++){
                if(!String.IsNullOrEmpty(ids[slot]))continue;
                var tile=ZoomTitle(sheet,slot,zoom);
                if(tile==null)continue;
                int remaining=450-(int)elapsed.ElapsedMilliseconds;
                if(remaining<=0)break;
                try{
                    string id;
                    string key=ReadKey(readText(tile,1,remaining)[0]);
                    if(!titles.TryGetValue(key,out id) || id.Length==0)continue;
                    if(kept!=null && Array.IndexOf(kept,id)>=0)continue;
                    if(!seen.Add(id)){tentativeSlots=0;return kept??None;}
                    if(titles.ContainsKey(key+"!"))tentativeSlots |= 1<<slot;
                    ids[slot]=id;
                }catch(TimeoutException){break;}
            }
            return ids; // Read requires two IDs or the unchanged badges alone.
        }

        private string[] ReadText(byte[] sheet, int count, int timeoutMs)
        {
            return ReadText(sheet,count,timeoutMs,TileWidth,TileHeight);
        }

        private string[] ReadText(byte[] sheet,int count,int timeoutMs,int width,int height)
        {
            string[] read = new string[count];
            using (var writer = new DataWriter())
            {
                writer.WriteBytes(sheet);
                using (var image = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Gray8,
                                                                         width, height * count, BitmapAlphaMode.Ignore))
                {
                    var completed = new TaskCompletionSource<bool>();
                    var operation = engine.RecognizeAsync(image);
                    operation.Completed = (op, status) => completed.TrySetResult(true);
                    if (!completed.Task.Wait(timeoutMs)) { operation.Cancel(); throw new TimeoutException(); }
                    foreach (var line in operation.GetResults().Lines)
                        foreach (var word in line.Words)
                        {
                            var box = word.BoundingRect;
                            int slot = (int)((box.Y + box.Height * .5) / height);
                            if (slot >= 0 && slot < count) read[slot] += word.Text;
                        }
                }
            }
            return read;
        }

        // Stack's high contrast and interpolation can merge strokes in a
        // short title. Read only unresolved slots from the original pixels,
        // keeping the antialiased edges and excluding borders and type tags.
        private static byte[] RawTitle(Bitmap band,Rectangle crop,int zoom)
        {
            if(!new Rectangle(Point.Empty,band.Size).Contains(crop))return null;
            int width=crop.Width*zoom,ink=0;
            var tile=new byte[width*crop.Height*zoom];
            var row=new byte[crop.Width*4];
            var data=band.LockBits(crop,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try{
                for(int y=0;y<crop.Height;y++){
                    Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,row.Length);
                    int start=y*zoom*width,pos=start;
                    for(int x=1;x<row.Length;x+=4){
                        if(row[x]>154)ink++;
                        byte shade=(byte)Math.Max(0,210-row[x]);
                        for(int k=0;k<zoom;k++)tile[pos++]=shade;
                    }
                    for(int k=1;k<zoom;k++)System.Buffer.BlockCopy(tile,start,tile,start+k*width,width);
                }
            }finally{band.UnlockBits(data);}
            return ink>=24 ? tile : null;
        }

        private string ReadRawKey(Bitmap band,Rectangle crop,int zoom,Stopwatch elapsed)
        {
            const int budget=260;
            if(elapsed.ElapsedMilliseconds>=budget)return null;
            var tile=RawTitle(band,crop,zoom);
            int remaining=budget-(int)elapsed.ElapsedMilliseconds;
            if(tile==null || remaining<=0)return null;
            return ReadKey(ReadText(tile,1,remaining,crop.Width*zoom,crop.Height*zoom)[0]);
        }

        private void RecoverTitles(Bitmap band,Size client,string[] ids)
        {
            var elapsed=Stopwatch.StartNew();
            var centers=Anchors(client,ids.Length);
            var region=Band(client);
            int h=client.Height, zoom=Math.Max(1,(int)Math.Round(3240.0/h));
            int width=(int)Math.Round(h*.26), height=(int)Math.Round(h/24.0);
            int top=(int)Math.Round(h*.393)-region.Top;
            var original=new HashSet<string>(ids);
            bool retryShortNames=ids.Count(id=>!String.IsNullOrEmpty(id))>=2;
            for(int i=0;i<ids.Length;i++){
                int bit=1<<i;
                bool uncertain=(tentativeSlots&bit)!=0;
                if(!uncertain && !String.IsNullOrEmpty(ids[i]))continue;
                try{
                    int left=centers[i].X-region.Left-width/2;
                    var crop=new Rectangle(left,top,width,height);
                    string key=ReadRawKey(band,crop,zoom,elapsed),id;
                    if(key==null)continue;
                    if(!titles.TryGetValue(key,out id)){
                        // Short names can vanish at one scale and share artwork
                        // with a different card. Require two matching full names
                        // from the original pixels within the same OCR budget.
                        if(!retryShortNames)continue;
                        key=ReadRawKey(band,crop,zoom>1 ? zoom-1 : 2,elapsed);
                        if(key==null || key.Length!=2 || !titles.TryGetValue(key,out id))continue;
                        if(ReadRawKey(band,crop,zoom>1 ? zoom+1 : 3,elapsed)!=key)continue;
                    }
                    if(id=="" || IsPentakillId(id))continue;
                    if(!String.IsNullOrEmpty(ids[i])){
                        if(id!=ids[i])continue;
                    }else{
                        if(original.Contains(id))continue;
                        int other=Array.IndexOf(ids,id);
                        if(other>=0){ids[other]="";original.Add(id);continue;}
                        ids[i]=id;
                    }
                    // Exact independent readings use the same conflict check
                    // as ReadSeparately. A missing '!' still needs a unique icon.
                    if(titles.ContainsKey(key+"!"))tentativeSlots|=bit;
                    else tentativeSlots&=~bit;
                }catch(TimeoutException){break;}
                 catch(Exception){continue;}
            }
        }

        private string[] Recognize(byte[] sheet, int count, string[] kept, int height)
        {
            string[] read=readText(sheet,count,5000);
            var ids = new string[count];
            var seen = new HashSet<string>();
            int exact = 0, longTitles = 0;
            for (int i = 0; i < count; ++i)
            {
                string key = ReadKey(read[i]);
                if(key.Length>=7)longTitles |= 1<<i;
                if (titles.TryGetValue(key, out ids[i])) {
                    // Windows OCR may omit a trailing exclamation mark. When
                    // both spellings exist, require the matching distinct icon.
                    if(ids[i].Length>0){
                        if(titles.ContainsKey(key+"!"))tentativeSlots |= 1<<i;
                        else { ++exact; exactBatchSlots|=1<<i; }
                    }
                }
                else {
                    ids[i] = Approximate(key);
                    // A tentative reading cannot displace a confirmed title.
                    if(kept!=null && (kept[i].Length>0 || Array.IndexOf(kept,ids[i])>=0))ids[i]="";
                    if(ids[i].Length>0)tentativeSlots |= 1 << i;
                }
                if (ids[i].Length > 0 && !seen.Add(ids[i])) return None;
            }
            // A freshly recognized ID in a different slot takes precedence.
            // Restored labels still go through the current icon conflict check.
            if(kept!=null)for(int i=0;i<count;i++)
                if(ids[i].Length==0 && kept[i].Length>0 && seen.Add(kept[i])){
                    ids[i]=kept[i];
                    ++exact;
                }
            if(exact==0)return None;
            int refine=exact>=2 ? tentativeSlots & (height<=900 ? -1 : longTitles) : 0;
            if(canCheckIcons && !IsPentakill(ids) && (seen.Count<count || refine!=0))RetryMissing(sheet,ids,seen,refine,longTitles);
            return ids;
        }

        // Windows OCR sometimes drops a whole short line when reading the
        // stack. Enlarge one row at a time, centered on its title.
        private static byte[] ZoomTitle(byte[] sheet,int slot,double zoom)
        {
            const int cx=TileWidth/2, cy=TileHeight/2;
            int offset=slot*TileWidth*TileHeight;
            int ink=0, radius=0;
            for(int i=offset;i<offset+TileWidth*TileHeight;i++)
                if(sheet[i]<128){
                    ink++;
                    radius=Math.Max(radius,Math.Abs(i%TileWidth-cx));
                }
            if(ink<24)return null;
            // Keep the outside glyphs of wide titles inside the OCR tile.
            if(radius*zoom>cx-6)zoom=Math.Min(1.05,(cx-2.0)/radius);
            var tile=new byte[TileWidth*TileHeight];
            for(int y=0;y<TileHeight;y++){
                int row=offset+(cy+(int)Math.Round((y-cy)/zoom))*TileWidth;
                for(int x=0;x<TileWidth;x++)
                    tile[y*TileWidth+x]=sheet[row+cx+(int)Math.Round((x-cx)/zoom)];
            }
            return tile;
        }

        private void RetryMissing(byte[] sheet,string[] ids,HashSet<string> original,int refine,int longTitles)
        {
            // One shared deadline for the entire offer. Failures are local:
            // preserve all titles already read, even if the OCR service stalls.
            var elapsed=Stopwatch.StartNew();
            for(int slot=0;slot<ids.Length;slot++){
                bool near=(refine&(1<<slot))!=0;
                if(!near && !String.IsNullOrEmpty(ids[slot]))continue;
                byte[] tile=ZoomTitle(sheet,slot,(longTitles&(1<<slot))!=0?1.05:near?1.5:1.25);
                if(tile==null)continue;
                int remaining=300-(int)elapsed.ElapsedMilliseconds;
                if(remaining<=0)break;
                try{
                    string id;
                    string key=ReadKey(readText(tile,1,remaining)[0]);
                    if(!titles.TryGetValue(key,out id) || id.Length==0)continue;
                    if(near){
                        // An exact second reading must agree with the unique
                        // first guess. A conflicting icon can still veto it.
                        if(id!=ids[slot])ids[slot]="";
                        else if(!titles.ContainsKey(key+"!"))tentativeSlots &= ~(1<<slot);
                        continue;
                    }
                    if(original.Contains(id))continue;
                    int other=Array.IndexOf(ids,id);
                    if(other>=0){
                        // Two retries suggest the same ID: neither slot is reliable.
                        ids[other]="";
                        original.Add(id);
                        continue;
                    }
                    ids[slot]=id;
                    tentativeSlots |= 1<<slot;
                } catch(TimeoutException){break;}
                  catch(Exception){continue;}
            }
        }

        private static string Clean(string raw)
        {
            if (String.IsNullOrEmpty(raw)) return "";
            var text = new StringBuilder();
            foreach (char c in raw.Normalize(NormalizationForm.FormKC))
                if (Char.IsLetterOrDigit(c) || c == '!') text.Append(Char.ToUpperInvariant(c));
            // The same heading can alternate between simplified and
            // traditional glyphs while the K/DA card background animates.
            return text.ToString().Replace('贈','赠').Replace('暈','晕').Replace('轉','转');
        }

        private static readonly char[] Dashes={'-','－','‐','‑','–','—','−'};

        private string CatalogKey(string key)
        {
            string original;
            if(!titles.ContainsKey(key) && dashReadings.TryGetValue(key,out original) && original!="")
                return original;
            return key;
        }

        // A glowing border can read as a leading "1" or "丨" (U+4E28).
        // Remove only one stroke and only for a unique full catalog match.
        private string ReadKey(string raw)
        {
            string key=CatalogKey(Clean(raw));
            if(key.Length==0 || (key[0]!='1' && key[0]!='丨') || titles.ContainsKey(key))return key;
            string rest=CatalogKey(key.Substring(1));
            if(rest!="捐赠" && (rest.Length<4 || rest.Any(c=>c<'\u4e00' || c>'\u9fff')))return key;
            string id;
            return titles.TryGetValue(rest,out id) && id!="" ? rest : key;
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
            // Require an exact stem for the special punctuation-pair check.
            return best==null || punctuationRivals.ContainsKey(best) ? "" : best;
        }
    }
}
