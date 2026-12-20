using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Web.Script.Serialization;
using Tide;

class LobbyBench
{
    static Rectangle Slot(Size size, int i)
    {
        return Rectangle.FromLTRB((528+88*i)*size.Width/1920,16*size.Height/1080,
                                  (600+88*i)*size.Width/1920,88*size.Height/1080);
    }

    static void Check(LobbyReader reader, Bitmap top, Size size, string test, string[] expected)
    {
        var result = reader.Read(new[]{top},size);
        if (result.Hero!=null || result.Cards || result.Active!=(expected!=null) ||
            result.Slots.Length!=result.Bench.Length)
            throw new Exception(test+" unexpected lobby state: "+String.Join(",",result.Bench));
        int next = 0;
        for (int i=0; i<10; i++)
        {
            string id = expected==null ? null : expected[i];
            string seen = next<result.Slots.Length && result.Slots[next]==Slot(size,i) ? result.Bench[next++] : null;
            if (id!=seen)
                throw new Exception(test+" slot "+(i+1)+" expected "+id+" read "+seen+" ["+String.Join(",",result.Bench)+"]");
        }
        if (next!=result.Bench.Length) throw new Exception(test+" unexpected label position");
        Console.WriteLine("PASS {0} [{1}]",test,String.Join(",",result.Bench));
    }

    // Exercise the in-game portrait reader separately from the top bench:
    // a body and its borrowed portrait must both be individually recognizable.
    static void HudPortraits(LobbyReader reader, string root)
    {
        var index=new JavaScriptSerializer().Deserialize<Dictionary<string,int>>(
            File.ReadAllText(Path.Combine(root,"assets","overlay.json")));
        using(var atlas=new Bitmap(Path.Combine(root,"assets","overlay.png")))
        foreach(int h in new[]{720,1080,1440})
        {
            var size=new Size(h*16/9,h);
            var area=LobbyReader.HudArea(size);
            foreach(string id in new[]{"234","887"})
            foreach(int d in new[]{72,80,88,94,102})
            {
                int k=index["heroes/"+id],side=(int)Math.Round(d*h/1080.0);
                var box=new Rectangle((int)(size.Width*.356)-area.X-side/2,(int)(h*.943)-area.Y-side/2,side,side);
                using(var hud=new Bitmap(area.Width,area.Height))
                {
                    using(var g=Graphics.FromImage(hud))
                    using(var ring=new GraphicsPath())
                    using(var pen=new Pen(Color.Goldenrod,h/320f))
                    {
                        g.Clear(Color.FromArgb(12,17,22));
                        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                        ring.AddEllipse(box);
                        g.SetClip(ring);
                        g.DrawImage(atlas,box,k%24*52+1,k/24*52+1,50,50,GraphicsUnit.Pixel);
                        g.ResetClip();
                        g.DrawEllipse(pen,box);
                    }
                    if(reader.ReadHud(hud,size)!=id)throw new Exception("HUD "+id+" at "+h+"p size "+side);
                }
            }
            Console.WriteLine("PASS Viego and Gwen HUD portraits at "+h+"p");
        }
    }

    // The rightmost occupied slot can contain a close-up, shifted away
    // from the centre of the source portrait. Keep all prior slots intact.
    static void LastPortrait(LobbyReader reader, string root)
    {
        var index = new JavaScriptSerializer().Deserialize<Dictionary<string,int>>(
            File.ReadAllText(Path.Combine(root,"assets","overlay.json")));
        using(var atlas=new Bitmap(Path.Combine(root,"assets","overlay.png")))
        foreach(int h in new[]{720,1080,1440})
        {
            var size=new Size(h*16/9,h);
            var area=LobbyReader.Areas(size)[0];
            var ids=new string[10];
            using(var top=new Bitmap(area.Width,area.Height))
            using(var g=Graphics.FromImage(top))
            {
                g.Clear(Color.FromArgb(22,21,30));
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                string[] others={"61","35","56","15","7","893","38","33","80"};
                Action<int,string,double,int,int> draw=(slot,id,scale,dx,dy)=>{
                    ids[slot]=id;
                    var face=Slot(size,slot);
                    face.Offset(-area.Left,-area.Top);
                    g.SetClip(face);
                    g.FillRectangle(Brushes.Black,face);
                    if(id!=null){
                        int k=index["heroes/"+id], w=(int)Math.Round(face.Width*scale);
                        int x=face.X+(face.Width-w)/2+(int)Math.Round(dx*face.Width/48.0);
                        int y=face.Y+(face.Height-w)/2+(int)Math.Round(dy*face.Height/48.0);
                        g.DrawImage(atlas,new Rectangle(x,y,w,w),k%24*52+1,k/24*52+1,50,50,GraphicsUnit.Pixel);
                    }
                    g.ResetClip();
                };
                draw(0,others[0],1.1,1,1);
                for(int i=1;i<10;i++)
                {
                    draw(i,"526",1.5,-8,-4);
                    Check(reader,top,size,h+"p Rell last occupied "+(i+1),ids);
                    if(i<9)draw(i,others[i],1.1,1,1);
                }
                draw(9,"526",1.65,-9,-4);
                Check(reader,top,size,h+"p Rell close-up in slot 10",ids);
                Check(reader,top,size,h+"p stable full bench",ids);
                draw(9,"526",1.35,6,4);
                Check(reader,top,size,h+"p Rell opposite offset",ids);
                draw(9,"523",1.1,1,1);
                Check(reader,top,size,h+"p slot 10 changed",ids);
                draw(9,null,1,0,0);
                Check(reader,top,size,h+"p slot 10 cleared",ids);
            }
        }
    }

