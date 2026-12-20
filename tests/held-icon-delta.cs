using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using Tide;

class HeldIconDelta
{
    static Dictionary<string,int> cells;
    static Bitmap atlas;
    static void Stamp(Bitmap img,string id,int x,int y,int size,int opacity=255){
        int index=cells["augments/"+id];
        using(var g=Graphics.FromImage(img)){
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            g.DrawImage(atlas,new Rectangle(x,y,size,size),index%24*52+1,index/24*52+1,50,50,GraphicsUnit.Pixel);
            if(opacity<255) using(var b=new SolidBrush(Color.FromArgb(255-opacity,30,30,30))) g.FillRectangle(b,x,y,size,size);
        }
    }
    static Bitmap Canvas(Size size){
        var roi=HeldIconReader.Area(size);
        var bmp=new Bitmap(roi.Width,roi.Height);
        using(var g=Graphics.FromImage(bmp)) g.Clear(Color.FromArgb(28,35,40));
        return bmp;
    }
    static void Box(Bitmap bmp, int x, int y, int w, int h, int c) {
        using (var g = Graphics.FromImage(bmp))
        using (var b = new SolidBrush(Color.FromArgb(c,c,c))) g.FillRectangle(b, x, y, w, h);
    }
    static int passed;
    static void Check(bool ok, string label)
    {
        if (!ok) { Console.Error.WriteLine("FAIL "+label); Environment.Exit(1); }
        ++passed;
    }

    static void PressedOffers(HeldIconReader reader,string[] ids)
    {
        string[] empty=new string[0];
        foreach(int h in new[]{720,1080,1440}){
            Size size=new Size(h*16/9,h);
            double unit=h/1080.0;
            int side=(int)Math.Round(41*unit);
            var area=HeldIconReader.Area(size);
            using(var bg=Canvas(size)){
                byte[] before=HeldIconReader.Baseline(bg,size);
                int changed=0,confirmed=0;
                for(int i=0;i<ids.Length;i++){
                    int count=3+i%2,at=(i/2)%count,cell=i%6;
                    var choice=Enumerable.Range(0,count).Select(j=>ids[(i+j+ids.Length-at)%ids.Length]).ToArray();
                    var press=new OfferPress();
                    var tracker=new HeldTracker();
                    var blank=new string[count];
                    int x=(int)Math.Round(size.Width*.5+(at-(count-1)*.5)*h*.342);
                    Check(press.Watch(blank,0,100,choice,choice),"first verified frame");
                    tracker.Observe(blank,0,100,empty,choice,choice);
                    press.Sample(false,0,0,size.Width,h,105);
                    press.Sample(true,x,h/2,size.Width,h,130);
                    Check(press.For(choice,155)==null,"click before close");
                    press.Watch(blank,1,200);tracker.Observe(blank,1,200,empty,choice,empty);
                    press.Watch(empty,2,330);tracker.Observe(empty,2,330,empty,choice,empty);
                    string[] due=tracker.Due(500);
                    string pick=press.For(due,500);
                    Check(pick==ids[i],"wrong fast pick "+ids[i]);
                    using(var after=(Bitmap)bg.Clone()){
                        int left=(int)Math.Round(size.Width*.5-428*unit)+(int)Math.Round(46*unit*(cell%3))-area.Left-side/2;
                        int top=(int)Math.Round(1002*unit)+(int)Math.Round(46*unit*(cell/3))-area.Top-side/2;
                        Stamp(after,pick,left,top,side,195);
                        int slot;ulong ink;
                        var id=reader.MatchOffer(after,size,due,empty,before,pick,out slot,out ink);
                        Check(id==pick && (slot<0 || slot==cell),"bad first reading "+h+"/"+pick);
                        if(slot>=0)changed++;
                        Check(tracker.Verify(id,500,slot,ink)==null,"single sample recorded");
                        id=reader.MatchOffer(after,size,tracker.Due(680),empty,before,press.For(due,680),out slot,out ink);
                        Check(tracker.Verify(id,680,slot,ink)==pick && !tracker.Pending,"confirmation "+h+"/"+pick);
                        confirmed++;
                    }
                }
                Console.WriteLine("{0}p fast picks confirmed={1}, new cell={2}, strict icon fallback={3}",h,confirmed,changed,confirmed-changed);
            }
        }
    }

