using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Tide;
class EndToEnd {
    static Dictionary<string,int> cells;
    static Bitmap atlas;
    static Dictionary<string,string> names;
        static Bitmap Scene(Size screen, string[] ids)
    {
        var band = CardReader.Band(screen);
        var bmp = new Bitmap(band.Width, band.Height);
        using (var gr = Graphics.FromImage(bmp))
        using (var font = new Font("Microsoft YaHei", (float)(26 * screen.Height / 1080.0),FontStyle.Bold, GraphicsUnit.Pixel))
        using (var fg = new SolidBrush(Color.FromArgb(245,235,205)))
        using (var bg = new SolidBrush(Color.FromArgb(45,38,70)))
        using (var edge = new Pen(Color.FromArgb(210,180,70), (float)(screen.Height/360.0)))
        using (var format = new StringFormat())
        {
            gr.Clear(Color.FromArgb(40,75,50));
            gr.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            format.Alignment = StringAlignment.Center;
            format.LineAlignment = StringAlignment.Center;
            for(int i=0; i<ids.Length; ++i)
            {
                if (ids[i]=="") continue;
                int cx = screen.Width/2 + (int)Math.Round((i - (ids.Length-1)*.5)*369*screen.Height/1080.0)-band.X;
                int rx = (int)(125.0 * screen.Height/1080.0);
                gr.FillRectangle(bg, cx-rx, 0, rx*2, bmp.Height);
                gr.DrawRectangle(edge, cx-rx, -5, rx*2, bmp.Height+10);
                gr.DrawString(names[ids[i]], font, fg, cx, (float)(.41*screen.Height - band.Y), format);
            }
        }
        return bmp;
    }
    static void Stamp(Bitmap img,string id,int x,int y,int size,int opacity=255){
        int index=cells["augments/"+id];
        using(var g=Graphics.FromImage(img)){
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            g.DrawImage(atlas,new Rectangle(x,y,size,size),index%24*52+1,index/24*52+1,50,50,GraphicsUnit.Pixel);
            if(opacity<255) using(var b=new SolidBrush(Color.FromArgb(255-opacity,30,30,30))) g.FillRectangle(b,x,y,size,size);
        }
    }
    static Bitmap Canvas(Size size,bool noise=false){
        var roi=HeldIconReader.Area(size);
        var bmp=new Bitmap(roi.Width,roi.Height);
        using(var g=Graphics.FromImage(bmp)) g.Clear(Color.FromArgb(28,35,40));
        if(noise){
            Random gen=new Random(129);
            using(var g=Graphics.FromImage(bmp))for(int i=0;i<120;i++){
                int c=gen.Next(45,225);
                using(var brush=new SolidBrush(Color.FromArgb(c,c,c)))g.FillRectangle(brush,gen.Next(bmp.Width),gen.Next(bmp.Height),gen.Next(3,18),gen.Next(2,10));
            }
        }
        return bmp;
    }

