using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Tide
{
    internal sealed class OverlayOptions
    {
        public string hero { get; set; }
        public int stage { get; set; }
        public string[] held { get; set; }
        public string[] candidates { get; set; }
        public bool enabled { get; set; }
        public bool bench { get; set; }
        public bool panel { get; set; }
        public bool cards { get; set; }
        public int opacity { get; set; }
        public bool manual { get; set; }
        public int sessionRevision { get; set; }
        public int gameRevision { get; set; }
    }

    // A snapshot is read once, away from the UI thread, and reused for all labels.
    internal sealed class OverlayData
    {
        internal const string Destiny = "3081";
        private static readonly object[][] EmptyItems = new object[0][];
        private readonly Dictionary<string,object[][]> firstItems=new Dictionary<string,object[][]>();
        private readonly Map pentakill;
        internal readonly Map Heroes, Augments, Items;
        internal readonly string Day, Patch, SupplementDay;
        internal readonly int Games;
        internal readonly bool IconsCurrent;
        internal OverlayData(string path)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 33554432, RecursionLimit = 48 };
            var doc = (Map)serializer.DeserializeObject(File.ReadAllText(path));
            Heroes = (Map)doc["heroes"]; Augments = (Map)doc["augments"]; Items = (Map)doc["items"];
            foreach(string id in Heroes.Keys) {
                // Only ARAMKit's hero + augment + first-item observations qualify.
                // Never substitute generic item win rates or build-route totals.
                firstItems[id]=Rows(Hero(id),"destinyItems")
                    .Where(r=>r.Length==3 && r[0] is int && Items.ContainsKey(Id(r[0])) &&
                        r[2] is int && Count(r[2])>0 && (r[1] is decimal || r[1] is double || r[1] is int) &&
                        Rate(r[1])>=0 && Rate(r[1])<=1)
                    .OrderByDescending(r=>Rate(r[1])).ThenByDescending(r=>Count(r[2])).ThenBy(r=>Count(r[0]))
                    .GroupBy(r=>Id(r[0])).Select(g=>g.First()).Take(3).ToArray();
            }
            Day = (string)doc["date"]; Patch = (string)doc["patch"]; Games = Convert.ToInt32(doc["matches"]);
            pentakill = ReadPentakill(doc, Patch, Path.Combine(Program.SiteDirectory,"data","pentakill.json"));
            // Public snapshots from older collectors lack these two optional tables.
            // A newer patch must never inherit a previous patch's recommendations.
            string bundled=Path.Combine(Program.SiteDirectory,"data","stats.json");
            IconsCurrent=String.Equals(bundled,path,StringComparison.OrdinalIgnoreCase) ||
                (string)((Map)serializer.DeserializeObject(File.ReadAllText(Path.Combine(Program.SiteDirectory,"data","manifest.json"))))["patch"]==Patch;
            if (!String.Equals(bundled,path,StringComparison.OrdinalIgnoreCase) &&
                Heroes.Values.Cast<Map>().Any(h=>!h.ContainsKey("spells") || !h.ContainsKey("starters"))) {
                var original=(Map)serializer.DeserializeObject(File.ReadAllText(bundled));
                if ((string)original["patch"]!=Patch) return;
                var previous=(Map)original["heroes"];
                foreach(string id in Heroes.Keys) {
                    if (!previous.ContainsKey(id)) continue;
                    var saved=(Map)previous[id];
                    foreach(string key in new[]{"spells","starters"}) {
                        if (Hero(id).ContainsKey(key) || !saved.ContainsKey(key)) continue;
                        Hero(id)[key]=saved[key];
                        SupplementDay=(string)original["date"];
                    }
                }
            }
        }
        internal static string Id(object value) { return Convert.ToString(value, CultureInfo.InvariantCulture); }

        // Pentakill choices have their own population and units. A refreshed
        // snapshot can carry the complete table; never mix batches by hero.
        private static Map PentakillRows(object value, string patch, out int sequence)
        {
            sequence = -1;
            var doc = value as Map;
            object field;
            if (doc == null || String.IsNullOrEmpty(patch) ||
                !doc.TryGetValue("schema",out field) || !Object.Equals(field,1) ||
                !doc.TryGetValue("patch",out field) || !patch.Equals(field) ||
                !doc.TryGetValue("region",out field) || !"CN".Equals(field) || doc.ContainsKey("level") ||
                !doc.TryGetValue("seq",out field) || !(field is int) || (int)field < 0) return null;
            sequence = (int)field;
            if (!doc.TryGetValue("heroes",out field)) return null;
            var rows = field as Map;
            return rows != null && rows.Count > 0 ? rows : null;
        }
        private static Map ReadPentakill(Map stats, string patch, string bundled)
        {
            object value;
            int activeSeq, bundledSeq;
            stats.TryGetValue("pentakill",out value);
            Map activeRows = PentakillRows(value,patch,out activeSeq);
            try {
                var file = new FileInfo(bundled);
                if (!file.Exists || file.Length > 512*1024) return activeRows;
                var json = new JavaScriptSerializer { MaxJsonLength=512*1024, RecursionLimit=12 };
                Map rows = PentakillRows(json.DeserializeObject(File.ReadAllText(bundled)),patch,out bundledSeq);
                return rows != null && (activeRows == null || bundledSeq > activeSeq) ? rows : activeRows;
            } catch (Exception ex) {
                // Optional data must not prevent the standard overlay from starting.
                Program.SmokeLog("Pentakill data: "+ex.GetType().Name);
                return activeRows;
            }
        }
        internal object[] PentakillCard(string hero, string id)
        {
            if (pentakill == null || Hero(hero) == null || !CardReader.IsPentakillId(id)) return null;
            object value;
            if (!pentakill.TryGetValue(hero,out value)) return null;
            var choices = value as Map;
            if (choices == null || !choices.TryGetValue(id,out value)) return null;
            var row = value as object[];
            if (!HasRate(row) || row.Length > 3 || (row.Length == 3 && !(row[2] is bool))) return null;
            return row;
        }
        internal static int Count(object value) { return Convert.ToInt32(value); }
        internal static double Rate(object value) { return Convert.ToDouble(value); }
        private static decimal DisplayPercent(object value, int digits)
        {
            return Decimal.Round(Convert.ToDecimal(value)*100m,digits,MidpointRounding.AwayFromZero);
        }
        internal static string Pct(object value, int digits=1)
        {
            return DisplayPercent(value,digits).ToString(digits==2?"0.00":"0.0",CultureInfo.InvariantCulture)+"%";
        }
        internal static string Short(object value)
        {
            int n = Count(value);
            return n >= 10000 ? (n / 10000.0).ToString("0.#") + "万" : n.ToString("#,0");
        }
        internal Map Hero(string id) { return id != null && Heroes.ContainsKey(id) ? (Map)Heroes[id] : null; }
        internal object[][] DestinyItems(string hero) {
            object[][] rows;
            return hero!=null && firstItems.TryGetValue(hero,out rows)?rows:EmptyItems;
        }
        internal string Aug(string id) { return Augments.ContainsKey(id) ? (string)((Map)Augments[id])["name"] : "未知符文"; }
        internal static IEnumerable<object[]> Rows(Map map, string field)
        {
            object value;
            return map.TryGetValue(field, out value) && value is object[] ? ((object[])value).OfType<object[]>() : Enumerable.Empty<object[]>();
        }
        internal static IEnumerable<object[]> TopBoots(Map hero)
        {
            return Rows(hero,"boots").Where(row=>Count(row[2])>=10000)
                .OrderByDescending(row=>Rate(row[1])).ThenByDescending(row=>Count(row[2])).Take(4);
        }
        internal static IEnumerable<object[]> CommonEquipment(Map hero)
        {
            return Rows(hero,"items").OrderByDescending(r=>Count(r[2]))
                .GroupBy(r=>Id(r[0])).Select(group=>group.First());
        }
        internal static object[][] TopEquipment(Map hero)
        {
            return CommonEquipment(hero).Skip(4).Where(r=>Count(r[2])>=10000)
                .OrderByDescending(r=>Rate(r[1])).ThenByDescending(r=>Count(r[2])).Take(8).ToArray();
        }
        internal static object[][] StarterChoices(Map hero)
        {
            // Shopping order does not change a loadout, but duplicate components do.
            var choices=Rows(hero,"starters")
                .Where(r=>r.Length==3 && r[0] is object[] && ((object[])r[0]).Length>0 &&
                    ((object[])r[0]).Length<=6 && r[2] is int && Count(r[2])>0 &&
                    (r[1] is decimal || r[1] is double || r[1] is int) && Rate(r[1])>=0 && Rate(r[1])<=1)
                .OrderByDescending(r=>Count(r[2])).ThenByDescending(r=>Rate(r[1]))
                .GroupBy(r=>String.Join(",",((object[])r[0]).Select(Id).OrderBy(id=>id,StringComparer.Ordinal)))
                .Select(group=>group.First()).ToArray();
            var alternate=choices.Skip(1).Where(r=>Count(r[2])>=3000)
                .OrderByDescending(r=>Rate(r[1])).ThenByDescending(r=>Count(r[2])).Take(1);
            return choices.Take(1).Concat(alternate).ToArray();
        }
        private static bool HasRate(object[] row)
        {
            return row!=null && row.Length>=2 && row[1] is int && Count(row[1])>0 &&
                (row[0] is decimal || row[0] is double || row[0] is int) && Rate(row[0])>=0 && Rate(row[0])<=1;
        }
        internal object[] Card(string hero, string id, int round, out bool fallback)
        {
            fallback = false;
            Map h = Hero(hero);
            if (h == null || string.IsNullOrEmpty(id)) return null;
            var rows = (Map)h["augments"];
            if (!rows.ContainsKey(id)) return null;
            var all = (object[])rows[id];
            if (round > 0 && round < all.Length && HasRate(all[round] as object[])) return (object[])all[round];
            fallback = round > 0;
            return all.Length>0 && HasRate(all[0] as object[]) ? (object[])all[0] : null;
        }
        // Rank the main numbers the player can see, not a pair, item, or a
        // hidden decimal. A reroll may temporarily leave just one readable card.
        internal bool[] BestCards(string hero,string[] ids,int round)
        {
            var best=new bool[ids.Length];
            bool skill=CardReader.IsPentakill(ids);
            var rates=new decimal?[ids.Length];
            int available=0;
            for(int i=0;i<ids.Length;i++){
                bool fallback;
                var row=skill?PentakillCard(hero,ids[i]):Card(hero,ids[i],round,out fallback);
                if(row==null)continue;
                rates[i]=DisplayPercent(row[0],skill?2:1);
                available++;
            }
            if(available<2)return best;
            decimal? high=rates.Max();
            for(int i=0;i<ids.Length;i++)best[i]=rates[i]==high;
            return best;
        }
        internal IEnumerable<string> Popular(string hero, int round)
        {
            var h = Hero(hero);
            if (h == null) return Enumerable.Empty<string>();
            return ((Map)h["augments"]).Keys.Select(id => {
                bool fallback;
                var row = Card(hero, id, round, out fallback);
                return new { id, row, fallback };
            }).Where(t => t.row != null && Count(t.row[1]) >= 1000)
              .OrderBy(t => t.fallback).ThenByDescending(t => Rate(t.row[0])).Select(t => t.id);
        }
    }

    internal sealed class OverlayArt : IDisposable
    {
        internal readonly OverlayData Data;
        private readonly Bitmap tiles;
        private readonly Dictionary<string,int> index;
        internal static readonly Color Gold = Color.FromArgb(243,205,120), Mint = Color.FromArgb(112,235,207),
            White = Color.FromArgb(240,244,249), Gray = Color.FromArgb(172,188,209), Dim = Color.FromArgb(133,153,178);
        private static readonly Color Border = Color.FromArgb(92,120,149);
        internal const int Width = 362, Height = 657, WaitingWidth = 308, WaitingHeight = 96;
        internal const int DestinyWidth=264;
        internal const int GameToolsY=439, GameBaseHeight=GameToolsY+72;
        private int DestinyHeight(string hero) { return 35+27*Math.Max(1,Data.DestinyItems(hero).Length); }
        internal int PanelHeight(string hero,OverlayOptions opt,bool lobby)
        {
            if(hero==null)return WaitingHeight;
            if(lobby)return 585;
            int count=opt.held==null?0:Math.Min(6,opt.held.Length);
            return GameBaseHeight+26*((count+1)/2)+(count>0 && opt.held.Contains(OverlayData.Destiny)?DestinyHeight(hero)+5:0);
        }

        internal OverlayArt(OverlayData data)
        {
            Data = data;
            var dir = Path.Combine(Program.SiteDirectory, "assets");
            tiles = new Bitmap(Path.Combine(dir, "overlay.png"));
            index = new JavaScriptSerializer().Deserialize<Dictionary<string,int>>(File.ReadAllText(Path.Combine(dir, "overlay.json")));
        }
        public void Dispose() { tiles.Dispose(); }
        internal static void Setup(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }
        internal static GraphicsPath Shape(float x,float y,float w,float h,float r)
        {
            float d=2*r;
            var path = new GraphicsPath();
            path.AddArc(x,y,d,d,180,90); path.AddArc(x+w-d,y,d,d,270,90);
            path.AddArc(x+w-d,y+h-d,d,d,0,90); path.AddArc(x,y+h-d,d,d,90,90);
            path.CloseFigure(); return path;
        }
        internal static void Box(Graphics g,float x,float y,float w,float h,float r,Color bg,Color stroke)
        {
            using (var path = Shape(x,y,w,h,r))
            using (var fill = new SolidBrush(bg))
            using (var edge = new Pen(stroke,1f))
            {
                g.FillPath(fill,path);
                if (stroke.A != 0) g.DrawPath(edge,path);
            }
        }
        internal static void Text(Graphics g,string text,float x,float y,float w,float h,float size,Color color,bool bold=false,int align=0)
        {
            using (var font=new Font("Microsoft YaHei UI",size,bold ? FontStyle.Bold : FontStyle.Regular,GraphicsUnit.Pixel))
            using (var brush=new SolidBrush(color))
            using (var fmt=new StringFormat { Alignment=(StringAlignment)align,LineAlignment=StringAlignment.Center,
                Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap })
                g.DrawString(text,font,brush,new RectangleF(x,y,w,h),fmt);
        }
        internal void Icon(Graphics g,string group,object id,float x,float y,float size,bool round=false)
        {
            int cell;
            if (!index.TryGetValue(group+"/"+id,out cell))
            {
                Box(g,x,y,size,size,4,Color.FromArgb(35,51,72),Border);
                Text(g,"·",x,y,size,size,13,White,true,1); return;
            }
            var state=g.Save();
            using (var clip=Shape(x,y,size,size,round?size/2:Math.Min(5,size/5))) g.SetClip(clip,CombineMode.Intersect);
            g.DrawImage(tiles,new RectangleF(x,y,size,size),new RectangleF(cell%24*52+1,cell/24*52+1,50,50),GraphicsUnit.Pixel);
            g.Restore(state);
        }
        private static void Line(Graphics g,int y)
        {
            using(var pen=new Pen(Color.FromArgb(92,103,129,157))) g.DrawLine(pen,14,y,Width-14,y);
        }
        private static Bitmap Tile(int w,int h,float scale,Action<Graphics> draw)
        {
            var bitmap = new Bitmap((int)Math.Ceiling(w*scale),(int)Math.Ceiling(h*scale), PixelFormat.Format32bppPArgb);
            using (var g=Graphics.FromImage(bitmap)) { Setup(g); g.ScaleTransform(scale,scale); draw(g); }
            return bitmap;
        }
        internal Bitmap Dock(string hero,float scale,string feedback=null)
        {
            int extra=string.IsNullOrEmpty(feedback)?0:137;
            return Tile(50+extra,50,scale,g=>{
                if(extra>0){
                    Box(g,1,8,129,34,9,Color.FromArgb(242,12,26,37),Color.FromArgb(58,124,122));
                    Text(g,feedback,3,8,125,34,13,Mint,true,1);
                    g.TranslateTransform(extra,0);
                }
                Box(g,1,1,48,48,13,Color.FromArgb(225,13,21,33),Gold);
                if (Data.Hero(hero)!=null) Icon(g,"heroes",hero,6,6,38,true);
                else Text(g,"潮",1,1,48,48,20,Mint,true,1);
                Box(g,37,37,10,10,5,Mint,Color.FromArgb(13,21,33));
            });
        }
        internal static Bitmap RescanTile(float scale)
        {
            return Tile(94,27,scale,g=>{
                Box(g,1,1,92,25,6,Color.FromArgb(19,56,61),Color.FromArgb(54,127,124));
                using(var pen=new Pen(Mint,1.5f)){
                    g.DrawArc(pen,11,8,11,11,-30,300);
                    g.DrawLines(pen,new[]{new Point(18,6),new Point(22,11),new Point(16,11)});
                }
                Text(g,"重新识别",25,0,62,27,13,Mint,true,1);
            });
        }
        internal static Bitmap MainTile(float scale)
        {
            return Tile(94,27,scale,g=>{
                Box(g,1,1,92,25,6,Color.FromArgb(19,56,61),Color.FromArgb(54,127,124));
                Text(g,"打开主界面",0,0,94,27,13,Mint,true,1);
            });
        }
        internal Bitmap Bench(string hero,bool big,float scale)
        {
            return WinRate(hero,big?134:80,big?42:36,big?26:24,scale);
        }
        internal Bitmap TeamBadge(string hero,Size client)
        {
            // The 86px portrait leaves 34px before the next row at 1080p.
            float scale=Math.Min(2f,Math.Min(client.Width/1920f,client.Height/1080f));
            return WinRate(hero,84,30,24,scale);
        }
        private Bitmap WinRate(string hero,int width,int height,int fontSize,float scale)
        {
            var h=Data.Hero(hero);
            // Draw digits on the final pixel grid, even for small lobby windows.
            int w=(int)Math.Round(width*scale), ht=(int)Math.Round(height*scale);
            int pixels=(int)Math.Round(fontSize*scale);
            return Tile(w,ht,1,g=>{
                Box(g,1,1,w-2,ht-2,Math.Min(6,ht/4),Color.FromArgb(9,18,29),Color.FromArgb(117,162,180));
                if(h==null)return;
                using(var font=new Font("Arial",pixels,FontStyle.Bold,GraphicsUnit.Pixel))
                using(var fmt=new StringFormat(StringFormat.GenericTypographic)){
                    fmt.Alignment=fmt.LineAlignment=StringAlignment.Center;
                    fmt.FormatFlags|=StringFormatFlags.NoWrap;
                    g.DrawString(OverlayData.Pct(h["win"]),font,Brushes.White,new RectangleF(0,0,w,ht),fmt);
                }
            });
        }
        // Keep the winning label inside the normal badge bounds so a new
        // winner never shifts the labels or covers more of the game icon.
        private static void LeadingRate(Graphics g,int height,string pct,string games,bool skill)
        {
            var ink=Color.FromArgb(38,24,5);
            int bar=skill?30:28;
            using(var shape=Shape(1.5f,1.5f,187,height-3,8))
            using(var shade=new SolidBrush(Color.FromArgb(254,35,26,14)))
            using(var band=new LinearGradientBrush(new Rectangle(0,0,190,bar),
                Color.FromArgb(255,238,144),Color.FromArgb(255,181,49),LinearGradientMode.Vertical))
            using(var edge=new Pen(Color.FromArgb(255,221,98),2.5f))
            using(var brush=new SolidBrush(ink)){
                g.FillPath(shade,shape);
                var saved=g.Save();
                g.SetClip(shape,CombineMode.Intersect);
                g.FillRectangle(band,0,0,190,bar);
                g.Restore(saved);
                g.DrawPath(edge,shape);
                // Vector crown remains legible without any font glyph fallback.
                saved=g.Save();
                g.TranslateTransform(9,bar/2-7);
                g.FillPolygon(brush,new[]{new Point(0,2),new Point(5,6),new Point(9,0),
                    new Point(13,6),new Point(18,2),new Point(16,12),new Point(2,12)});
                g.FillRectangle(brush,2,13,14,2);
                g.Restore(saved);
            }
            Text(g,pct,27,0,skill?88:79,bar,skill?20:22,ink,true,1);
            Text(g,games,skill?114:105,1,skill?69:78,bar-1,games.Length>=9?11:12,ink,true,1);
        }
        internal Bitmap Badge(string hero,string id,OverlayOptions opt,float scale,bool best=false)
        {
            bool fallback;
            object[] row=Data.Card(hero,id,opt.stage,out fallback);
            var h=Data.Hero(hero);
            string[] held=opt.held??new string[0];
            var pair=h==null?null:OverlayData.Rows(h,"pairs").Where(r=>
                (r[0].ToString()==id && held.Contains(r[1].ToString())) || (r[1].ToString()==id && held.Contains(r[0].ToString())))
                .OrderByDescending(r=>OverlayData.Count(r[3])).FirstOrDefault();
            int height=pair==null?51:73;
            return Tile(190,height,scale,g=>{
                if(!best || row==null)Box(g,1,1,188,height-2,8,Color.FromArgb(240,10,19,29),Color.FromArgb(123,181,183));
                if(row==null) { Text(g,"暂无统计",4,0,182,height,15,Gray,true,1);return; }
                string stage=opt.stage==0||fallback?"综合":"第 "+opt.stage+" 轮";
                string n=OverlayData.Short(row[1])+" 场";
                if(best)LeadingRate(g,height,OverlayData.Pct(row[0]),n,false);
                else {
                    Text(g,OverlayData.Pct(row[0]),8,1,94,29,20,Mint,true,1);
                    Text(g,n,98,4,85,24,12,White,false,1);
                }
                Text(g,stage+"  ·  "+Data.Aug(id),6,best?28:26,178,21,12,best?White:Gray,false,1);
                if(pair!=null) Text(g,"搭配 "+OverlayData.Pct(pair[2])+"  ·  "+OverlayData.Short(pair[3])+" 场",6,47,178,22,12,Gold,true,1);
            });
        }
        internal Bitmap PentakillBadge(string hero,string id,float scale,bool best=false)
        {
            string skill = CardReader.PentakillLabel(id);
            var row = Data.PentakillCard(hero,id);
            bool small = row!=null && row.Length==3 && (bool)row[2];
            return Tile(190,56,scale,g=>{
                if(!best || row==null)Box(g,1,1,188,54,8,Color.FromArgb(248,10,19,29),Color.FromArgb(193,158,90));
                if(row==null){
                    string status = Data.Hero(hero)==null ? "等待确认英雄" : "暂无专项统计";
                    Text(g,status,4,2,182,29,15,White,true,1);
                } else {
                    string pct = OverlayData.Pct(row[0],2);
                    int n = (int)row[1];
                    string games = (n<1000000 ? n.ToString("N0",CultureInfo.InvariantCulture) : OverlayData.Short(n))+" 场";
                    if(best)LeadingRate(g,56,pct,games,true);
                    else {
                        Text(g,pct,3,1,105,31,21,Mint,true,1);
                        Text(g,games,105,3,80,28,n>=100000 ? 12 : 14,White,true,1);
                    }
                }
                Text(g,small ? "小样本" : "国服综合",7,29,86,22,13,small?Gold:Gray,small,1);
                Text(g,skill,93,29,89,22,14,Gold,true,1);
            });
        }
        internal Bitmap DestinyHint(string hero,float scale)
        {
            int height=DestinyHeight(hero);
            return Tile(DestinyWidth,height,scale,g=>{
                Box(g,1,1,DestinyWidth-2,height-2,9,Color.FromArgb(244,13,22,34),Color.FromArgb(174,143,81));
                DrawDestiny(g,hero,0,DestinyWidth);
            });
        }
        private void DrawDestiny(Graphics g,string hero,int y,int width)
        {
            var rows=Data.DestinyItems(hero);
            Text(g,"命运之武器 · 首件",11,y+3,138,24,13,Gold,true);
            if(rows.Length==0) {
                Text(g,"该英雄暂无首件专项统计",11,y+27,width-22,26,12,Gray);
                return;
            }
            Text(g,"胜率",width-125,y+3,51,24,11,Gray,false,2);
            Text(g,"场次",width-73,y+3,62,24,11,Gray,false,2);
            y+=28;
            foreach(var row in rows) {
                string item=OverlayData.Id(row[0]);
                Icon(g,"items",item,11,y+2,21);
                Text(g,Data.Items[item].ToString(),37,y,width-162,25,12,White);
                Text(g,(OverlayData.Rate(row[1])*100).ToString("0.00",CultureInfo.InvariantCulture)+"%",
                     width-130,y,56,25,12,Mint,true,2);
                Text(g,OverlayData.Count(row[2]).ToString("N0",CultureInfo.InvariantCulture),width-73,y,62,25,12,Gray,false,2);
                y+=27;
            }
        }
        private void Equipment(Graphics g,int y,string label,IEnumerable<object[]> rows,bool sublabel=false)
        {
            Text(g,label,14,y,73,27,sublabel?11:12,sublabel?Dim:Gray,!sublabel);
            int i=0;
            foreach(var r in rows.Take(4)) {
                int x=86+i++*67;
                Icon(g,"items",r[0],x,y+3,21);
                Text(g,OverlayData.Pct(r[1]),x+22,y,44,27,11,White);
            }
            if(i==0) Text(g,"暂无记录",86,y,150,27,12,Dim);
        }
        private void StarterRow(Graphics g,int y,string label,object[] row)
        {
            Text(g,label,14,y,74,27,12,Gray,true);
            if(row==null) {
                Text(g,"暂无其他满 3,000 场的组合",86,y,250,27,12,Dim);
                return;
            }
            var ids=(object[])row[0];
            int size=Math.Min(22,110/ids.Length-2);
            int x=87;
            foreach(var id in ids){ Icon(g,"items",id,x,y+(27-size)/2,size);x+=size+2; }
            Text(g,OverlayData.Pct(row[1]),197,y,65,27,13,Mint,true,1);
            Text(g,OverlayData.Short(row[2])+" 场",255,y,91,27,12,Gray,false,2);
        }
        internal Bitmap Panel(string hero,OverlayOptions opt,float scale,bool lobby=false,string heroFeedback=null)
        {
            var h=Data.Hero(hero);
            if(h==null) return Tile(WaitingWidth,WaitingHeight,scale,g=>{
                Box(g,1,1,WaitingWidth-2,WaitingHeight-2,11,Color.FromArgb(242,14,22,33),Border);
                Text(g,heroFeedback??"等待确认本局英雄",14,11,280,28,16,Gold,true);
                if(lobby)Text(g,"选好英雄后点击右侧按钮",14,51,184,27,13,Gray);
            });
            int height=PanelHeight(hero,opt,lobby);
            return Tile(Width,height,scale,g=>{
                int alpha=opt.opacity==0?146:opt.opacity==2?255:221;
                Box(g,1,1,Width-2,height-2,12,Color.FromArgb(alpha,16,19,27),Color.FromArgb(160,119,136,160));
                Icon(g,"heroes",hero,15,14,48,true);
                Text(g,h["name"].ToString(),72,10,145,26,17,Gold,true);
                Text(g,h["tier"]+"  ·  第 "+h["rank"]+"/"+Data.Heroes.Count,215,10,131,26,13,Gold,true,2);
                Text(g,h["title"]+"  ·  出场 "+OverlayData.Pct(h["pick"]),72,34,198,23,12,Gray);
                Text(g,OverlayData.Pct(h["win"]),264,33,83,25,16,Mint,true,2);
                Line(g,73);
                Text(g,"召唤师技能",14,80,76,28,12,Gray,true);
                var spells=OverlayData.Rows(h,"spells").OrderByDescending(t=>OverlayData.Count(t[2])).ToList();
                var chosen=spells.Where(r=>r.Length>3 && OverlayData.Rate(r[3])>=.03 && OverlayData.Count(r[2])>=1000).Take(2).ToList();
                if(chosen.Count==0 && spells.Count>0) chosen.Add(spells[0]);
                int sx=92;
                foreach(var group in chosen){
                    foreach(var id in (object[])group[0]) {Icon(g,"spells",id,sx,83,22); sx+=24;}
                    Text(g,OverlayData.Pct(group[1]),sx+3,80,65,28,13,White);sx+=78;
                }
                if(sx==92) Text(g,"本批次暂无记录",92,80,220,28,12,Dim);
                Equipment(g,114,"常出装备",OverlayData.CommonEquipment(h));
                var top=OverlayData.TopEquipment(h);
                Equipment(g,145,"高胜率装备",top);
                if(!lobby && top.Length>4) Equipment(g,174,"≥ 1 万场",top.Skip(4),true);
                int offset=lobby?0:29;
                Line(g,181+offset);
                Text(g,"核心三件",14,189+offset,74,26,12,Gray,true);
                int y=190+offset;
                foreach(var route in OverlayData.Rows(h,"builds").OrderByDescending(r=>OverlayData.Count(r[2])).Take(3)){
                    int x=88;
                    foreach(var id in (object[])route[0]){ Icon(g,"items",id,x,y,24); if(x<164) Text(g,"›",x+25,y,13,24,14,Dim,false,1); x+=38; }
                    Text(g,OverlayData.Pct(route[1]),197,y,65,25,13,Mint,true,1);
                    Text(g,OverlayData.Short(route[2])+" 场",255,y,91,25,12,Gray,false,2);
                    y+=29;
                }
                Equipment(g,280+offset,"高胜率鞋子",OverlayData.TopBoots(h));
                var starters=OverlayData.StarterChoices(h);
                if(starters.Length==0) {
                    Text(g,"出门装",14,311+offset,74,27,12,Gray,true);
                    Text(g,"本批次暂无记录",88,311+offset,180,27,12,Dim);
                } else if(lobby) {
                    Text(g,"出门装",14,311,74,27,12,Gray,true);
                    int x=87;
                    foreach(var id in (object[])starters[0][0]) {Icon(g,"items",id,x,313,22);x+=25;}
                    Text(g,OverlayData.Pct(starters[0][1]),x+3,311,66,27,13,White);
                } else {
                    StarterRow(g,311+offset,"常用出门",starters[0]);
                    StarterRow(g,340+offset,"备选出门",starters.ElementAtOrDefault(1));
                }
                if(!lobby)offset+=29;
                Text(g,"技能加点",14,342+offset,74,27,12,Gray,true);
                var skills=OverlayData.Rows(h,"skills").OrderByDescending(r=>OverlayData.Count(r[3])>=1000).ThenByDescending(r=>OverlayData.Rate(r[2])).FirstOrDefault();
                if(skills!=null) {
                    Text(g,"主 "+skills[0]+"   ›   副 "+skills[1],86,341+offset,111,27,14,Gold,true);
                    Text(g,OverlayData.Pct(skills[2]),197,341+offset,65,27,13,Mint,true,1);
                    Text(g,OverlayData.Short(skills[3])+" 场",255,341+offset,91,27,12,Gray,false,2);
                }
                Line(g,377+offset);
                if(lobby){
                    Text(g,"本局英雄",14,385,78,24,13,White,true);
                    Text(g,heroFeedback??(opt.manual?"已手动锁定":"换英雄后可重新识别"),94,385,157,24,12,Gray);
                    Line(g,415);
                    Text(g,"海克斯胜率",14,423,87,24,13,White,true);
                    Text(g,opt.stage>0?"第 "+opt.stage+" 轮 · 缺失看综合":"综合 · 全分段",100,423,146,24,11,Gray);
                    y=452;
                    foreach(var id in Data.Popular(hero,opt.stage).Take(3)){
                        bool fallback; var stat=Data.Card(hero,id,opt.stage,out fallback);
                        Icon(g,"augments",id,15,y,22);
                        Text(g,Data.Aug(id)+(fallback?" · 综合":""),44,y,157,22,12,White);
                        Text(g,OverlayData.Pct(stat[0]),197,y,65,22,13,Mint,true,1);
                        Text(g,OverlayData.Short(stat[1])+" 场",255,y,91,22,12,Gray,false,2);
                        y+=27;
                    }
                } else {
                    var held=(opt.held??new string[0]).Take(6).ToArray();
                    Text(g,"本局已拿符文",14,GameToolsY,88,27,13,White,true);
                    Text(g,held.Length+" / 6",103,GameToolsY,48,27,12,Mint,true);
                    if(!opt.cards)Text(g,"选牌标注已关",154,GameToolsY,94,27,11,Dim,false,1);
                    if(Data.SupplementDay==null) {
                        string note=!Data.IconsCurrent || !opt.cards || !opt.enabled?"可手动补记":
                            held.Length==6?"已记满":"悬停图标可补记";
                        Text(g,note,250,height-35,96,26,11,Gray,false,2);
                    }
                    for(int i=0;i<held.Length;i++){
                        int tx=15+(i%2)*170,ty=GameToolsY+29+(i/2)*26;
                        Icon(g,"augments",held[i],tx,ty,21);
                        Text(g,Data.Aug(held[i]),tx+26,ty,141,21,12,White);
                    }
                    if(held.Contains(OverlayData.Destiny)){
                        int destinyTop=height-40-DestinyHeight(hero);
                        Line(g,destinyTop-3);
                        DrawDestiny(g,hero,destinyTop,Width);
                    }
                }
                Line(g,height-40);
                Text(g,Data.Patch+"  ·  "+Data.Day+"  ·  "+OverlayData.Short(Data.Games)+" 局",14,height-35,235,26,11,Gray);
                if(Data.SupplementDay!=null)
                    Text(g,"召唤/出门 "+Data.SupplementDay.Substring(5),226,height-35,120,26,11,Dim,true,2);
            });
        }
    }
}
