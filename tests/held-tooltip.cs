using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Collections.Generic;
using System.Web.Script.Serialization;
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

    [MTAThread]
    static void Main(string[] args)
    {
        var size = new Size(1920,1080);
        Point cursor = new Point(500,990);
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
            {"1018","巨像的勇气"},{"1149","不动如山"}};
        var reader = new HeldTooltipReader(names,icons);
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
        atlas.Dispose();
        Console.WriteLine("Held tooltip checks passed: "+passed);
    }
}