    static void CheckFastPick(string root, HeldIconReader icons)
    {
        var screen=new Size(1920,1080);
        var roi=HeldIconReader.Area(screen);
        var empty=new string[0];
        foreach(var cards in new[]{new[]{"2083","1068","1029"},new[]{"2083","1068","1029","3018"}})
        using(var band=Scene(screen,cards))
        using(var hud=Canvas(screen)){
            byte[] before=null;
            int calls=0;
            var reader=new CardReader(names,(sheet,count,timeout)=>{
                if(before==null)throw new Exception("OCR started before HUD reference");
                // The player's pick completes while Windows is reading the titles.
                if(++calls==1)Stamp(hud,"2083",512-roi.X,982-roi.Y,41);
                return cards.Select(id=>names[id]).ToArray();
            });
            var raw=reader.Read(band,screen,true,null,false,false,()=>before=HeldIconReader.Baseline(hud,screen));
            if(!raw.SequenceEqual(cards))throw new Exception("Incorrect fast-pick fixture");
            reader.Read(band,screen,true,null,false,false,()=>{throw new Exception("Cached frame was recaptured");});
            var blank=new string[cards.Length];
            var t=new HeldTracker();
            t.Observe(blank,0,100,empty,raw,raw);
            t.Observe(blank,1,400,empty,raw,empty);
            if(t.Pending)throw new Exception("One missing frame armed a pick");
            t.Observe(empty,2,700,empty,raw,empty);
            var choice=t.Due(1000);
            if(!choice.SequenceEqual(cards))throw new Exception("Lost a fast pick");
            string result=icons.MatchNew(hud,screen,choice,empty,before);
            if(result!="2083" || t.Verify(result,1000)!=null ||
               t.Verify(icons.MatchNew(hud,screen,t.Due(1500),empty,before),1500)!="2083")
                throw new Exception("Fast choice must still require two HUD matches");
            if(icons.MatchNew(hud,screen,choice,empty,HeldIconReader.Baseline(hud,screen))!=null)
                throw new Exception("Unchanged HUD must not supply a pick");
            foreach(var invalid in new[]{null,blank,cards.Reverse().ToArray()}){
                t.Clear();
                t.Observe(blank,0,100,empty,raw,invalid);
                t.Observe(blank,1,400,empty,raw,empty);
                t.Observe(empty,2,700,empty,raw,empty);
                if(t.Pending)throw new Exception("Missing or contradictory fast offer");
            }
            t.Observe(blank,0,100,empty,raw,raw);
            t.Observe(blank,1,400,empty,raw,empty);
            t.Observe(empty,2,700,empty,null,empty);
            if(t.Pending)throw new Exception("Fast choice survived lost HUD reference");

            // The picked title can vanish first, one scan after the only full OCR.
            // Run late in the match to distinguish offer age from process uptime.
            var fading=(string[])raw.Clone();
            fading[0]="";
            Func<long,string[],string[],string[]> closeFast=(at,reference,observed)=>{
                var tracker=new HeldTracker();
                tracker.Observe(blank,0,10000,empty,raw,raw);
                tracker.Observe(fading,0,at,empty,reference,observed);
                tracker.Observe(fading,1,at+250,empty,reference,empty);
                tracker.Observe(empty,2,at+500,empty,reference,empty);
                return tracker.Due(at+750);
            };
            if(!closeFast(10250,raw,fading).SequenceEqual(raw))
                throw new Exception("Lost a fast pick when its title faded first");
            if(!closeFast(10801,raw,fading).SequenceEqual(raw.Skip(1)))
                throw new Exception("A stale fade retained the vanished title");
            var rerolled=(string[])raw.Clone();
            rerolled[0]="1004";
            if(!closeFast(10250,rerolled,rerolled).SequenceEqual(rerolled))
                throw new Exception("Reroll retained a stale fast pick");
            Console.WriteLine("PASS fast pick in "+cards.Length+" cards, pre-OCR HUD and double verification");
        }
    }

    static void CheckTracker()
    {
        string[] full={"A","B","C"}, empty=new string[0], fading={"A","",""};
        Func<string[],string[],long,HeldTracker> close=(last,reference,time)=>{
            var tracker=new HeldTracker();
            tracker.Observe(full,0,1000,empty,full);
            tracker.Observe(last,0,time,empty,reference);
            tracker.Observe(empty,1,time+250,empty,reference);
            tracker.Observe(empty,2,time+500,empty,reference);
            return tracker;
        };
        var t=close(fading,full,1300);
        if(!t.Due(2000).SequenceEqual(full))throw new Exception("Lost full offer during fade");
        if(close(fading,null,1300).Pending || close(fading,full,2500).Pending ||
           close(new[]{"","A",""},full,1300).Pending || close(new[]{"D","",""},full,1300).Pending)
            throw new Exception("Preserved unverified or changed offer");
        if(!close(new[]{"D","","C"},full,1300).Due(2000).SequenceEqual(new[]{"D","C"}))
            throw new Exception("Reroll should replace stale IDs");
        if(t.Verify(null,2000)!=null || t.Verify(null,2700)!=null || t.Verify(null,4100)!=null ||
           t.Verify("C",5500)!=null || t.Verify("C",5900)!="C" || t.Pending)
            throw new Exception("Late HUD confirmation failed");
        t=close(fading,full,1300);
        foreach(long at in new long[]{2000,2700,4100,5500,5900})
            if(t.Verify(at==5500?"C":null,at)!=null)throw new Exception("Single hit must never count");
        if(t.Pending)throw new Exception("Unbounded HUD retries");
        t=close(fading,full,1300);
        if(t.Verify("A",2000)!=null || t.Verify("A",11000)!=null || t.Pending)
            throw new Exception("Expired offer revived");
        Console.WriteLine("PASS fading, changed, expired and late HUD confirmations");
    }

