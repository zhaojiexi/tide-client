using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Tide;
using Windows.Globalization;
using Windows.Media.Ocr;

class LobbyTeam
{
    static readonly string[] Example = {"222","36","777","236","126"};

    static void Draw(Graphics g, Bitmap atlas, Dictionary<string,int> index, Size size, string[] ids, bool swap, int shift=0)
    {
        var area=LobbyReader.Areas(size)[1];
        g.Clear(swap ? Color.FromArgb(174,160,188) : Color.FromArgb(23,21,31));
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using (var rim=new Pen(Color.Goldenrod,size.Height/720f))
        for (int row=0;row<ids.Length;row++)
        {
            var face=LobbyReader.TeamSlot(size,row);
            face.Offset(-area.X,-area.Y);
            using (var path=new GraphicsPath())
            {
                path.AddEllipse(face);
                g.SetClip(path);
                g.FillRectangle(Brushes.MidnightBlue,face);
                if (ids[row]!=null)
                {
                    int k=index["heroes/"+ids[row]];
                    var image=face;
                    image.Offset(0,(int)Math.Round(shift*face.Height*5.0/58));
                    g.DrawImage(atlas,image,k%24*52+1,k/24*52+1,50,50,GraphicsUnit.Pixel);
                }
                g.ResetClip();
                g.DrawEllipse(rim,face);
            }
            if (!swap || ids[row]==null) continue;
            float d=face.Width*.4f, x=face.Right-d*.85f, y=face.Bottom-d*.85f;
            g.FillEllipse(Brushes.Black,x,y,d,d);
            g.DrawEllipse(rim,x,y,d,d);
            for (int s=-1;s<=1;s+=2)
            {
                float u=x+d*(.5f+.09f*s), v=y+d*(.5f-.15f*s);
                g.DrawLine(rim,u,v,u,v+.3f*d*s);
                g.DrawLine(rim,u,v,u-.1f*d*s,v+.1f*d*s);
            }
        }
    }

    static void Check(LobbyReader reader, Bitmap column, Size size, string[] ids, string hero)
    {
        var input=new Bitmap[]{null,column};
        var r=reader.Read(input,size);
        if (r.Hero!=hero || !r.Team.SequenceEqual(ids) || r.Active!=(ids.Count(id=>id!=null)>=2))
            throw new Exception("Expected ["+String.Join(",",ids)+"] hero="+hero+
                                " saw ["+String.Join(",",r.Team)+"] hero="+r.Hero);
        var hidden=reader.Read(input,size,readTeam:false);
        if (hidden.Hero!=hero || hidden.Team.Any(id=>id!=null))
            throw new Exception("Hidden team changed hero or retained labels");
    }

    static void CheckPlayer(LobbyReader reader, Bitmap atlas, Dictionary<string,int> index, Size size)
    {
        var area=LobbyReader.Areas(size)[1];
        using (var column=new Bitmap(area.Width,area.Height))
        using (var font=new Font("Microsoft YaHei",14*size.Height/720f,FontStyle.Bold,GraphicsUnit.Pixel))
        {
            using (var g=Graphics.FromImage(column))
            {
                Draw(g,atlas,index,size,Example,true,-1);
                int x=125*size.Width/1280-area.Left;
                g.FillRectangle(Brushes.Black,x,0,column.Width-x,column.Height);
                g.DrawString("祖安狂人",font,Brushes.Ivory,x,197*size.Height/720f-area.Top);
                g.DrawString("封魔剑魂",font,Brushes.Gold,x,277*size.Height/720f-area.Top);
            }
            Check(reader,column,size,Example,"777");
            // Losing the player's highlight must not promote a teammate.
            using (var g=Graphics.FromImage(column)) Draw(g,atlas,index,size,Example,false);
            Check(reader,column,size,Example,null);
            Console.WriteLine("PASS "+size.Height+"p player highlight and reset");
        }
    }

