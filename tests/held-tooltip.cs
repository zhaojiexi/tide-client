using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;
using Tide;

class HeldTooltipTest
{
    private static Bitmap atlas;
    private static Dictionary<string,int> cells;
    private static int passed;
    private static void Check(bool result,string label)
    {
        if (!result) { Console.Error.WriteLine("FAIL " + label); Environment.Exit(1); }
        ++passed;
    }

    private static Bitmap Draw(Size size, Point cursor, string title, string icon, int shift, bool edge)
    {
        Rectangle area = HeldTooltipReader.Area(size,cursor);
        cursor.Offset(-area.X,-area.Y);
        var image=new Bitmap(area.Width,area.Height);
        int h=size.Height, side=h/30, w=h/3, boxHeight=h/7, x=cursor.X-h/12, y=cursor.Y-side-boxHeight;
        using (var g=Graphics.FromImage(image))
        using (var font=new Font("Microsoft YaHei",h/54f,FontStyle.Bold,GraphicsUnit.Pixel))
        using (var pen=new Pen(Color.FromArgb(177,139,76),Math.Max(1,h/630)))
        {
            g.Clear(Color.FromArgb(20,29,36));
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            if(edge) g.DrawRectangle(pen,x,y,w,boxHeight);
            g.DrawString(title,font,Brushes.AntiqueWhite,x+h/70,y+h/130);
            // Body may mention an eligible name even when the title is unrelated.
            g.DrawString("命运之武器",font,Brushes.White,x+h/70,y+h/15);
            if(icon!=null)
            {
                int index=cells["augments/"+icon];
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                g.DrawImage(atlas,new Rectangle(cursor.X-side/2+shift,cursor.Y-side/2,side,side),
                    index%24*52+1,index/24*52+1,50,50,GraphicsUnit.Pixel);
            }
        }
        return image;
    }

    // Synthetic 1080p HUD. The large popup stays centered across all three
    // slots, even when the pointer covers most of the small bottom glyph.
    private static Bitmap Centered(Size size,Point cursor,Rectangle box,string title,string icon)
    {
        var area=HeldTooltipReader.Area(size,cursor);
        var image=new Bitmap(area.Width,area.Height);
        using(var g=Graphics.FromImage(image))
        using(var font=new Font("Microsoft YaHei",20,FontStyle.Bold,GraphicsUnit.Pixel))
        using(var rim=new Pen(Color.FromArgb(177,139,76),2))
        {
            g.TranslateTransform(-area.X,-area.Y);
            g.Clear(Color.FromArgb(20,29,36));
            g.DrawRectangle(rim,box);
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            g.DrawString(title,font,Brushes.AntiqueWhite,box.X+75,box.Y+9);
            g.DrawString("吸元秘术",font,Brushes.White,box.X+75,box.Y+84);
            if(icon!=null)
            {
                int k=cells["augments/"+icon];
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                foreach(var target in new[]{new Rectangle(box.X+9,box.Y+10,58,58),
                                             new Rectangle(cursor.X-20,cursor.Y-20,41,41)})
                    g.DrawImage(atlas,target,k%24*52+1,k/24*52+1,50,50,GraphicsUnit.Pixel);
            }
            g.TranslateTransform(cursor.X,cursor.Y);
            g.FillPolygon(Brushes.Ivory,new[]{new Point(-12,-16),new Point(-8,18),
                new Point(1,10),new Point(8,21),new Point(15,17),new Point(9,6),new Point(21,5)});
        }
        return image;
    }

