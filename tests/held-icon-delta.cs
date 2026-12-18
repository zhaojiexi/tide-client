using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Collections.Generic;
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
        if (!ok) throw new Exception(label);
        ++passed;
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
        atlas.Dispose();
        Console.WriteLine("Held icon delta tests passed: " + passed);
    }
}
