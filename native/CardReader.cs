using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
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
    // on new offers and independent confirmations, not on every poll.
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
        private readonly Dictionary<string,string> titleAliases=new Dictionary<string,string>();
        private readonly Dictionary<string,int> titleCenters=new Dictionary<string,int>();
        private readonly string calibrationPath;
        private readonly OcrEngine engine;
        private readonly Func<byte[],int,int,string[]> readText;
        private readonly TitleTemplates templates, regularTemplates;
        private ulong[] fingerprints;
        private Size lastSize;
        private bool lastDetected, canCheckIcons, retried;
        private string[] previous;
        // Approximate text and second-pass text both require a unique icon.
        private int tentativeSlots,templateSlots;
        private int exactBatchSlots;
        private byte[] pendingSheet, titleSheet, rawTile;
        private OfferIconReader icons;
        private string[] checkedTitles, checkedSlots;
        private int checkedTentative,checkedTemplates;
        private Size checkedSize;
        private readonly Stopwatch iconRetryClock=Stopwatch.StartNew();
        private int pendingIconSlots, iconRetries;
        private long nextIconRetry;
        private int lastTitleCenter, lastMeasuredCenter;
        private Point[] lastAnchors;
        private readonly bool liveVerification;
        private long nextTextReview;
        private int textReviewSlot, confirmationPasses;
        private const int IdleLayoutInterval = 1200;
        private long nextIdleLayoutCheck;
        private bool lastAlternateZoom, lastPartialRetry;
        internal Point[] OfferAnchors { get { return lastAnchors; } }
        internal bool OfferPresent { get; private set; }
        internal int FreshSlots { get; private set; }
        internal string Diagnostic { get; private set; }
        internal bool NeedsIconCheck { get; private set; }
        private static readonly string[] None = new string[0];
        internal string Status { get; private set; }

        internal CardReader(Dictionary<string, string> names, Func<byte[],int,int,string[]> ocr=null,
                            string calibrationPath=null,bool liveVerification=false)
        {
            this.calibrationPath=calibrationPath;
            this.liveVerification=liveVerification;
            LoadTitleCenters();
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
            // Whole-title variants reported by AramHex 1.3.3 (augment_aliases.json and engine.py).
            AddTitleAlias(names,"1005","喂鸣喂鸣","鳴咿鳴咿","呜鸣警报","鸣鸣警报");
            AddTitleAlias(names,"1007","大カ");
            AddTitleAlias(names,"1026","别乏眼");
            AddTitleAlias(names,"1030","光里卡");
            AddTitleAlias(names,"1044","冰寨","冰赛");
            AddTitleAlias(names,"1063","侠盗恒毅","侠盗恆毅","俠盜恆毅");
            AddTitleAlias(names,"1092","易报");
            AddTitleAlias(names,"1136","扇巴学");
            AddTitleAlias(names,"1138","温血","漫血");
            AddTitleAlias(names,"1211","杀参時間");
            AddTitleAlias(names,"1420","秦鸣曲","秦鳴曲","奏嗚曲","奏鸣曲");
            AddTitleAlias(names,"2016","注廣");
            AddTitleAlias(names,"3058","喻喻怪兽");
            if (ocr != null) { readText=ocr; return; }
            var ordinary=names.Where(p=>!IsPentakillId(p.Key)).ToDictionary(p=>p.Key,p=>p.Value);
            templates=new TitleTemplates(ordinary);
            regularTemplates=new TitleTemplates(ordinary,FontStyle.Regular);
            try { engine = OcrEngine.TryCreateFromLanguage(new Language("zh-CN")); }
            catch (Exception) { Status = "无法启动 Windows 中文文字识别"; return; }
            if (engine != null) readText=ReadText;
            Status = engine == null ? "请安装 Windows 简体中文 OCR 语言包" : "等待选牌";
        }

        // Whole-title OCR variants only. Do not change the meaning of a
        // catalog title or accept a fragment of another name.
        private void AddTitleAlias(Dictionary<string,string> names,string id,params string[] readings)
        {
            if(!names.ContainsKey(id) || punctuationRivals.ContainsKey(id))return;
            foreach(string reading in readings){
                string key=Clean(reading), prior;
                if(titles.Keys.Any(title=>title.Contains(key)))continue;
                titleAliases[key]=titleAliases.TryGetValue(key,out prior) && prior!=id ? "" : id;
            }
        }

        private bool TryReadTitle(string key,out string id,out bool alias)
        {
            alias=false;
            if(titles.TryGetValue(key,out id))return id!="";
            alias=canCheckIcons && titleAliases.TryGetValue(key,out id) && id!="";
            return alias;
        }

        private static string LayoutKey(Size size,int count)
        {
            return String.Format(CultureInfo.InvariantCulture,"{0}x{1}/{2}",size.Width,size.Height,count);
        }

        private void LoadTitleCenters()
        {
            if(calibrationPath==null)return;
            try{
                var file=new FileInfo(calibrationPath);
                if(!file.Exists || file.Length>2048)return;
                foreach(string line in File.ReadLines(calibrationPath).Take(8)){
                    string[] parts=line.Split('=');
                    int offset;
                    if(parts.Length==2 && Int32.TryParse(parts[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out offset))
                        titleCenters[parts[0]]=offset;
                }
            }catch(IOException){}
             catch(UnauthorizedAccessException){}
        }

        private void RememberTitleCenter(Size client,string[] verified)
        {
            // Learn only from a complete, independently named offer, never
            // from the previously saved center or tentative name guesses.
            if(calibrationPath==null || lastTitleCenter!=lastMeasuredCenter || tentativeSlots!=0 ||
               verified.Any(String.IsNullOrEmpty))return;
            string key=LayoutKey(client,verified.Length);
            int middle=Band(client).Height/2, offset=lastMeasuredCenter-middle, old;
            if(offset==0 || Math.Abs(offset)>client.Height*.026 ||
               (titleCenters.TryGetValue(key,out old) && Math.Abs(old-offset)<=2))return;
            if(titleCenters.Count>=8 && !titleCenters.ContainsKey(key))titleCenters.Remove(titleCenters.Keys.First());
            titleCenters[key]=offset;
            try{
                string temp=calibrationPath+".tmp";
                File.WriteAllLines(temp,titleCenters.Select(pair=>pair.Key+"="+pair.Value.ToString(CultureInfo.InvariantCulture)));
                if(File.Exists(calibrationPath))File.Replace(temp,calibrationPath,null);
                else File.Move(temp,calibrationPath);
            }catch(IOException){}
             catch(UnauthorizedAccessException){}
        }

        internal static Rectangle Band(Size client)
        {
            int width = Math.Min(client.Width, (int)Math.Ceiling(client.Height * 1.55));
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

        // A card row spreads bright title strokes across the strip. Sample the
        // whole band so a shifted row can still wake the full layout scan.
        private static bool CouldContainOffer(BitmapData data,int height)
        {
            int left=data.Width,right=-1;
            int xStep=Math.Max(1,height/270),yStep=Math.Max(1,height/180);
            int separation=(int)(height*.20);
            for(int y=0;y<data.Height;y+=yStep){
                int row=y*data.Stride+1;
                for(int x=0;x<data.Width;x+=xStep){
                    if(Marshal.ReadByte(data.Scan0,row+x*4)<120)continue;
                    left=Math.Min(left,x);
                    right=Math.Max(right,x);
                    if(right-left>=separation)return true;
                }
            }
            return false;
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
            int start=0, best=0, center=middle, detailedRows=0;
            var anchors=Anchors(client,count);
            for(int y=middle-reach;y<=middle+reach;y++){
                int active=0, detailed=0;
                foreach(var anchor in anchors){
                    int x0=anchor.X-left-radius, x1=x0+radius*2;
                    if(x0<0 || x1>=data.Width)continue;
                    int ink=0, total=0, runs=0;
                    bool wasLit=false;
                    for(int x=x0;x<=x1;x+=step){
                        bool lit=Marshal.ReadByte(data.Scan0,y*data.Stride+x*4+1)>130;
                        if(lit){ink++;if(!wasLit)runs++;}
                        wasLit=lit;
                        total++;
                    }
                    if(ink*20>=total && ink*5<total*4){active++;if(runs>=2)detailed++;}
                }
                if(active>=count-1){
                    if(start==0)start=y;
                    if(detailed>=2)detailedRows++;
                    continue;
                }
                if(start==0)continue;
                int length=y-start, mid=(start+y)/2;
                // Solid bands under a thin heading can be taller than the
                // letters. Require separated strokes on more than one card.
                if(detailedRows>=2 && length>best && length>=h*.011 && length<=h*.029 && Math.Abs(mid-middle)<=h*.026){
                    center=mid;best=length;
                }
                start=detailedRows=0;
            }
            return Math.Abs(center-middle)<=h*.003 ? middle : center;
        }

        // Reject ordinary scenes using sparse samples of the central glyphs and
        // the dark area above and below them. Do not call the OCR engine here.
        private static int Score(BitmapData data, Size client, int count, int cy,Point[] centers=null)
        {
            int score = 0, h = client.Height, step = Math.Max(1, h / 360);
            int rx = (int)(h * .052), ry = (int)(h * .019);
            int left = Band(client).Left;
            foreach (Point point in centers??Anchors(client,count))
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
                        // A vertical card border can cross the expected text
                        // area of the other layout. It is not a title stroke.
                        if (green > 154 && (Marshal.ReadByte(data.Scan0,(cy-ry)*data.Stride+(cx+x)*4+1)<155 ||
                            Marshal.ReadByte(data.Scan0,(cy+ry)*data.Stride+(cx+x)*4+1)<155)) ++bright;
                        if (green < 106) ++dark;
                        ++total;
                    }
                }
                if (dark * 2 > total && bright * 55 > total && bright * 2 < total)
                    ++score;
            }
            return score;
        }

        // Fit a row to the visible title runs instead of assuming their X
        // coordinates. Only a complete, evenly spaced row can shift the layout.
        private static Point[] LocateAnchors(BitmapData data,Size client,int centerY)
        {
            int h=client.Height, step=Math.Max(1,h/720), radius=(int)(h*.010);
            int top=centerY-radius, bottom=centerY+radius;
            int gap=(int)(h*.052), width=(int)(h*.22), first=-1,last=-1;
            var centers=new List<int>(4);
            int left=Band(client).Left;
            for(int x=0;x<=data.Width;x+=step){
                int lit=0, longLine=0;
                if(x<data.Width){
                    for(int y=top;y<=bottom;y+=step)
                        if(Marshal.ReadByte(data.Scan0,y*data.Stride+x*4+1)>164)lit++;
                    if(lit>=2)
                        for(int i=1;i<6;i++)
                            if(Marshal.ReadByte(data.Scan0,(data.Height*i/6)*data.Stride+x*4+1)>164)longLine++;
                }
                if(lit>=2 && longLine<5){
                    if(first<0)first=x;
                    last=x;
                }else if(first>=0 && x-last>gap){
                    int span=last-first;
                    if(span>=h*.014 && span<=width)centers.Add((first+last)/2+left);
                    first=last=-1;
                }
            }
            if(first>=0 && last-first>=h*.014 && last-first<=width)centers.Add((first+last)/2+left);
            if(centers.Count<3 || centers.Count>4)return null;
            int count=centers.Count;
            double pitch=(centers[count-1]-centers[0])/(double)(count-1);
            double middle=centers.Average();
            if(pitch<h*.29 || pitch>h*.40 || Math.Abs(middle-client.Width*.5)>h*.075)return null;
            var anchors=Anchors(client,count);
            for(int i=0;i<count;i++){
                double x=middle+(i-(count-1)*.5)*pitch;
                if(Math.Abs(x-centers[i])>h*.023 || x<h*.085 || client.Width-x<h*.085)return null;
                anchors[i].X=(int)Math.Round(x);
            }
            var defaults=Anchors(client,count);
            // A thin or asymmetric end glyph can skew the fitted pitch.
            // Only move the row when at least two slots support the offset.
            return anchors.Where((point,i)=>Math.Abs(point.X-defaults[i].X)>h*.008).Count()>=2 ? anchors : defaults;
        }

        private int CalibratedCenter(BitmapData data,Size client,int count,int measured,ref int score)
        {
            int middle=data.Height/2, offset;
            if(measured!=middle || score>=count || titleCenters.Count==0 ||
               !titleCenters.TryGetValue(LayoutKey(client,count),out offset) ||
               Math.Abs((long)offset)>client.Height*.026)return measured;
            int priorScore=Score(data,client,count,middle+offset);
            if(priorScore<=score)return measured;
            score=priorScore;
            return middle+offset;
        }

        // A reroll can change any subset of the cards. Fingerprint the ink in
        // each title independently, excluding the animated gaps between cards.
        private static ulong[] Signatures(BitmapData data, Size client, Point[] centers, int centerY)
        {
            int count=centers.Length;
            int step = Math.Max(1, client.Height / 500), left = Band(client).Left;
            int rx = (int)(client.Height * .135), ry = (int)(client.Height * .022);
            var marks = new ulong[count];
            for (int i=0; i<count; i++)
            {
                ulong hash = 14695981039346656037UL;
                int strokes = 0;
                int start = Math.Max(0, centers[i].X - left - rx);
                int end = Math.Min(data.Width, centers[i].X - left + rx);
                for (int y = -ry; y <= ry; y += step)
                {
                    int offset = (centerY + y) * data.Stride;
                    for (int x = start; x < end; x += step)
                    {
                        uint ink = Marshal.ReadByte(data.Scan0, offset + x * 4 + 1) > 130 ? 1u : 0u;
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
        private byte[] Stack(BitmapData data, Size client, Point[] centers, int cy)
        {
            int count=centers.Length;
            // One scan at a time. Read clears pendingSheet before reusing the
            // buffer, and Windows OCR takes its own copy of the pixels.
            int length=TileWidth*TileHeight*count;
            if(titleSheet==null || titleSheet.Length!=length)titleSheet=new byte[length];
            byte[] sheet=titleSheet;
            for (int j = 0; j < sheet.Length; ++j) sheet[j] = 255;
            int left = Band(client).Left;
            for (int slot = 0; slot < count; ++slot)
            {
                int cx = centers[slot].X - left;
                // A fixed white point erases fine, dim strokes after resampling.
                // Measure only the heading, avoiding its bright border and tags.
                int peak=0, rx=(int)(client.Height*.075), ry=(int)(client.Height*.012);
                int step=Math.Max(1,client.Height/540);
                for(int y=cy-ry;y<=cy+ry;y+=step)
                    for(int x=Math.Max(0,cx-rx);x<Math.Min(data.Width,cx+rx);x+=step)
                        peak=Math.Max(peak,Marshal.ReadByte(data.Scan0,y*data.Stride+x*4+1));
                int white=Math.Max(155,Math.Min(205,peak-45));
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
                        sheet[first + y * TileWidth] = (byte)Math.Max(0, Math.Min(255, (white - value) * 3));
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
            pendingIconSlots=iconRetries=0;
            nextIconRetry=0;
            nextTextReview=0;
            nextIdleLayoutCheck=0;
            confirmationPasses=0;
            lastAlternateZoom=lastPartialRetry=false;
            lastAnchors=null;
            OfferPresent=false;
        }

        internal static Rectangle IconBand(Size client)
        {
            int width=Math.Min(client.Width,(int)Math.Ceiling(client.Height*1.44));
            int top=(int)(client.Height*.20);
            return new Rectangle((client.Width-width)/2,top,width,(int)(client.Height*.378)-top);
        }

        private string[] ReuseIcons(Size client,bool retryRejected=false)
        {
            if(previous.Length==0){checkedTitles=checkedSlots=null;return None;}
            if(IsPentakill(previous))return (string[])previous.Clone();
            if(canCheckIcons && checkedTitles!=null && checkedSize==client && checkedTentative==tentativeSlots
               && checkedTemplates==templateSlots
               && Same(checkedTitles,previous))
            {
                if(retryRejected && iconRetries<2 && iconRetryClock.ElapsedMilliseconds>=nextIconRetry)
                    for(int i=0;i<previous.Length;i++)
                        if(!String.IsNullOrEmpty(previous[i]) && String.IsNullOrEmpty(checkedSlots[i]))
                            pendingIconSlots|=1<<i;
                NeedsIconCheck=pendingIconSlots!=0;
                return (string[])checkedSlots.Clone();
            }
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
            bool retry=pendingIconSlots!=0;
            var validated=icons.Verify(strip,client,previous,tentativeSlots,punctuationRivals,templateSlots,slot=>{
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
            },retry?pendingIconSlots:-1,lastAnchors);
            if(retry){
                for(int i=0;i<validated.Length;i++)
                    if((pendingIconSlots&(1<<i))!=0)checkedSlots[i]=validated[i];
                iconRetries++;
            }
            else{
                checkedSlots=validated;
                iconRetries=0;
            }
            nextIconRetry=iconRetryClock.ElapsedMilliseconds+(retry?420:150);
            pendingIconSlots=0;
            checkedTemplates=templateSlots;
            checkedSize=client; checkedTitles=(string[])previous.Clone(); checkedTentative=tentativeSlots;
            NeedsIconCheck=false;
            RememberTitleCenter(client,checkedSlots);
            return (string[])checkedSlots.Clone();
        }

        internal string[] Read(Bitmap band, Size client, bool iconsCurrent=true, string[] confirmed=null,
                               bool rescan=false, bool alternateLayout=false, Action beforeOcr=null)
        {
            pendingSheet=null;
            pendingIconSlots=0;
            NeedsIconCheck=false;
            OfferPresent=false;
            Diagnostic="region";
            FreshSlots=0;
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
            int count, titleCenter, measuredCenter;
            ulong[] marks;
            string[] kept;
            Point[] centers;
            int reviewSlot=-1;
            string[] reviewBaseline=null;
            bool recoveredLayout=false;
            BitmapData data = band.LockBits(new Rectangle(Point.Empty, band.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                bool idleEligible=liveVerification && !rescan && (confirmed==null || confirmed.Length==0);
                long now=iconRetryClock.ElapsedMilliseconds;
                if(idleEligible && lastSize==client && now<nextIdleLayoutCheck && !CouldContainOffer(data,client.Height)){
                    Diagnostic="idle probe";
                    return None;
                }
                nextIdleLayoutCheck=0;
                int measured3=TitleCenter(data,client,3), measured4=TitleCenter(data,client,4);
                int three=Score(data,client,3,measured3), four=Score(data,client,4,measured4);
                int cy3=CalibratedCenter(data,client,3,measured3,ref three);
                int cy4=CalibratedCenter(data,client,4,measured4,ref four);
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
                centers=count==0 ? null : Anchors(client,count);
                if(!isolated){
                    int candidateY=count==4?cy4:cy3;
                    var located=LocateAnchors(data,client,candidateY);
                    bool displaced=located!=null && !located.SequenceEqual(Anchors(client,located.Length));
                    if(displaced && (frame3==frame4 || located.Length==(frame3?3:4)) &&
                       (located.Length==count || !detected || located.Length==4) &&
                       Score(data,client,located.Length,candidateY,located)>=located.Length-1){
                        recoveredLayout=centers==null || !centers.SequenceEqual(located);
                        centers=located;
                        count=located.Length;
                        detected=true;
                    }else if(located==null && lastSize==client && lastAnchors!=null && lastAnchors.Length==count &&
                             confirmed!=null && confirmed.Length==count && !lastAnchors.SequenceEqual(centers) &&
                             Score(data,client,count,candidateY,lastAnchors)>=2){
                        centers=lastAnchors;
                        detected=recoveredLayout=true;
                    }
                }
                titleCenter=count==4?cy4:cy3;
                OfferPresent=detected;
                Diagnostic=recoveredLayout?"located":"title band";
                measuredCenter=count==4?measured4:measured3;
                marks = count==3 || count==4 ? Signatures(data,client,centers,titleCenter) : null;
                // The margins can finish animating after the ink is stable.
                bool sameStrip=marks!=null && previous!=null && lastSize==client && lastDetected==detected &&
                    lastTitleCenter==titleCenter && lastAnchors.SequenceEqual(centers) && fingerprints.SequenceEqual(marks);
                // Missing fingerprints are not proof of an unchanged title.
                // Blank slots without a previous reading can still stay idle.
                if(sameStrip)
                    for(int i=0;i<previous.Length;i++)
                        if(marks[i]==0 && !String.IsNullOrEmpty(previous[i])){sameStrip=false;break;}
                if(!sameStrip){
                    confirmationPasses=0;
                    checkedTitles=null;
                }else{
                    var cached=ReuseIcons(client,detected);
                    if(pendingIconSlots!=0)return cached;
                    // A stable partial offer would otherwise stay incomplete
                    // until a reroll. Retry missing text once, after the
                    // overlay confirms the other slots. Respect icon vetoes.
                    int hits=cached.Count(id=>!String.IsNullOrEmpty(id));
                    partialRetry=hits>=2 && hits<count && !retried && checkedSlots!=null &&
                        !IsPentakill(cached) && confirmed!=null && confirmed.Length==count &&
                        Enumerable.Range(0,count).All(i=>String.IsNullOrEmpty(cached[i])
                            ? String.IsNullOrEmpty(confirmed[i]) && String.IsNullOrEmpty(previous[i])
                            : confirmed[i]==cached[i]);
                    bool confirmSpecial=liveVerification && detected && IsPentakill(cached) && !Same(cached,confirmed);
                    // Read a NEW frame with the method that found these titles.
                    // A single zoomed line loses short names and template matches.
                    // Allow one more pass if a title changes during confirmation.
                    bool repeat=liveVerification && detected && canCheckIcons && hits>=2 &&
                        !IsPentakill(cached) && confirmationPasses<2 &&
                        Enumerable.Range(0,count).Any(i=>!String.IsNullOrEmpty(cached[i]) &&
                            (confirmed==null || confirmed.Length!=count || confirmed[i]!=cached[i]));
                    if(repeat){
                        confirmationPasses++;
                        isolated=retried;
                        alternateZoom=lastAlternateZoom;
                        partialRetry=lastPartialRetry;
                        // The second frame needs its own artwork, even if the
                        // title pixels match. Never promote a cached icon verdict.
                        NeedsIconCheck=false;
                        checkedTitles=checkedSlots=null;
                        Diagnostic+="; confirm";
                    }else if(liveVerification && detected && hits>=2 && !partialRetry){
                        reviewSlot=TextReviewSlot(cached,confirmed);
                        if(reviewSlot>=0)reviewBaseline=cached;
                    }
                    if(!repeat && reviewSlot<0){
                        if(!confirmSpecial && (!detected || (hits>=2 && !partialRetry) || (!rescan && retried)))
                            return cached;
                        isolated=!confirmSpecial;
                        alternateZoom=retried;
                        NeedsIconCheck=false;
                        checkedTitles=checkedSlots=null;
                    }
                }
                kept = marks==null ? null : Unchanged(marks,client,confirmed);
                // While the other cards animate, a single unchanged title may
                // remain. It can sustain its own badge, never start a new offer.
                if(!detected && kept==null){
                    ForgetOffer();
                    if(idleEligible){
                        lastSize=client;
                        nextIdleLayoutCheck=iconRetryClock.ElapsedMilliseconds+IdleLayoutInterval;
                    }
                    Status = "等待选牌";
                    return None;
                }
                sheet = detected ? Stack(data, client, centers, titleCenter) : null;
            }
            finally { band.UnlockBits(data); }

            // The offer can disappear while Windows OCR runs. Collect any
            // dependent regions now, only on a new/changed title strip.
            if(detected && beforeOcr!=null)beforeOcr();
            if(reviewSlot>=0)return ReviewSlot(sheet,client,reviewSlot,reviewBaseline,confirmed);
            previous = null;
            try
            {
                exactBatchSlots=tentativeSlots=templateSlots=0;
                retried=isolated;
                lastAlternateZoom=alternateZoom;
                lastPartialRetry=partialRetry;
                string[] found = sheet==null ? kept : isolated ? ReadSeparately(sheet,count,alternateZoom?1.25:1.5,kept) :
                    Recognize(sheet, count, kept, client.Height);
                if(partialRetry)
                    for(int i=0;i<found.Length;i++)
                        if((kept==null || String.IsNullOrEmpty(kept[i])) && !String.IsNullOrEmpty(found[i]))
                            tentativeSlots|=1<<i;
                if(IsPentakill(found))found=CheckPentakill(found,sheet);
                else if(engine!=null && detected && found.Length==count &&
                        (tentativeSlots!=0 || found.Any(String.IsNullOrEmpty)))
                    RecoverTitles(band,client,found,titleCenter,centers);
                if(detected && canCheckIcons && templates!=null && !IsPentakill(found) &&
                   (found.Length==0 || tentativeSlots!=0 || found.Any(id=>String.IsNullOrEmpty(id) || longerHeadings.ContainsKey(id)))){
                    if(found.Length==0)found=new string[count];
                    MatchTitles(band,client,found,titleCenter,centers,sheet);
                }
                if(sheet!=null && tentativeSlots!=0){
                    for(int slot=0;slot<found.Length;slot++){
                        if((tentativeSlots&(1<<slot))==0)continue;
                        string id=CheckPunctuation(sheet,slot,found[slot]);
                        if(id!=found[slot])found[slot]=found.Contains(id) ? "" : id;
                    }
                }
                int matched = 0;
                for(int i=0;i<found.Length;i++){
                    if(String.IsNullOrEmpty(found[i]))continue;
                    matched++;
                    if(sheet!=null && (kept==null || String.IsNullOrEmpty(kept[i]) ||
                       (exactBatchSlots&(1<<i))!=0))FreshSlots|=1<<i;
                }
                bool valid = matched >= 2 || (matched==1 && kept!=null && found.SequenceEqual(kept));
                Status = valid ? "识别到 " + matched + " 张候选牌" : "等待清晰的选牌标题";
                previous = valid ? found : None;
                fingerprints = marks;
                lastSize = client;
                lastDetected = detected;
                lastTitleCenter=titleCenter;
                lastMeasuredCenter=measuredCenter;
                lastAnchors=centers;
                nextTextReview=iconRetryClock.ElapsedMilliseconds+900;
                Diagnostic+="; named="+matched.ToString(CultureInfo.InvariantCulture)+"/"+count;
                var result=ReuseIcons(client);
                if(NeedsIconCheck && exactBatchSlots!=0)pendingSheet=sheet;
                return result;
            }
            catch (Exception)
            {
                ForgetOffer();
                OfferPresent=detected;
                Diagnostic="OCR failed";
                Status = "Windows 中文文字识别暂时不可用";
                return None;
            }
        }

        private int TextReviewSlot(string[] cached,string[] confirmed)
        {
            if(cached.Length==0 || IsPentakill(cached) || cached.All(String.IsNullOrEmpty))return -1;
            for(int n=0;n<cached.Length;n++){
                int i=(textReviewSlot+n)%cached.Length;
                if(!String.IsNullOrEmpty(cached[i]) && (confirmed==null || confirmed.Length!=cached.Length ||
                   cached[i]!=confirmed[i])){
                    textReviewSlot=(i+1)%cached.Length;
                    return i;
                }
            }
            if(iconRetryClock.ElapsedMilliseconds<nextTextReview)return -1;
            for(int n=0;n<cached.Length;n++){
                int i=(textReviewSlot+n)%cached.Length;
                if(!String.IsNullOrEmpty(cached[i]))continue;
                textReviewSlot=(i+1)%cached.Length;
                return i;
            }
            int expected=textReviewSlot%cached.Length;
            textReviewSlot=(expected+1)%cached.Length;
            return expected;
        }

        private string[] ReviewSlot(byte[] sheet,Size client,int slot,string[] baseline,string[] confirmed)
        {
            bool wasConfirmed=confirmed!=null && confirmed.Length==baseline.Length && confirmed[slot]==baseline[slot];
            nextTextReview=iconRetryClock.ElapsedMilliseconds+(baseline.Any(String.IsNullOrEmpty)?950:5000);
            Diagnostic="fresh OCR; slot="+(slot+1);
            try{
                var elapsed=Stopwatch.StartNew();
                var tile=ZoomTitle(sheet,slot,1.25);
                string key=tile==null ? "" : ReadKey(readText(tile,1,300)[0]);
                string id;
                bool alias=false;
                if(String.IsNullOrEmpty(baseline[slot]))TryReadTitle(key,out id,out alias);
                else titles.TryGetValue(key,out id);
                id=CheckPunctuation(sheet,slot,id);
                if(String.IsNullOrEmpty(id) || baseline.Where((value,i)=>i!=slot).Contains(id)){
                    if(wasConfirmed)return baseline;
                    id="";
                    // A patch mismatch disables the icon atlas. If isolated
                    // OCR missed the line, require an exact, unambiguous name
                    // in the current full strip, within the same time budget.
                    int remaining=300-(int)elapsed.ElapsedMilliseconds;
                    if(!canCheckIcons && !titles.ContainsKey(key) && tile!=null && remaining>0 && !String.IsNullOrEmpty(baseline[slot])){
                        string retry=ReadKey(readText(sheet,baseline.Length,remaining)[slot]),match;
                        if(titles.TryGetValue(retry,out match) && match==baseline[slot] &&
                           !punctuationRivals.ContainsKey(match))id=match;
                    }
                }
                if(id!="")FreshSlots=1<<slot;
                if(id==baseline[slot])return baseline;
                previous=(string[])baseline.Clone();
                previous[slot]=id;
                exactBatchSlots=templateSlots=0;
                tentativeSlots=alias || titles.ContainsKey(key+"!") || (canCheckIcons && !wasConfirmed) ? 1<<slot : 0;
                if(canCheckIcons && checkedSlots!=null){
                    // Neighboring slots already passed verification for
                    // these pixels. Only the freshly read title needs artwork.
                    checkedTitles=(string[])previous.Clone();
                    checkedSlots=(string[])baseline.Clone();
                    checkedSlots[slot]="";
                    checkedTentative=tentativeSlots;
                    checkedTemplates=templateSlots;
                    pendingIconSlots=id==""?0:1<<slot;
                    NeedsIconCheck=pendingIconSlots!=0;
                    iconRetries=0;
                    return (string[])checkedSlots.Clone();
                }
                checkedTitles=null;
                return ReuseIcons(client);
            }catch(Exception){
                if(!wasConfirmed)baseline[slot]="";
                return baseline;
            }
        }

        // A short, lost or garbled line may still have a distinctive full
        // shape. Require the icon on the same card before showing a match.
        // Only expand an exact name when the whole longer heading is visible.
        private void MatchTitles(Bitmap band,Size client,string[] ids,int centerY,Point[] centers,byte[] sheet)
        {
            int h=client.Height,left=Band(client).Left;
            int rx=(int)(h*.112),ry=(int)(h*.018);
            var seen=new HashSet<string>(ids);
            for(int i=0;i<ids.Length;i++){
                int bit=1<<i;
                HashSet<string> longer=null;
                if(!String.IsNullOrEmpty(ids[i]) && (tentativeSlots&bit)==0 &&
                   !longerHeadings.TryGetValue(ids[i],out longer))continue;
                // A complete stem and a visible ! only need the icon check.
                // Avoid rendering the entire catalog to rediscover that mark.
                if(sheet!=null && CheckPunctuation(sheet,i,ids[i])!=ids[i])continue;
                var region=new Rectangle(centers[i].X-left-rx,centerY-ry,2*rx,2*ry);
                string id=templates.Match(band,region,(float)(h*20/1080.0),(float)(h*21/1080.0),(float)(h*26/1080.0));
                if(id==null){
                    // Thin headings need a different stroke weight, not a
                    // looser match. Keep the full-name and artwork thresholds.
                    int half=(int)Math.Round(h*.016);
                    var narrow=new Rectangle(region.X,centerY-half,region.Width,2*half);
                    id=regularTemplates.Match(band,narrow,h*19f/1080,h*20f/1080,h*24f/1080,h*25f/1080,h*26f/1080);
                }
                if(id==null || (longer!=null && !longer.Contains(id)) || (id!=ids[i] && !seen.Add(id)))continue;
                ids[i]=id;
                exactBatchSlots&=~bit;
                tentativeSlots|=bit;
                templateSlots|=bit;
            }
        }

        // Apply the same check to the initial strip and later single-card reads.
        private string CheckPunctuation(byte[] sheet,int slot,string id)
        {
            string marked;
            return !String.IsNullOrEmpty(id) && markedTitles.TryGetValue(id,out marked) &&
                EndsInExclamation(sheet,slot) ? marked : id;
        }

        // OCR can reduce the final ! to a comma or omit it. In the normalized
        // title, require a narrow isolated stem, a gap and a separate dot.
        // This reading stays tentative until its own icon also matches.
        private static bool EndsInExclamation(byte[] sheet,int slot)
        {
            int offset=slot*TileWidth*TileHeight;
            int right=-1,left=-1;
            bool[] rows=new bool[TileHeight];
            // The outer eighth can contain a partial glowing card border.
            // Only inspect the centered title, well inside that glow.
            for(int x=TileWidth*7/8;x>TileWidth/2;x--){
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
                    bool alias;
                    string key=ReadKey(readText(tile,1,remaining)[0]);
                    if(!TryReadTitle(key,out id,out alias))continue;
                    if(kept!=null && Array.IndexOf(kept,id)>=0)continue;
                    if(!seen.Add(id)){tentativeSlots=0;return kept??None;}
                    if(alias || titles.ContainsKey(key+"!"))tentativeSlots |= 1<<slot;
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
        private byte[] RawTitle(Bitmap band,Rectangle crop,int zoom)
        {
            if(!new Rectangle(Point.Empty,band.Size).Contains(crop))return null;
            int width=crop.Width*zoom,ink=0;
            int length=width*crop.Height*zoom;
            if(rawTile==null || rawTile.Length!=length)rawTile=new byte[length];
            var tile=rawTile;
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

        private bool IsTitleFragment(string text)
        {
            return text!=null && text.Length==1 && text[0]>='\u4e00' && text[0]<='\u9fff' && !titles.ContainsKey(text);
        }

        private bool CompletesShortTitle(string fragment,string key)
        {
            string id;
            return IsTitleFragment(fragment) && key!=null && key.Length==2 && key.IndexOf(fragment[0])>=0 &&
                key.All(c=>c>='\u4e00' && c<='\u9fff') && titles.TryGetValue(key,out id) && id!="" && !IsPentakillId(id);
        }

        // The fragment can prompt one extra read but never supplies a title.
        // Two scales must still produce the same exact complete heading.
        internal string ConfirmTightTitle(string first,int zoom,bool allowFragment,Func<int,string> read,out bool usedFragment)
        {
            usedFragment=false;
            int scale=zoom>1 ? zoom+1 : 3;
            if(allowFragment && IsTitleFragment(first)){
                string full=read(scale);
                if(!CompletesShortTitle(first,full))return null;
                usedFragment=true;
                return read(scale+1)==full ? full : null;
            }
            string id;
            if(first==null || first.Length<2 || !titles.TryGetValue(first,out id) || id=="")return null;
            string second=read(scale);
            usedFragment=allowFragment && CompletesShortTitle(second,first);
            if(usedFragment || (second=="" && first.Length==2))second=read(scale+1);
            return second==first ? first : null;
        }

        private void RecoverTitles(Bitmap band,Size client,string[] ids,int centerY,Point[] centers)
        {
            var elapsed=Stopwatch.StartNew();
            var region=Band(client);
            int h=client.Height, zoom=Math.Max(1,(int)Math.Round(3240.0/h));
            int width=(int)Math.Round(h*.26), height=(int)Math.Round(h/24.0);
            int top=centerY-band.Height/2+(int)Math.Round(h*.393)-region.Top;
            var original=new HashSet<string>(ids);
            bool retryMissing=ids.Count(id=>!String.IsNullOrEmpty(id))>=2;
            for(int i=0;i<ids.Length;i++){
                int bit=1<<i;
                bool uncertain=(tentativeSlots&bit)!=0;
                bool usedFragment=false;
                if(!uncertain && !String.IsNullOrEmpty(ids[i]))continue;
                // Re-reading an exact stem cannot arbitrate the two spellings.
                if(!String.IsNullOrEmpty(ids[i]) && markedTitles.ContainsKey(ids[i]))continue;
                try{
                    int left=centers[i].X-region.Left-width/2;
                    var crop=new Rectangle(left,top,width,height);
                    string key=ReadRawKey(band,crop,zoom,elapsed),id;
                    if(key==null)continue;
                    if(!titles.TryGetValue(key,out id)){
                        // Crop around the measured heading to keep category
                        // tags out of the retry. Two scales must agree on the
                        // entire name, within the original shared deadline.
                        if(!retryMissing)continue;
                        int ry=(int)Math.Round(h*.016);
                        var tight=new Rectangle(left,centerY-ry,width,2*ry);
                        key=ReadRawKey(band,tight,zoom>1 ? zoom-1 : 2,elapsed);
                        // Require every other slot to be an exact current-frame
                        // read. Fragment recovery also needs a unique icon.
                        bool allowFragment=canCheckIcons && String.IsNullOrEmpty(ids[i]) &&
                            exactBatchSlots==(((1<<ids.Length)-1)^bit);
                        key=ConfirmTightTitle(key,zoom,allowFragment,scale=>ReadRawKey(band,tight,scale,elapsed),out usedFragment);
                        if(key==null || !titles.TryGetValue(key,out id))continue;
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
                    if(usedFragment || titles.ContainsKey(key+"!"))tentativeSlots|=bit;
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
            var duplicates=new HashSet<string>();
            for (int i = 0; i < count; ++i)
            {
                string key = ReadKey(read[i]);
                if(key.Length>=7)longTitles |= 1<<i;
                if (titles.TryGetValue(key, out ids[i])) {
                    // Windows OCR may omit a trailing exclamation mark. When
                    // both spellings exist, require the matching distinct icon.
                    if(ids[i].Length>0){
                        if(titles.ContainsKey(key+"!"))tentativeSlots |= 1<<i;
                        else exactBatchSlots|=1<<i;
                    }
                }
                else {
                    if(!titleAliases.TryGetValue(key,out ids[i]))ids[i]=Approximate(key);
                    else if(!canCheckIcons)ids[i]="";
                    // A tentative reading cannot displace a confirmed title.
                    if(kept!=null && (kept[i].Length>0 || Array.IndexOf(kept,ids[i])>=0))ids[i]="";
                    if(ids[i].Length>0)tentativeSlots |= 1 << i;
                }
                if(ids[i].Length>0 && !seen.Add(ids[i]))duplicates.Add(ids[i]);
            }
            if(duplicates.Count>0){
                for(int i=0;i<count;i++){
                    if(!duplicates.Contains(ids[i]))continue;
                    ids[i]="";
                    exactBatchSlots&=~(1<<i);
                    tentativeSlots&=~(1<<i);
                }
            }
            for(int i=0;i<count;i++)if((exactBatchSlots&(1<<i))!=0)exact++;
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
                    bool alias;
                    string key=ReadKey(readText(tile,1,remaining)[0]);
                    if(!TryReadTitle(key,out id,out alias))continue;
                    if(near){
                        // An exact second reading must agree with the unique
                        // first guess. A conflicting icon can still veto it.
                        if(id!=ids[slot])ids[slot]="";
                        else if(!alias && !titles.ContainsKey(key+"!"))tentativeSlots &= ~(1<<slot);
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
            string stem=rest.EndsWith("!",StringComparison.Ordinal)?rest.Substring(0,rest.Length-1):rest;
            if(rest!="捐赠" && (stem.Length<4 || stem.Any(c=>c<'\u4e00' || c>'\u9fff')))return key;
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