    private static void CenteredChecks(HeldTooltipReader reader)
    {
        var size=new Size(1920,1080);
        var ids=new[]{"3129","1063","1308"};
        var titles=new[]{"吸元秘术","狂徒豪气","火狐"};
        var boxes=new[]{Rectangle.FromLTRB(609,624,1310,857),Rectangle.FromLTRB(606,690,1313,857),
                        Rectangle.FromLTRB(603,668,1315,857)};
        var gate=new HeldTooltipGate();
        for(int i=0;i<ids.Length;i++)
        {
            var cursor=new Point(532+46*i,1002);
            Check(HeldTooltipReader.Area(size,cursor).Contains(boxes[i]),"complete centered crop "+i);
            using(var b=Centered(size,cursor,boxes[i],titles[i],ids[i]))
                Check(reader.Read(b,size,cursor)==ids[i],"centered title with covered HUD icon "+ids[i]);
            long t=i*1000;
            Check(!gate.Due(t,size,cursor,true) && !gate.Due(t+99,size,cursor,true),"slot dwell");
            Check(gate.Due(t+100,size,cursor,true) && gate.Verify(t+110,cursor,ids[i])==null,"slot first read");
            Check(!gate.Due(t+199,size,cursor,true) && gate.Due(t+200,size,cursor,true),"slot recheck interval");
            Check(gate.Verify(t+210,cursor,ids[i])==ids[i] && !gate.Due(t+900,size,cursor,true),"slot confirmed once");
        }
        var point=new Point(578,1002);
        gate.Due(3000,size,point,true);
        for(int i=1;i<=3;i++)
            Check(gate.Due(3000+100*i,size,point,true) && gate.Verify(3010+100*i,point,ids[i-1])==null,
                  "slot mixed readings never confirm");
        Check(!gate.Due(10000,size,point,true),"three attempts per parked slot");
        using(var b=Centered(size,point,boxes[1],titles[0],ids[1]))
            Check(reader.Read(b,size,point)==null,"centered conflicting icon");
        using(var b=Centered(size,point,boxes[1],"未知符文",ids[0]))
            Check(reader.Read(b,size,point)==null,"centered body cannot supply the title");
        using(var b=Centered(size,point,boxes[1],titles[0],null))
            Check(reader.Read(b,size,point)==null,"centered title needs its icon");
        using(var b=Centered(size,point,boxes[1],"不动如山","1018"))
            Check(reader.Read(b,size,point)=="1149","centered shared icon needs the complete title");
        var outside=new Point(820,1002);
        Check(HeldTooltipReader.Area(size,outside).Contains(boxes[1]),"negative control contains full popup");
        using(var b=Centered(size,outside,boxes[1],titles[1],ids[1]))
            Check(reader.Read(b,size,outside)==null,"centered popup outside the slot strip");
        Console.WriteLine("PASS 1080p centered tooltips, covered icons and bounded short hover");
    }

    // Exercise the same OCR, complete-heading comparison, icon check and
    // two-observation gate used for hovering without any prior candidates.
    private static void CheckAllHeadings(string root, HeldIconReader icons)
    {
        var js=new JavaScriptSerializer { MaxJsonLength=33554432 };
        var data=(Map)js.DeserializeObject(File.ReadAllText(Path.Combine(root,"data","stats.json")));
        var names=new Dictionary<string,string>();
        foreach(var pair in (Map)data["augments"])
            names.Add(pair.Key,(string)((Map)pair.Value)["name"]);
        var reader=new HeldTooltipReader(names,icons);
        var size=new Size(1920,1080);
        var box=Rectangle.FromLTRB(606,690,1313,857);
        var cursor=new Point(578,1002);
        foreach(var entry in names)
        using(var sample=Centered(size,cursor,box,entry.Value,entry.Key))
        {
            var gate=new HeldTooltipGate();
            gate.Due(0,size,cursor,true);
            string found=null;
            for(long now=100;now<=400 && found==null;now+=150)
            {
                if(!gate.Due(now,size,cursor,true))continue;
                var id=reader.Read(sample,size,cursor);
                if(id!=null && id!=entry.Key)throw new Exception("wrong heading "+entry.Key+" -> "+id);
                found=gate.Verify(now+10,cursor,id);
            }
            Check(found==entry.Key,"confirmed centered heading "+entry.Key);
        }
        using(var b=Centered(size,cursor,box,"黄铜爆音","3081"))
            Check(reader.Read(b,size,cursor)==null,"a complete template cannot override a conflicting icon");
        using(var b=Centered(size,cursor,box,"黄铜爆音效果","3071"))
            Check(reader.Read(b,size,cursor)==null,"a partial header cannot confirm even a matching icon");
        names.Add("duplicate","黄 铜 爆 音");
        var ambiguous=new HeldTooltipReader(names,icons);
        using(var b=Centered(size,cursor,box,"黄铜爆音","3071"))
            Check(ambiguous.Read(b,size,cursor)==null,"duplicate normalized headings cannot use the template fallback");
        Console.WriteLine("PASS all {0} bundled tooltip headings and negative controls",names.Count-1);
    }