    static int Sweep(LobbyReader reader, Bitmap atlas, Dictionary<string,int> index, string[] heroes, Size size, bool swap, int shift)
    {
        var area=LobbyReader.Areas(size)[1];
        int missing=0, wrong=0;
        using (var column=new Bitmap(area.Width,area.Height))
        {
            // Rotate each champion through all five rows. No title text can
            // rescue a bad portrait or select someone else's hero here.
            var ids=new string[5];
            for (int start=0;start<heroes.Length;start++)
            {
                for (int i=0;i<ids.Length;i++) ids[i]=heroes[(start+i)%heroes.Length];
                using (var g=Graphics.FromImage(column)) Draw(g,atlas,index,size,ids,swap,shift);
                var r=reader.Read(new Bitmap[]{null,column},size);
                if (r.Hero!=null || r.Cards) throw new Exception("Team portraits changed player or opening cards");
                for (int i=0;i<ids.Length;i++)
                {
                    if (r.Team[i]==ids[i]) continue;
                    if (r.Team[i]==null) missing++; else wrong++;
                    if (missing+wrong<=12)
                        Console.WriteLine("Row {0}: expected {1}, saw {2}",i+1,ids[i],r.Team[i]??"blank");
                }
            }
            foreach (var next in new[]{new[]{"222",null,"777",null,"126"},new string[5]})
            {
                using (var g=Graphics.FromImage(column)) Draw(g,atlas,index,size,next,swap);
                Check(reader,column,size,next,null);
            }
        }
        Console.WriteLine("{0}p swap={1} shift={2} portraits={3} missing={4} wrong={5}",
                          size.Height,swap,shift,heroes.Length*5,missing,wrong);
        return missing+wrong;
    }

    static void CheckTeammateCaption(LobbyReader reader,Bitmap atlas,Dictionary<string,int> index,Size size)
    {
        if(!OcrEngine.IsLanguageSupported(new Language("zh-CN")))return;
        var area=LobbyReader.Areas(size)[1];
        using(var column=new Bitmap(area.Width,area.Height))
        using(var font=new Font("Microsoft YaHei",14*size.Height/720f,FontStyle.Bold,GraphicsUnit.Pixel)){
            using(var g=Graphics.FromImage(column)){
                Draw(g,atlas,index,size,Example,false);
                int x=125*size.Width/1280-area.Left;
                g.FillRectangle(Brushes.Black,x,0,column.Width-x,column.Height);
                g.DrawString("祖安狂人",font,Brushes.Ivory,x,117*size.Height/720f-area.Top);
            }
            var expected=(string[])Example.Clone();
            expected[0]="36";
            Check(reader,column,size,expected,null);
        }
        Console.WriteLine("PASS "+size.Height+"p teammate caption takes precedence over the portrait");
    }

    [MTAThread]
    static int Main(string[] args)
    {
        try
        {
            var reader=new LobbyReader(args[0]);
            if (args.Length>1)
            {
                using (var frame=new Bitmap(args[1]))
                using (var column=frame.Clone(LobbyReader.Areas(frame.Size)[1],PixelFormat.Format32bppArgb))
                {
                    Check(reader,column,frame.Size,Example,"777");
                    reader.ForgetPlayer();
                    Check(reader,column,frame.Size,Example,"777");
                    Console.WriteLine("PASS local team including Mundo, retry and Yone as player");
                }
            }
            var index=new JavaScriptSerializer().Deserialize<Dictionary<string,int>>(
                File.ReadAllText(Path.Combine(args[0],"assets","overlay.json")));
            var heroes=index.Keys.Where(key=>key.StartsWith("heroes/")).Select(key=>key.Substring(7)).OrderBy(int.Parse).ToArray();
            if (heroes.Length<173) throw new Exception("Incomplete portrait catalog");
            int errors=0;
            using (var atlas=new Bitmap(Path.Combine(args[0],"assets","overlay.png")))
            foreach (int h in new[]{720,1080,1440})
            {
                var size=new Size(h*16/9,h);
                CheckPlayer(reader,atlas,index,size);
                CheckTeammateCaption(reader,atlas,index,size);
                foreach (bool swap in new[]{false,true})
                foreach (int shift in new[]{0,-1,1})
                    errors+=Sweep(reader,atlas,index,heroes,size,swap,shift);
            }
            return errors==0 ? 0 : 1;
        }
        catch (Exception ex) { Console.Error.WriteLine("FAIL "+ex.Message); return 1; }
    }
}