    static void Synthetic(LobbyReader reader, string root)
    {
        var index = new JavaScriptSerializer().Deserialize<Dictionary<string,int>>(
            File.ReadAllText(Path.Combine(root,"assets","overlay.json")));
        using (var atlas = new Bitmap(Path.Combine(root,"assets","overlay.png")))
        foreach (var size in new[]{new Size(1280,720),new Size(1920,1080)})
        {
            var area = LobbyReader.Areas(size)[0];
            using (var top = new Bitmap(area.Width,area.Height))
            {
                int dy=(int)Math.Round(Slot(size,0).Height/16.0);
                int lift=(int)Math.Round(Slot(size,0).Height*7.0/48);
                foreach (Point shift in new[]{new Point(0,-lift),new Point(0,lift),
                                             new Point(0,dy),new Point(0,-dy),new Point(1,1),
                                             new Point(-1,-1),new Point(1,-1),Point.Empty})
                {
                    var ids = new string[10];
                    if (shift.X!=0)
                    {
                        // A one-pixel diagonal shift falls between the coarse samples at 720p.
                        ids[2]="35"; ids[5]="420"; ids[6]="77";
                    }
                    else if (Math.Abs(shift.Y)==lift)
                    {
                        // A low-confidence center crop can mistake Udyr for Aphelios.
                        ids[3]="523"; ids[5]="77"; ids[7]="61";
                        ids[8]="516"; ids[9]="235";
                    }
                    else if (shift.Y!=0)
                    {
                        ids[shift.Y>0 ? 1 : 8]="35";
                        ids[shift.Y>0 ? 6 : 0]="61";
                        ids[shift.Y>0 ? 9 : 3]="56";
                    }
                    using (var g = Graphics.FromImage(top))
                    {
                        g.Clear(Color.FromArgb(22,21,30));
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        for (int i=0; i<10; i++)
                        {
                            var face = Slot(size,i);
                            face.Offset(-area.X,-area.Y);
                            if (ids[i]==null)
                            {
                                if (i%3==0)
                                    using (var pattern=new HatchBrush(HatchStyle.LargeCheckerBoard,Color.Gold,Color.DarkBlue))
                                        g.FillRectangle(pattern,face);
                                else if (i%3==1)
                                    using (var bands=new LinearGradientBrush(face,Color.Black,Color.White,45f))
                                        g.FillRectangle(bands,face);
                                continue;
                            }
                            int k=index["heroes/"+ids[i]];
                            g.SetClip(face);
                            face.Offset(shift);
                            g.DrawImage(atlas,face,k%24*52+1,k/24*52+1,50,50,GraphicsUnit.Pixel);
                            g.ResetClip();
                            if (Math.Abs(shift.Y)==lift && i>=8)
                            {
                                face.Offset(-shift.X,-shift.Y);
                                using (var dim=new SolidBrush(Color.FromArgb(i==8 ? 155 : 180,Color.Black)))
                                    g.FillRectangle(dim,face);
                            }
                        }
                    }
                    Check(reader,top,size,"bench "+size.Width+" displacement "+shift,shift.IsEmpty ? null : ids);
                }
            }
        }
    }

    [MTAThread]
    static int Main(string[] args)
    {
        try
        {
            var reader = new LobbyReader(args[0]);
            // The fourth portrait is dimmed and ambiguous. Leave its slot empty.
            if (args.Length>1 && args[1]!="-")
                using (var saved = new Bitmap(args[1]))
                using (var top = saved.Clone(LobbyReader.Areas(saved.Size)[0],PixelFormat.Format32bppArgb))
                    Check(reader,top,saved.Size,"local bench",new[]{"61","35","56",null,"15","7","893",null,null,null});
            if (args.Length>2 && args[2]!="-")
                using (var saved = new Bitmap(args[2]))
                using (var top = saved.Clone(LobbyReader.Areas(saved.Size)[0],PixelFormat.Format32bppArgb))
                    Check(reader,top,saved.Size,"Illaoi in slot 6",new[]{"38","33","80","267","99","420","360",null,null,null});
            if (args.Length>3 && args[3]!="-")
                using (var saved = new Bitmap(args[3]))
                using (var top = saved.Clone(LobbyReader.Areas(saved.Size)[0],PixelFormat.Format32bppArgb))
                    Check(reader,top,saved.Size,"Vex in slot 1",new[]{"711","85","221","432","19","246",null,null,null,null});
            if (args.Length>4 && args[4]!="-")
                using (var saved = new Bitmap(args[4]))
                using (var top = saved.Clone(LobbyReader.Areas(saved.Size)[0],PixelFormat.Format32bppArgb))
                    Check(reader,top,saved.Size,"Aphelios in slot 4",new[]{"876","120","72","523","126","7",null,null,null,null});
            Synthetic(reader,args[0]);
            LastPortrait(reader,args[0]);
            HudPortraits(reader,args[0]);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("FAIL "+ex.Message); return 1; }
    }
}