    static void PressSafety(HeldIconReader reader)
    {
        var screen=new Size(1920,1080);
        var roi=HeldIconReader.Area(screen);
        int x=512-roi.X,y=982-roi.Y;
        string[] cards={"1038","2083","3018"},empty=new string[0];
        using(var bg=Canvas(screen))
        using(var after=Canvas(screen)){
            int slot;ulong ink;
            var before=HeldIconReader.Baseline(bg,screen);
            // A deliberately different shape has no usable atlas match.
            // It must still require the selected card and a stable new cell.
            Box(after,x+6,y+6,7,28,160);
            Box(after,x+6,y+6,25,5,160);
            Box(after,x+21,y+16,6,17,160);
            Check(reader.MatchNew(after,screen,cards,empty,before)==null,"unknown glyph without press");
            Check(reader.MatchOffer(after,screen,cards,empty,before,"1038",out slot,out ink)=="1038" &&
                  slot==0 && ink!=0,"new glyph with different art");
            var tracker=new HeldTracker();
            tracker.Observe(cards,0,100,empty);tracker.Observe(cards,1,200,empty);tracker.Observe(empty,2,350,empty);
            Check(tracker.Verify("1038",500,0,ink)==null && tracker.Verify("1038",650,1,ink)==null &&
                  tracker.Verify("1038",800,1,~ink)==null,"changed slot or unstable animation");
            Check(tracker.Verify("1038",950,1,~ink)=="1038","stable subsequent evidence");
            Stamp(after,"1038",x+46,y,41);
            Check(reader.MatchOffer(after,screen,cards,empty,before,"1038",out slot,out ink)==null && slot<0,
                  "two additions must not resolve shared glyph");
            using(var light=Canvas(screen)){
                Box(light,x+9,y+7,21,26,173);
                Check(reader.MatchNew(light,screen,cards,empty,before,"1038")==null,"solid panel");
                Box(light,0,0,light.Width,light.Height,76);
                Check(reader.MatchNew(light,screen,cards,empty,before,"1038")==null,"whole HUD brightened");
            }
            Stamp(bg,"2083",x,y,41);
            before=HeldIconReader.Baseline(bg,screen);
            using(var moved=Canvas(screen)){
                Stamp(moved,"1038",x+46,y,41);
                Check(reader.MatchNew(moved,screen,cards,empty,before,"1038")==null,"moved old cell");
                Stamp(moved,"2083",x,y,41);
                Check(reader.MatchOffer(moved,screen,new[]{"1038","3018","3132"},new[]{"2083"},before,"1038",out slot,out ink)=="1038"
                      && slot==1,"same art on an existing pick and a new pick");
            }
        }
        var press=new OfferPress();
        press.Watch(cards,0,100);
        press.Sample(false,0,0,1920,1080,110);
        press.Sample(true,590,415,1920,1080,155);
        var rerolled=new[]{"1038","2083","3132"};
        press.Watch(new[]{"1038","2083",""},0,200,rerolled,rerolled);
        press.Watch(empty,1,350);
        Check(press.For(cards,600)==null && press.For(rerolled,600)==null,"click crossed a reroll");
        Console.WriteLine("PASS new art, existing twin, unstable, moved, bright, solid and rerolled cells");
    }