    [MTAThread]
    static void Main(string[] args)
    {
        var size = new Size(1920,1080);
        Point cursor = new Point(280,990);
        var gate = new HeldTooltipGate();
        Check(!gate.Due(0,size,cursor,true) && !gate.Due(420,size,cursor,true),"dwell");
        Check(gate.Due(440,size,cursor,true) && gate.Verify(450,cursor,"3081")==null,"first sample");
        Check(!gate.Due(470,size,cursor,true) && gate.Due(850,size,cursor,true),"interval");
        Check(gate.Verify(870,cursor,"3081")=="3081" && !gate.Due(5000,size,cursor,true),"single confirmation");
        gate.Reset();
        gate.Due(20,size,cursor,true);
        for(int i=0;i<3;++i){
            Check(gate.Due(500+i*400,size,cursor,true),"retry");
            Check(gate.Verify(520+i*400,cursor,i==1?null:"3081")==null,"no gap or stale confirmation");
        }
        Check(!gate.Due(22000,size,cursor,true),"parked cursor must stop");
        Check(!gate.Due(22010,size,cursor,false) && !gate.Due(22480,size,cursor,true),"ineligible resets");
        Check(gate.Due(23000,size,cursor,true) && gate.Verify(23040,new Point(520,990),"3081")==null,"moved cursor");
        Check(HeldTooltipReader.Area(size,new Point(1000,440)).IsEmpty,"card band never eligible");
        var js = new JavaScriptSerializer();
        cells=js.Deserialize<Dictionary<string,int>>(File.ReadAllText(args[0]+"/assets/overlay.json"));
        atlas=new Bitmap(args[0]+"/assets/overlay.png");
        var icons = new HeldIconReader(args[0]);
        var names = new Dictionary<string,string>{{"3081","命运之武器"},{"1029","虚幻武器"},
            {"1018","巨像的勇气"},{"1149","不动如山"},{"3129","吸元秘术"},{"1063","狂徒豪气"},{"1308","火狐"}};
        var reader = new HeldTooltipReader(names,icons);
        CenteredChecks(reader);
        foreach(int h in new[]{1080,720,1440})
        {
            size=new Size(h*16/9,h);
            cursor=new Point(size.Width/3,h*9/10);
            using(var b=Draw(size,cursor,"命运之武器","3081",0,true))
            {
                Check(reader.Read(b,size,cursor)=="3081","no offer history, exact title and glyph at "+h+"p");
            }
            using(var b=Draw(size,cursor,"未知符文","3081",0,true))
                Check(reader.Read(b,size,cursor)==null,"unknown full heading");
            using(var b=Draw(size,cursor,"虚幻武器","3081",0,true))
                Check(reader.Read(b,size,cursor)==null,"conflicting icon or body mention");
            using(var b=Draw(size,cursor,"命运之武器",null,0,true))
                Check(reader.Read(b,size,cursor)==null,"missing icon");
            using(var b=Draw(size,cursor,"命运之武器","3081",h/24,true))
                Check(reader.Read(b,size,cursor)==null,"neighbor icon");
            using(var b=Draw(size,cursor,"命运之武器","3081",0,false))
                Check(reader.Read(b,size,cursor)==null,"missing tooltip border");
            using(var b=Draw(size,cursor,"命运之武器效果","3081",0,true))
                Check(reader.Read(b,size,cursor)==null,"never match part of a line");
            Console.WriteLine("PASS {0}p tooltip title and cursor glyph checks",h);
        }
        size=new Size(1920,1080);
        cursor=new Point(640,972);
        using(var b=Draw(size,cursor,"不动如山","1018",0,true))
        {
            Check(reader.Read(b,size,cursor)=="1149","shared icon, exact title wins");
            var unrelated=new HeldTooltipReader(new Dictionary<string,string>{{"1018","巨像的勇气"}},icons);
            Check(unrelated.Read(b,size,cursor)==null,"shared icon alone cannot select a different title");
            names.Add("other","不动 如山");
            var ambiguous=new HeldTooltipReader(names,icons);
            Check(ambiguous.Read(b,size,cursor)==null,"duplicate title remains unknown");
        }
        CheckAllHeadings(args[0],icons);
        atlas.Dispose();
        Console.WriteLine("Held tooltip checks passed: "+passed);
    }
}
