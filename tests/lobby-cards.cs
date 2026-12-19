using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Tide;
using Windows.Globalization;
using Windows.Media.Ocr;

class LobbyCards
{
    static int Center(int count, int slot) { return 639 + (2*slot-count+1)*108; }

    static Bitmap Scene(params string[] titles)
    {
        var frame = new Bitmap(1280,720);
        using (var g = Graphics.FromImage(frame))
        using (var prompt = new Font("Microsoft YaHei",30,FontStyle.Bold,GraphicsUnit.Pixel))
        using (var name = new Font("Microsoft YaHei",21,FontStyle.Bold,GraphicsUnit.Pixel))
        using (var fmt = new StringFormat { Alignment=StringAlignment.Center, LineAlignment=StringAlignment.Center })
        {
            g.Clear(Color.FromArgb(23,21,31));
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.DrawString("选择你的英雄",prompt,Brushes.Ivory,639,124,fmt);
            // At half-pixel positions some Windows OCR builds drop the two-character
            // caption at both the scaled and native sizes.
            for (int i=0; i<titles.Length; i++)
                g.DrawString(titles[i],name,Brushes.Ivory,Center(titles.Length,i)+.5f,429.5f,fmt);
        }
        return frame;
    }

    static void Check(LobbyReader reader, Bitmap frame, string test, int count, params string[] expected)
    {
        var areas = LobbyReader.Areas(frame.Size);
        var crops = new Bitmap[areas.Length];
        try
        {
            // Only the central prompt and opening captions are needed here.
            foreach (int i in new[]{2,3}) crops[i] = frame.Clone(areas[i],PixelFormat.Format32bppArgb);
            if ((reader.Probe(crops[0],crops[2],frame.Size) & 2)==0)
                throw new Exception(test+": missing choice prompt");
            var result = reader.Read(crops,frame.Size);
            if (!result.Active || !result.Cards || result.Hero!=null ||
                !result.Bench.SequenceEqual(expected) || result.Slots.Length!=expected.Length)
                throw new Exception(test+": expected ["+String.Join(",",expected)+"] read ["+String.Join(",",result.Bench)+"] hero="+result.Hero);
            for (int i=0; i<expected.Length; i++)
            {
                var box = result.Slots[i];
                int x = Center(count,i)*frame.Width/1280;
                if (Math.Abs(box.X+box.Width/2-x)>frame.Width/100)
                    throw new Exception(test+": misplaced label "+i);
            }
            Console.WriteLine("PASS {0} [{1}]",test,String.Join(",",result.Bench));
        }
        finally { foreach (var crop in crops) if (crop!=null) crop.Dispose(); }
    }

    static void CheckTeam(LobbyReader reader, Bitmap column, Size size, string test, string hero, params string[] expected)
    {
        var crops=new Bitmap[]{null,column};
        var result=reader.Read(crops,size);
        bool active=hero!=null || expected.Count(id=>id!=null)>=2;
        if (result.Active!=active || result.Cards || result.Bench.Length!=0 ||
            result.Hero!=hero || !result.Team.SequenceEqual(expected))
            throw new Exception(test+": expected ["+String.Join(",",expected)+"] read ["+String.Join(",",result.Team)+"] hero="+result.Hero);
        var hidden=reader.Read(crops,size,readTeam:false);
        if (hidden.Hero!=hero || hidden.Team.Any(id=>id!=null))
            throw new Exception(test+": disabling labels changed the player or retained team labels");
        Console.WriteLine("PASS {0} [{1}] hero={2}",test,String.Join(",",result.Team),result.Hero);
    }

    static void TeamChecks(LobbyReader reader, string root, string screenshot)
    {
        var size=new Size(1280,720);
        var area=LobbyReader.Areas(size)[1];
        var index=new JavaScriptSerializer().Deserialize<Dictionary<string,int>>(
            File.ReadAllText(Path.Combine(root,"assets","overlay.json")));
        using (var atlas=new Bitmap(Path.Combine(root,"assets","overlay.png")))
        using (var column=new Bitmap(area.Width,area.Height))
        {
            // Reuse the reader across swaps and empty rows. A teammate is never
            // the local player solely because their portrait is recognizable.
            foreach (var ids in new[]{new[]{"157","18","41","163","235"},
                                      new[]{"235",null,"41",null,"157"},new string[5]})
            {
                using (var g=Graphics.FromImage(column))
                {
                    g.Clear(Color.FromArgb(23,21,31));
                    g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                    for (int i=0; i<ids.Length; i++)
                    {
                        if (ids[i]==null) continue;
                        var face=LobbyReader.TeamSlot(size,i);
                        face.Offset(-area.X,-area.Y);
                        int k=index["heroes/"+ids[i]];
                        g.DrawImage(atlas,face,k%24*52+1,k/24*52+1,50,50,GraphicsUnit.Pixel);
                    }
                }
                CheckTeam(reader,column,size,"team slots",null,ids);
                if (ids[1]!=null)
                {
                    // Highlight the second name as the player, independently of OCR.
                    using (var g=Graphics.FromImage(column))
                    using (var font=new Font("Microsoft YaHei",14,FontStyle.Bold,GraphicsUnit.Pixel))
                        g.DrawString("麦林炮手",font,Brushes.Gold,125-area.X,197-area.Y);
                    CheckTeam(reader,column,size,"highlighted player",ids[1],ids);
                }
            }
        }
        if (screenshot==null) return;
        // The local 501x556 crop's client origin is at (+15,-10).
        area.Offset(15,-10);
        using (var saved=new Bitmap(screenshot))
        using (var column=saved.Clone(area,PixelFormat.Format32bppArgb))
            CheckTeam(reader,column,size,"team screenshot","54","86","41","111","54","166");
    }

    [MTAThread]
    static int Main(string[] args)
    {
        try
        {
            var reader = new LobbyReader(args[0]);
            TeamChecks(reader,args[0],args.Length>2 && args[2]!="-" ? args[2] : null);
            bool checkCards=args.Length>1 && args[1]!="-";
            bool checkOpening=args.Length>3 && args[3]!="-";
            bool checkTwo=args.Length>4 && args[4]!="-";
            if (!OcrEngine.IsLanguageSupported(new Language("zh-CN")))
            {
                Console.WriteLine("Windows zh-CN OCR unavailable; lobby card checks skipped.");
                return checkCards || checkOpening || checkTwo ? 1 : 0;
            }
            using (var two = Scene("岩雀","麦林炮手"))
                Check(reader,two,"two cards",2,"163","18");
            using (var mixed = Scene("唤潮鮫姬","风暴之怒"))
                Check(reader,mixed,"mixed-script captions",2,"267","40");
            using (var three = Scene("涤魂圣枪","麦林炮手","岩雀"))
                Check(reader,three,"three cards",3,"235","18","163");
            using (var outlined = Scene("双界灵兔","诡术妖姬","死亡颂唱者"))
                Check(reader,outlined,"middle caption",3,"893","7","30");
            using (var unknown = Scene("涤魂圣枪","麦林炮手","未知"))
                Check(reader,unknown,"unknown third card",3,"235","18");
            if (checkCards)
                using (var saved = new Bitmap(args[1]))
                    Check(reader,saved,"local screenshot",3,"235","18","163");
            if (checkOpening)
                using (var saved = new Bitmap(args[3]))
                    Check(reader,saved,"opening screenshot",3,"893","7","30");
            if (checkTwo)
                using (var saved = new Bitmap(args[4]))
                    Check(reader,saved,"two-card screenshot",2,"267","40");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("FAIL "+ex.Message); return 1; }
    }
}
