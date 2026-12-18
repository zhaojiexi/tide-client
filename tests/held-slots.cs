using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Tide;

// Draw only simulated slot cells using the bundled atlas, never a live HUD.
class HeldSlots
{
    static Dictionary<string, int> cells;
    static Bitmap atlas;
    static int checks;
    static readonly string[] known = { "3078", "3262", "3018", "3132", "3071", "1004" };
    static readonly string[] ambiguous = { "1379", "2043", "3039", "1038", "2083", "3170", "3171", "3172", "3173" };

    static void Check(bool ok, string message)
    {
        if (!ok) { Console.Error.WriteLine("FAIL " + message); Environment.Exit(1); }
        ++checks;
    }

    static Bitmap Draw(Size size, string[] ids, int dx = 0, int dy = 0, int ds = 0, int opacity = 255)
    {
        Rectangle area = HeldIconReader.Area(size);
        var image = new Bitmap(area.Width, area.Height);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.FromArgb(28,35,40));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            double scale = size.Height / 1080.0;
            int side = (int)Math.Round(41 * scale) + ds;
            int[] columns = { 532, 578, 624 };
            for (int i = 0; i < ids.Length; ++i)
            {
                if (String.IsNullOrEmpty(ids[i])) continue;
                int x = (int)Math.Round(size.Width / 2.0 + (columns[i % 3] - 960) * scale) + dx;
                int y = (int)Math.Round((i < 3 ? 1002 : 1048) * scale) + dy;
                int cell = cells["augments/" + ids[i]];
                var tile = new Rectangle(x - area.X - side / 2, y - area.Y - side / 2, side, side);
                g.FillRectangle(Brushes.Black, tile);
                g.DrawImage(atlas, tile, cell % 24 * 52 + 1, cell / 24 * 52 + 1, 50, 50, GraphicsUnit.Pixel);
                using (var shade = new SolidBrush(Color.FromArgb(255 - opacity, 10, 10, 10)))
                    g.FillRectangle(shade, tile);
            }
        }
        return image;
    }

    static void Main(string[] args)
    {
        string root = args[0];
        var js = new JavaScriptSerializer();
        cells = js.Deserialize<Dictionary<string,int>>(File.ReadAllText(root + "/assets/overlay.json"));
        var reader = new HeldIconReader(root);
        using (atlas = new Bitmap(root + "/assets/overlay.png"))
        {
            Check(reader.ReadSlots(null, new Size(1920,1080)).Length == 6, "missing crop");
            using (var invalid = new Bitmap(10, 10))
                Check(reader.ReadSlots(invalid, new Size(1920,1080)).All(String.IsNullOrEmpty), "wrong crop size");
            foreach (int h in new[] { 720, 1080, 1440, 2160 }) VerifySlots(reader, new Size(h * 16 / 9, h));
            using (var wide = Draw(new Size(2560, 1080), known))
                Check(reader.ReadSlots(wide, new Size(2560, 1080)).SequenceEqual(known), "ultrawide HUD");
        }
        Console.WriteLine("Held slot checks passed: " + checks);
    }

    static void VerifySlots(HeldIconReader reader, Size screen)
    {
        int h = screen.Height;
        using (var hud = Draw(screen, known, 0, 0, 0, 195))
        {
            var timer = Stopwatch.StartNew();
            string[] found = reader.ReadSlots(hud, screen);
            Check(found.SequenceEqual(known), h + "p known slots " + String.Join(",", found));
            timer.Restart();
            for (int i = 0; i < 20; ++i) reader.ReadSlots(hud,screen);
            Console.WriteLine("{0}p repeat {1:F2}ms", h, timer.Elapsed.TotalMilliseconds / 20);
        }
        var partial = new[]{ "3078", null, "3018", null, "3262", null };
        using (var hud = Draw(screen, partial, 1, -1, -1, 195))
            Check(reader.ReadSlots(hud, screen).SequenceEqual(partial), "holes and rounding at " + h);
        using (var hud = Draw(screen, new[]{"3018","3018","3018","3078","3078"}))
            Check(reader.ReadSlots(hud, screen).All(String.IsNullOrEmpty), "dup at " + h);
        using (var hud = Draw(screen, known, 10, 0))
            Check(reader.ReadSlots(hud, screen).All(String.IsNullOrEmpty), "shift at " + h);
        using (var hud = Draw(screen, known, 0, 0, -8))
            Check(reader.ReadSlots(hud, screen).All(String.IsNullOrEmpty), "small at " + h);
        using (var hud = Draw(screen, known, 0, 0, 0, 80))
            Check(reader.ReadSlots(hud, screen).All(String.IsNullOrEmpty), "dim at " + h);
        foreach (var id in ambiguous)
            using (var hud = Draw(screen, new[]{id}))
                Check(reader.ReadSlots(hud, screen).All(String.IsNullOrEmpty), "shared glyph " + id + " at " + h);
        if(h==1080)using(var hud=Draw(screen,new[]{"3081","2083"}))
            Check(reader.ReadSlots(hud,screen).SequenceEqual(new[]{"3081",null,null,null,null,null}),
                "separate close but distinct strokes, keep identical glyphs unresolved");
        var ids = cells.Keys.Where(k => k.StartsWith("augments/")).Select(k => k.Substring(9)).ToArray();
        int recognized = 0;
        for (int i = 0; i < ids.Length; i += 6)
        {
            string[] batch = ids.Skip(i).Take(6).ToArray();
            using (var hud = Draw(screen, batch, 0, 0, 0, 195))
            {
                string[] result = reader.ReadSlots(hud, screen);
                for (int j = 0; j < batch.Length; ++j)
                {
                    if (String.IsNullOrEmpty(result[j])) continue;
                    Check(result[j] == batch[j] && !ambiguous.Contains(result[j]), "wrong " + batch[j] + " -> " + result[j]);
                    ++recognized;
                }
            }
        }
        Console.WriteLine("{0}p recognized {1}/{2}, no wrong IDs", h, recognized, ids.Length);
    }
}
