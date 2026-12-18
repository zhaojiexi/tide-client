using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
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
            foreach (int i in new[]{0,2,3}) crops[i] = frame.Clone(areas[i],PixelFormat.Format32bppArgb);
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

    [MTAThread]
    static int Main(string[] args)
    {
        try
        {
            if (!OcrEngine.IsLanguageSupported(new Language("zh-CN")))
            {
                Console.WriteLine("Windows zh-CN OCR unavailable; lobby card checks skipped.");
                return args.Length>1 ? 1 : 0;
            }
            var reader = new LobbyReader(args[0]);
            using (var two = Scene("岩雀","麦林炮手"))
                Check(reader,two,"two cards",2,"163","18");
            using (var three = Scene("涤魂圣枪","麦林炮手","岩雀"))
                Check(reader,three,"three cards",3,"235","18","163");
            using (var unknown = Scene("涤魂圣枪","麦林炮手","未知"))
                Check(reader,unknown,"unknown third card",3,"235","18");
            if (args.Length>1)
                using (var saved = new Bitmap(args[1]))
                    Check(reader,saved,"local screenshot",3,"235","18","163");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("FAIL "+ex.Message); return 1; }
    }
}
