using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;
using Tide;

// Synthetic 1080p HUD only. New picks push earlier icons to the right.
class HeldRounds
{
    static readonly Size Screen = new Size(1920, 1080);
    static readonly string[][] Offers = {
        new[] { "3078", "3132", "3071" },
        new[] { "3262", "1007", "1022" },
        new[] { "3018", "1018", "1001" }
    };
    static readonly string[] Picks = Offers.Select(group => group[0]).ToArray();
    static Dictionary<string,int> cells;
    static Bitmap atlas;
    static int passed;

    static void Check(bool ok, string label)
    {
        if (!ok) { Console.Error.WriteLine("Failed " + label); Environment.Exit(1); }
        ++passed;
    }

    static void Stamp(Graphics g, string id, Point center)
    {
        int cell = cells["augments/" + id];
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(atlas, new Rectangle(center.X - 18, center.Y - 18, 36, 36),
                    cell % 24 * 52 + 1, cell / 24 * 52 + 1, 50, 50, GraphicsUnit.Pixel);
    }

    static Point Position(int round, int index)
    {
        return new Point(640 + (round - index) * 40, 972);
    }

    static Bitmap Draw(Rectangle area, int round, int hover, string heading)
    {
        var image = new Bitmap(area.Width, area.Height);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.FromArgb(20, 29, 36));
            if (hover >= 0)
            {
                // Same title typography as the existing held-tooltip fixtures.
                Point p = Position(round, hover);
                int x = p.X - area.X - 90, y = p.Y - area.Y - 36 - 154;
                using (var font = new Font("Microsoft YaHei", 20, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var pen = new Pen(Color.FromArgb(177,139,76)))
                {
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.DrawRectangle(pen, x, y, 360, 154);
                    g.DrawString(heading, font, Brushes.AntiqueWhite, x + 15, y + 8);
                    g.DrawString("命运之武器", font, Brushes.White, x + 15, y + 72);
                }
            }
            for (int i = 0; i <= round; ++i)
            {
                var p = Position(round, i);
                p.Offset(-area.X, -area.Y);
                Stamp(g, Picks[i], p);
            }
        }
        return image;
    }

    static void CheckCardHeadings(Dictionary<string,string> names)
    {
        var rect = CardReader.Band(Screen);
        var anchors = CardReader.Anchors(Screen, Picks.Length);
        var reader = new CardReader(names);
        using (var band = new Bitmap(rect.Width, rect.Height))
        {
            using (var g = Graphics.FromImage(band))
            using (var font = new Font("Microsoft YaHei", 26, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.Clear(Color.FromArgb(38, 39, 52));
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                for (int i = 0; i < Picks.Length; ++i)
                    g.DrawString(names[Picks[i]], font, Brushes.Ivory, anchors[i].X - rect.X, Screen.Height * .41f - rect.Y, fmt);
            }
            // Verify all three OCR samples without providing the large card art.
            var titles = reader.Read(band, Screen);
            Check(titles.SequenceEqual(Picks), "card OCR " + String.Join(",", titles));
        }
    }

    [MTAThread]
    static void Main(string[] args)
    {
        string root = args[0];
        var js = new JavaScriptSerializer { MaxJsonLength = 33554432 };
        var stats = (Map)js.DeserializeObject(File.ReadAllText(root + "/data/stats.json"));
        var names = ((Map)stats["augments"]).ToDictionary(p => p.Key, p => (string)((Map)p.Value)["name"]);
        cells = js.Deserialize<Dictionary<string,int>>(File.ReadAllText(root + "/assets/overlay.json"));
        CheckCardHeadings(names);
        var icons = new HeldIconReader(root);
        var tips = new HeldTooltipReader(names, icons);
        using (atlas = new Bitmap(root + "/assets/overlay.png"))
        for (int round = 0; round < Picks.Length; ++round)
        {
            Rectangle area = HeldIconReader.Area(Screen);
            using (var hud = Draw(area, round, -1, null))
            for (int i = 0; i <= round; ++i)
            {
                string id = Picks[i], label = "round " + (round + 1) + " " + id;
                var held = Picks.Take(round + 1).Where(other => other != id).ToArray();
                Check(icons.MatchPending(hud, Screen, Offers[i], held) == id, "missing " + label);
                Check(icons.MatchPending(hud, Screen, Offers[i].Take(2).ToArray(), held) == id, "partial " + label);
                Check(icons.MatchPending(hud, Screen, Offers[i].Skip(1).ToArray(), held) == null, "unseen " + label);
                Check(icons.MatchPending(hud, Screen, Offers[i], new[]{id}) == null, "already held " + label);
                var cursor = Position(round, i);
                var local = new Point(cursor.X - area.X, cursor.Y - area.Y);
                Check(icons.SupportsTitle(hud, Screen, local, id), "cursor glyph " + label);
                string wrong = Picks[(i + 1) % Picks.Length];
                Check(!icons.SupportsTitle(hud, Screen, local, wrong), "neighbor glyph " + label);
                var patch = HeldTooltipReader.Area(Screen, cursor);
                using (var popup = Draw(patch, round, i, names[id]))
                    Check(tips.Read(popup, Screen, cursor) == id, "heading OCR " + label);
                using (var popup = Draw(patch, round, i, names[wrong]))
                    Check(tips.Read(popup, Screen, cursor) == null, "conflicting heading " + label);
            }
        }
        Console.WriteLine("Held round checks passed: " + passed);
    }
}