    static void Main(string[] args)
    {
        string root = args[0];
        cells = new JavaScriptSerializer().Deserialize<Dictionary<string,int>>(File.ReadAllText(root+"/assets/overlay.json"));
        atlas = new Bitmap(root+"/assets/overlay.png");
        var reader = new HeldIconReader(root);
        string[] empty = new string[0];
        string[] offer = {"3018","3132","3081"};
        string[] shared = {"1018","1149","3081"};
        foreach (int h in new[] {720,1080,1440})
        {
            var size = new Size(h * 16 / 9, h);
            int side = h / 30;
            using (var bg = Canvas(size))
            {
                // A small, stationary solid HUD bar can weakly match a different-sized glyph.
                Box(bg, 80, 30, 6, 8, 179);
                // Another bar crosses the upper left corner of the new glyph.
                Box(bg, 200, 90, side / 3, side / 4, 179);
                var before = HeldIconReader.Baseline(bg, size);
                Check(reader.MatchNew(bg, size, offer, empty, before) == null, "unchanged HUD");
                using (var after = (Bitmap)bg.Clone())
                {
                    Stamp(after, "1384", 200, 90, side);
                    Check(reader.MatchNew(after, size, new[]{"1072","3118","1384"}, empty, before) == "1384",
                          "donation in verified offer at " + h);
                    Check(reader.MatchNew(after, size, new[]{"1072","2127","1384"}, empty, before) == null,
                          "donation with identical artwork in same offer at " + h);
                }
                using (var after = (Bitmap)bg.Clone())
                {
                    Stamp(after, "3018", 200, 90, side);
                    Check(reader.MatchNew(after, size, offer, empty, before) == "3018", "new glyph over bar at " + h);
                    Check(reader.MatchNew(after, size, offer, new[]{"3018"}, before) == null, "already held");
                    Check(reader.MatchNew(after, size, shared, empty, before) == null, "absent from offer");
                    Check(reader.MatchNew(after, size, offer, empty, null) == null, "missing baseline");
                    Stamp(after, "3132", 330, 90, side);
                    Check(reader.MatchNew(after, size, offer, empty, before) == null, "conflicting additions");
                }
                using (var after = (Bitmap)bg.Clone())
                {
                    Stamp(after, "1018", 200, 90, side);
                    Check(reader.MatchNew(after, size, shared, empty, before) == null, "shared glyph");
                }
                using (var after = (Bitmap)bg.Clone())
                {
                    Stamp(after, "3081", 200, 90, side);
                    Check(reader.MatchNew(after, size, shared, empty, before) == "3081", "unrelated shared glyphs");
                    Stamp(after, "3081", 330, 90, side);
                    Check(reader.MatchNew(after, size, shared, empty, before) == null, "same glyph twice");
                }
                using (var after = (Bitmap)bg.Clone())
                {
                    Box(after, 330, 90, side, side, 210);
                    Check(reader.MatchNew(after, size, offer, empty, before) == null, "new panel only");
                }
            }
            using (var bg = Canvas(size))
            using (var after = Canvas(size))
            {
                Stamp(bg, "3018", 80, 30, side, 135);
                var before = HeldIconReader.Baseline(bg, size);
                Stamp(after, "3018", 200, 90, side);
                Check(reader.MatchNew(after, size, offer, empty, before) == null, "old dimmed glyph moved");
                Stamp(bg, "3018", 80, 30, side);
                Check(reader.MatchNew(bg, size, offer, empty, before) == null, "same glyph brightened");
            }
        }
        // A map skill and an earlier shared glyph already occupy two cells.
        // Closing the panel alone is not evidence. A new glyph can be unique
        // within the current offer even when other rounds use the same icon.
        var game = new Size(1920,1080);
        using (var bg = Canvas(game))
        {
            var roi = HeldIconReader.Area(game);
            Stamp(bg,"3170",512-roi.X,982-roi.Y,41);
            Stamp(bg,"2043",558-roi.X,982-roi.Y,41);
            var before = HeldIconReader.Baseline(bg,game);
            string[] cards = {"1403","1068","1311"};
            Check(reader.MatchNew(bg,game,cards,empty,before)==null,"minimized offer over existing picks");
            foreach(string id in cards)
                using(var after=(Bitmap)bg.Clone())
                {
                    Stamp(after,id,512-roi.X,1028-roi.Y,41);
                    Check(reader.MatchNew(after,game,cards,empty,before)==id,"confirmed gold card "+id);
                }
        }
        // Busy scenery changes outside the grid, then the portrait rim
        // covers part of the third cell. Both picks need their own offer.
        using(var bg=Canvas(game))
        using(var second=Canvas(game))
        {
            var roi=HeldIconReader.Area(game);
            int x=512-roi.X,y=982-roi.Y;
            Stamp(bg,"3081",x,y,41);
            Stamp(bg,"2083",427-roi.X,913-roi.Y,19,155);
            Stamp(second,"3081",x,y,41);
            Stamp(second,"2083",x+46,y,41);
            var baseline=HeldIconReader.Baseline(bg,game);
            var first=new[]{"3081"};
            var cards=new[]{"2083","1068","1029"};
            Check(reader.MatchNew(second,game,cards,first,baseline)=="2083","second cell over changing scenery");
            Check(reader.MatchNew(second,game,new[]{"2083","1038","1029"},first,baseline)==null,"same glyph twice in offer");
            var two=new[]{"3081","2083"};
            var third=new[]{"1116","3131","1384"};
            baseline=HeldIconReader.Baseline(second,game);
            using(var after=(Bitmap)second.Clone())
            {
                for(int row=20;row<41;row++)
                    Box(after,x+92+39-(row-20)/3,y+row,2+(row-20)/3,1,170);
                Check(reader.MatchNew(after,game,third,two,baseline)==null,"portrait rim alone");
                Stamp(after,"3131",x+92,y,41);
                for(int row=20;row<41;row++)
                    Box(after,x+92+39-(row-20)/3,y+row,2+(row-20)/3,1,170);
                Check(reader.MatchNew(after,game,third,two,baseline)=="3131","third cell by portrait");
                Check(reader.MatchNew(after,game,new[]{"1041","3131","1384"},two,baseline)==null,"identical third cell alternatives");
                Check(reader.MatchNew(after,game,third,two,HeldIconReader.Baseline(after,game))==null,"unchanged third cell");
            }
            using(var missing=Canvas(game))
            {
                Stamp(missing,"3081",x,y,41);
                var oneSlot=HeldIconReader.Baseline(missing,game);
                Stamp(missing,"3131",x+92,y,41);
                Check(reader.MatchNew(missing,game,third,two,oneSlot)==null,"unrelated steady slot cannot explain missing lookalike");
                Check(reader.MatchNew(missing,game,third,first,oneSlot)=="3131","third cell without similar held glyph");
            }
            foreach(int shift in new[]{4,5,8,12,15,30})
            using(var old=Canvas(game))
            using(var moved=Canvas(game))
            {
                Stamp(old,"3018",x+shift,y,41);
                Stamp(moved,"3018",x+46,y,41);
                Check(reader.MatchNew(moved,game,offer,empty,HeldIconReader.Baseline(old,game))==null,
                    "previously offset glyph moved into second cell "+shift);
            }
            foreach(string id in new[]{"3018","3081","3078","3262","2083","3131"})
            using(var rim=Canvas(game))
            {
                Stamp(rim,id,x+92,y,41);
                for(int row=20;row<41;row++)
                    Box(rim,x+92+39-(row-20)/3,y+row,2+(row-20)/3,1,170);
                string expected=id=="2083" || id=="3131" ? null : id;
                Check(reader.ReadSlots(rim,game)[2]==expected,"independent third cell with portrait "+id);
            }
        }
        // The two cards deliberately share a glyph. A press alone cannot
        // prove a pick and a new icon alone cannot distinguish the pair.
        using(var bg=Canvas(game))
        using(var after=Canvas(game))
        {
            var roi=HeldIconReader.Area(game);
            var baseline=HeldIconReader.Baseline(bg,game);
            Stamp(after,"2083",512-roi.X,982-roi.Y,41);
            foreach(var choices in new[]{new[]{"2083","1038","2065"},new[]{"2065","2083","1038","3018"}})
            {
                var press=new OfferPress();
                int at=Array.IndexOf(choices,"1038");
                int x=(int)Math.Round(960+(at-(choices.Length-1)*.5)*1080*.342);
                Action<int> click=y=>{
                    Check(press.Watch(choices,0,100),"armed on stable offer");
                    press.Sample(false,0,0,1920,1080,101);
                    press.Sample(true,x,y,1920,1080,155);
                    Check(press.For(choices,170)==null,"cannot confirm while visible");
                    press.Watch(choices,1,400);
                    press.Watch(empty,2,650);
                };
                click(400);
                string picked=press.For(choices,1000);
                Check(picked=="1038","pressed card in "+choices.Length);
                Check(reader.MatchNew(bg,game,choices,empty,baseline,picked)==null,"click and no new icon");
                Check(reader.MatchNew(after,game,choices,empty,baseline)==null,"lookalikes need disambiguation");
                Check(reader.MatchNew(after,game,choices,empty,baseline,picked)==picked,"press breaks same-glyph tie");
                Check(reader.MatchNew(after,game,choices,empty,baseline,"2065")==null,"unrelated press");
                Check(press.For(new[]{"1038","2083","3018"},1000)==null,"changed offer");
                Check(press.For(choices,9200)==null,"expired press");
                click(856);
                Check(press.For(choices,1000)==null,"reroll button");
                click(400);
                press.Watch(choices,0,700);
                Check(press.For(choices,1000)==null,"reopened offer");
                click(400);
                press.Clear();
                Check(press.For(choices,1000)==null,"focus change");
            }
            foreach(string id in new[]{"2065","3078","3058"})
            using(var pick=Canvas(game)){
                Stamp(pick,id,512-roi.X,982-roi.Y,41,215);
                Check(reader.MatchNew(pick,game,new[]{"2065","3078","3058"},empty,baseline,id)==id,
                    "dark glyph and close variants "+id);
            }
        }
        // An inset symbol can be softer than the atlas. Reproduce its 39px
        // footprint using only the bundled glyph and two scaling passes.
        using(var bg=Canvas(game))
        foreach(int source in new[]{19,15})
        using(var tile=new Bitmap(source,source))
        using(var after=(Bitmap)bg.Clone()){
            var roi=HeldIconReader.Area(game);
            var before=HeldIconReader.Baseline(bg,game);
            var choices=new[]{"1335","1004","1053"};
            Stamp(tile,"1004",0,0,source);
            using(var g=Graphics.FromImage(after)){
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                g.DrawImage(tile,new Rectangle(513-roi.X,983-roi.Y,39,39),0,0,source,source,GraphicsUnit.Pixel);
            }
            Check(reader.MatchNew(after,game,choices,empty,before)==(source==19?"1004":null),"inset glyph at "+source);
            Check(reader.MatchNew(after,game,choices,empty,before,"1335")==null,"inset glyph conflicting press");
            Check(reader.MatchNew(after,game,choices,empty,null)==null,"inset glyph no reference");
            Check(reader.MatchNew(after,game,choices,empty,HeldIconReader.Baseline(after,game))==null,"inset glyph unchanged");
            Check(reader.MatchNew(after,game,new[]{"1335","3018","1053"},empty,before)==null,"inset glyph absent");
        }
        // A dim glyph over a bright HUD element can move when the HUD reflows.
        var small = new Size(1280, 720);
        using (var bg = Canvas(small))
        {
            Box(bg, 60, 32, 14, 8, 219);
            using (var after = (Bitmap)bg.Clone())
            {
                Stamp(bg, "1379", 48, 24, 24, 145);
                Stamp(after, "1379", 144, 48, 24);
                string[] cards = {"1379","3048","1156"};
                Check(reader.MatchNew(after, small, cards, empty, HeldIconReader.Baseline(bg, small)) == null,
                      "moved dim glyph over clutter");
            }
        }
        // Exercise every regular glyph over a busy but stationary background,
        // with same-tier alternatives. No real input or screenshot required.
        var stats=new JavaScriptSerializer{MaxJsonLength=33554432}.Deserialize<Dictionary<string,object>>(
            File.ReadAllText(Path.Combine(root,"data","stats.json")));
        var all=(Dictionary<string,object>)stats["augments"];
        PressSafety(reader);
        PressedOffers(reader,all.Keys.OrderBy(int.Parse).ToArray());
        var shuffle=new Random(1394);
        var clutter=new Random(129);
        using(var bg=Canvas(game))
        {
            for(int i=0;i<120;i++){
                int c=clutter.Next(45,225);
                Box(bg,clutter.Next(bg.Width),clutter.Next(bg.Height),clutter.Next(3,18),clutter.Next(2,10),c);
            }
            var before=HeldIconReader.Baseline(bg,game);
            var roi=HeldIconReader.Area(game);
            foreach(var tier in all.Keys.GroupBy(id=>((Dictionary<string,object>)all[id])["rarity"]))
            {
                var pool=tier.OrderBy(id=>shuffle.Next()).ToArray();
                for(int j=0;j<pool.Length;j+=3){
                    var cards=Enumerable.Range(j,3).Select(k=>pool[k%pool.Length]).ToArray();
                    for(int i=0;i<3 && j+i<pool.Length;i++)
                    using(var after=(Bitmap)bg.Clone()){
                        string pick=cards[i];
                        Stamp(after,pick,512-roi.X,982-roi.Y,41,215);
                        string noPress=reader.MatchNew(after,game,cards,empty,before);
                        Check(noPress==null || noPress==pick,"wrong without press "+pick);
                        Check(reader.MatchNew(after,game,cards,empty,before,pick)==pick,"new icon over clutter "+pick);
                        Check(reader.MatchNew(bg,game,cards,empty,before,pick)==null,"unchanged icon over clutter "+pick);
                    }
                }
            }
            Console.WriteLine("Verified every ordinary icon over clutter: "+all.Count);
        }
        atlas.Dispose();
        Console.WriteLine("Held icon delta tests passed: " + passed);
    }
}