    [MTAThread]
    static int Main(string[] args) {
        CheckTracker();
        string root=Path.GetFullPath(args[0]);
        var js=new JavaScriptSerializer{MaxJsonLength=33554432};
        Map stats=(Map)js.DeserializeObject(File.ReadAllText(root+"/data/stats.json"));
        Map aug=(Map)stats["augments"];
        names=aug.ToDictionary(x=>x.Key,x=>(string)((Map)x.Value)["name"]);
        cells=js.Deserialize<Dictionary<string,int>>(File.ReadAllText(root+"/assets/overlay.json"));
        atlas=new Bitmap(root+"/assets/overlay.png");
        var reader=new CardReader(names);
        var held=new HeldIconReader(root);
        CheckFastPick(root,held);
        var random=new Random(1394);
        var groups=aug.Keys.GroupBy(id=>(string)((Map)aug[id])["rarity"]).Select(g=>g.OrderBy(v=>random.Next()).ToArray()).ToList();
        string[] empty=new string[0];
        int wrong=0;
        foreach(bool noisy in new[]{false,true})foreach(int h in new[]{1080,720,1440}){
            int total=0,titles=0,good=0,missed=0,bad=0,falsePositives=0;
            var size=new Size(h*16/9,h);
            using(var bg=Canvas(size,noisy)){
                byte[] before=HeldIconReader.Baseline(bg,size);
                if(before==null)throw new Exception("No baseline");
                foreach(string[] group in groups) for(int j=0;j<group.Length;j+=3){
                    var cards=new[]{group[j],group[(j+1)%group.Length],group[(j+2)%group.Length]};
                    string[] ids;
                    using(var screen=Scene(size,cards)){
                        var first=reader.Read(screen,size);
                        ids=reader.Read(screen,size);
                        if(first.Count(id=>!String.IsNullOrEmpty(id))>=2 && !first.SequenceEqual(ids))
                            throw new Exception("Replaced a valid offer");
                        if(!ids.SequenceEqual(reader.Read(screen,size)))throw new Exception("Unstable after retry");
                        for(int k=0;k<ids.Length;k++)
                            if(!String.IsNullOrEmpty(ids[k]) && (k>=cards.Length || cards[k]!=ids[k])){
                                Console.Error.WriteLine("Unexpected title at {0}p: expected {1}, got {2}",h,
                                    String.Join(",",cards),String.Join(",",ids));
                                return 1;
                            }
                    }
                    bool complete=ids.Length==3 && ids.All(id=>!String.IsNullOrEmpty(id));
                    for(int i=0;i<3 && j+i<group.Length;i++){
                        ++total;
                        if(ids.Length>i && ids[i]==cards[i]) ++titles;
                        var t=new HeldTracker();
                        t.Observe(ids,0,0,empty); t.Observe(ids,1,250,empty);t.Observe(empty,2,550,empty);
                        string[] candidates=t.Due(790);string result=null;
                        if(candidates.Length>0){
                            Func<Bitmap,string> match=image=>complete?held.MatchNew(image,size,candidates,empty,before):held.Match(image,size,candidates);
                            if(match(bg)!=null)++falsePositives;
                            using(var after=(Bitmap)bg.Clone()){
                                int side=h/30;
                                int x=side+(total%11)*side*3/2, y=side+(total%3)*side*3/2;
                                Stamp(after,cards[i],x,y,side);
                                if(t.Verify(match(after),790)!=null)throw new Exception("First observation counted");
                                result=t.Verify(match(after),1550);
                            }
                        }
                        if(result==null)++missed;else if(result==cards[i])++good;else ++bad;
                    }
                }
            }
            wrong+=bad+falsePositives;
            Console.WriteLine("{0}p total={1} titles={2} held={3} blank={4} wrong={5} unchanged_false_positive={6} noise={7}",h,total,titles,good,missed,bad,falsePositives,noisy);
        }
        atlas.Dispose();return wrong;
    }
}
