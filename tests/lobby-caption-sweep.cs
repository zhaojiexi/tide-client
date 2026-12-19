using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Tide;
using Windows.Globalization;
using Windows.Media.Ocr;

// Synthetic captions only. Exercise the same input rectangles and slot mapping
// as the capture worker, without launching or capturing a client.
class LobbyCaptionSweep
{
    class Hero { public string title { get; set; } }
    class Stats { public Dictionary<string, Hero> heroes { get; set; } }

    static float Center(int count, int slot, float scale)
    {
        return (639 + (2*slot-count+1)*108)*scale;
    }

    static void Draw(Bitmap crop, Rectangle area, float scale, Brush shade, string[] titles)
    {
        bool prompt = titles == null;
        using (var g = Graphics.FromImage(crop))
        using (var font = new Font("Microsoft YaHei", (prompt ? 30 : 19)*scale, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var ink = new SolidBrush(Color.FromArgb(240,230,210)))
        using (var fmt = new StringFormat { Alignment=StringAlignment.Center, LineAlignment=StringAlignment.Center })
        {
            g.Clear(Color.FromArgb(26,24,29));
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (prompt)
                g.DrawString("选择你的英雄", font, ink, 639*scale-area.X, 124*scale-area.Y, fmt);
            else
            {
                // At 720p the client uses a 19px advance and about 18px of ink
                // at y=420..437. Keep the horizontal spacing when fitting height.
                const float stretch = 18f/19;
                g.ScaleTransform(1, stretch);
                for (int i=0; i<titles.Length; i++)
                    g.DrawString(titles[i], font, ink, Center(titles.Length,i,scale)-area.X,
                                 (428.5f*scale-area.Y)/stretch, fmt);
                g.ResetTransform();
            }
            g.FillRectangle(shade, 0, 0, crop.Width, crop.Height);
        }
    }

    static string Describe(Dictionary<string, Hero> heroes, string id)
    {
        Hero hero;
        return heroes.TryGetValue(id, out hero) ? id+"/"+hero.title : id;
    }

    static int Run(LobbyReader reader, Dictionary<string, Hero> heroes, string[] ids, int height, int alpha)
    {
        if (height < 360 || height > 2160 || height%9 != 0 || alpha < 0 || alpha > 255)
            throw new ArgumentException("Expected a 16:9 height (360..2160) and black alpha (0..255).");
        var size = new Size(height*16/9,height);
        var areas = LobbyReader.Areas(size);
        float scale = height/720f;
        int errors = 0;
        string scene = size.Width+"x"+height+" alpha="+alpha;
        using (var prompt = new Bitmap(areas[2].Width,areas[2].Height))
        using (var captions = new Bitmap(areas[3].Width,areas[3].Height))
        using (var shade = new SolidBrush(Color.FromArgb(alpha,Color.Black)))
        {
            Draw(prompt,areas[2],scale,shade,null);
            if ((reader.Probe(null,prompt,size) & 2) == 0)
            {
                Console.Error.WriteLine("FAIL "+scene+" missing selection prompt; captions not tested");
                return 1;
            }
            var crops = new[]{null,null,prompt,captions};
            foreach (int count in new[]{2,3})
            {
                var miss = new int[count];
                var wrong = new int[count];
                string layout = scene+" cards="+count;
                // A cyclic window tests every hero in each slot exactly once.
                for (int start=0; start<ids.Length; start++)
                {
                    string[] expected = Enumerable.Range(0,count).Select(i=>ids[(start+i)%ids.Length]).ToArray();
                    Draw(captions,areas[3],scale,shade,expected.Select(id=>heroes[id].title).ToArray());
                    LobbyResult result = reader.Read(crops,size);
                    if (!result.Active || !result.Cards || result.Choices.Length!=result.ChoiceSlots.Length)
                        throw new Exception(layout+" invalid result at frame "+start);
                    // The reader omits unknown IDs. Use physical slot centers so
                    // a missing left label never counts as two wrong labels.
                    var seen = new string[count];
                    for (int n=0; n<result.Choices.Length; n++)
                    {
                        var box = result.ChoiceSlots[n];
                        float x = box.X + box.Width*.5f;
                        int slot = -1;
                        for (int i=0; i<count; i++)
                            if (Math.Abs(x-Center(count,i,scale)) <= size.Width/100f) { slot=i; break; }
                        if (slot<0 || seen[slot]!=null)
                        {
                            Console.WriteLine("EXTRA {0} frame={1} x={2} read={3}", layout,start,x,Describe(heroes,result.Choices[n]));
                            errors++;
                        }
                        else seen[slot]=result.Choices[n];
                    }
                    for (int i=0; i<count; i++)
                    {
                        if (seen[i]==expected[i]) continue;
                        if (seen[i]==null) miss[i]++; else wrong[i]++;
                        Console.WriteLine("{0} {1} slot={2} expected={3} read={4}",seen[i]==null ? "MISS" : "WRONG",
                            layout,i+1,Describe(heroes,expected[i]),seen[i]==null ? "-" : Describe(heroes,seen[i]));
                    }
                }
                for (int i=0; i<count; i++)
                    Console.WriteLine("{0} slot={1} checked={2} pass={3} miss={4} wrong={5}",
                        layout,i+1,ids.Length,ids.Length-miss[i]-wrong[i],miss[i],wrong[i]);
                errors += miss.Sum()+wrong.Sum();
            }
        }
        return errors;
    }

    [MTAThread]
    static int Main(string[] args)
    {
        try
        {
            if (!OcrEngine.IsLanguageSupported(new Language("zh-CN")))
                throw new Exception("Windows zh-CN OCR is required for this test.");
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var heroes = json.Deserialize<Stats>(File.ReadAllText(Path.Combine(args[0],"data","stats.json"))).heroes;
            string[] ids = args.Length>3 ? args[3].Split(',').Select(id=>id.Trim()).ToArray()
                                         : heroes.Keys.OrderBy(id=>int.Parse(id)).ToArray();
            if (ids.Length<3 || ids.Distinct().Count()!=ids.Length ||
                ids.Any(id=>!heroes.ContainsKey(id) || String.IsNullOrWhiteSpace(heroes[id].title)))
                throw new Exception("Expected at least three distinct hero IDs with titles in data/stats.json.");
            Console.WriteLine("Testing {0} of {1} champions, {2} slot checks per setting.",ids.Length,heroes.Count,ids.Length*5);
            var reader = new LobbyReader(args[0]);
            int errors = 0;
            foreach (int height in args[1].Split(',').Select(int.Parse))
            foreach (int alpha in args[2].Split(',').Select(int.Parse))
                errors += Run(reader,heroes,ids,height,alpha);
            Console.WriteLine("{0} caption sweep, errors={1}",errors==0 ? "PASS" : "FAIL",errors);
            return errors==0 ? 0 : 1;
        }
        catch (Exception ex) { Console.Error.WriteLine("FAIL "+ex.Message); return 1; }
    }
}
