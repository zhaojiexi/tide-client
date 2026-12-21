using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Tide
{
    internal sealed class LobbyResult
    {
        internal string Hero;
        // Preserve row positions even when someone has not picked yet.
        internal readonly string[] Team = new string[LobbyReader.TeamSize];
        internal string[] Bench = new string[0];
        internal Rectangle[] Slots = new Rectangle[0];
        internal string[] Choices = new string[0];
        internal Rectangle[] ChoiceSlots = new Rectangle[0];
        internal bool Active, Cards;
    }

    // One reader per worker. The caller owns all bitmaps. No window handles, screen
    // capture, credentials or game processes are needed by the classifier.
    internal sealed class LobbyReader
    {
        internal const int TeamSize = 5;
        private const int Grid = 14, PortraitVariants = 4;
        private readonly List<Portrait> portraits = new List<Portrait>();
        private readonly Dictionary<string, string> labels = new Dictionary<string, string>();
        private readonly TitleTemplates captionTemplates;
        private readonly TextReader text = new TextReader();
        private readonly System.Diagnostics.Stopwatch playerMiss = new System.Diagnostics.Stopwatch();
        private readonly Cache[] cache = new Cache[10 + TeamSize];
        private readonly Cache[] teammateCaptions=new Cache[TeamSize];
        private static readonly Point[] samples = MakeSamples();
        private static readonly int[] neighbors = MakeNeighbors(samples);
        // The middle 8x8 samples still fit inside a slot when a close-up
        // portrait is displaced by nearly a quarter of its width.
        private static readonly Point[] core = Array.FindAll(samples, InCore);
        private static readonly int[] coreNeighbors = MakeNeighbors(core);
        // Exclude the lower-right swap control, even when the face moves down.
        private static readonly Point[] teamFace = Array.FindAll(samples, OutsideSwap);
        private static readonly int[] teamNeighbors = MakeNeighbors(teamFace);

        private static bool OutsideSwap(Point p) { return p.X < 8 || p.Y < 7; }

        private static bool InCore(Point p)
        {
            return p.X>=3 && p.X<=10 && p.Y>=3 && p.Y<=10;
        }

        internal LobbyReader(string siteDirectory)
        {
            var titles = new Dictionary<string, string>();
            string file = Path.Combine(siteDirectory, "assets", "vision", "lobby.bin");
            if (!File.Exists(file)) return;
            using (var input = new BinaryReader(File.OpenRead(file)))
            {
                uint format = input.ReadUInt32();
                if (format != 0x31424c54 && format != 0x32424c54)
                    throw new InvalidDataException("Unknown lobby descriptors");
                int count = input.ReadUInt16();
                if (count < 1 || count > 512) throw new InvalidDataException("Invalid lobby descriptor count");
                for (int i = 0; i < count; i++)
                {
                    var p = new Portrait { Id = input.ReadUInt16().ToString(CultureInfo.InvariantCulture) };
                    for (int k = 0; k < 2; k++)
                    {
                        string name = Clean(Encoding.UTF8.GetString(input.ReadBytes(input.ReadByte())));
                        if (name.Length == 0) continue;
                        if (k == 0) titles[p.Id] = name;
                        string prior;
                        labels[name] = labels.TryGetValue(name, out prior) && prior != p.Id ? null : p.Id;
                    }
                    int variants = format == 0x32424c54 ? input.ReadByte() : PortraitVariants;
                    if (variants != PortraitVariants && variants != 2 * PortraitVariants)
                        throw new InvalidDataException("Invalid portrait variant count");
                    p.Shape = new float[variants][];
                    p.Core = new float[variants][];
                    p.Team = new float[variants][];
                    for (int k = 0; k < variants; k++)
                    {
                        var v = new float[samples.Length * 3];
                        for (int j = 0; j < v.Length; j++) v[j] = input.ReadByte();
                        p.Core[k] = Subset(v, core);
                        p.Team[k] = Subset(v, teamFace);
                        Normalize(v);
                        p.Shape[k] = v;
                    }
                    portraits.Add(p);
                }
                if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException("Invalid lobby descriptors");
            }
            captionTemplates = new TitleTemplates(titles);
        }

        private static Rectangle Box(Size size, int left, int top, int right, int bottom)
        {
            return Rectangle.FromLTRB(left * size.Width / 1920, top * size.Height / 1080,
                                      right * size.Width / 1920, bottom * size.Height / 1080);
        }

        internal static Rectangle[] Areas(Size client)
        {
            // Relative to the client area, in physical pixels. Only the two small
            // horizontal strips (0, 2) are needed until a selection screen is likely.
            return new[] { Box(client, 414, 12, 1396, 92), Box(client, 82, 157, 335, 729),
                           Box(client, 780, 155, 1140, 220), Box(client, 430, 600, 1490, 690) };
        }

        private static Rectangle Slot(Size s, int i) { return Box(s, 528 + 88*i, 16, 600 + 88*i, 88); }
        internal static Rectangle TeamSlot(Size s, int row) { return Box(s, 85, 160 + 120*row, 171, 246 + 120*row); }
        private static Rectangle Local(Rectangle r, Rectangle area) { r.Offset(-area.X, -area.Y); return r; }

        // Bit 0 signals a bench, bit 1 the opening prompt. Either can appear first.
        internal int Probe(Bitmap top, Bitmap title, Size client)
        {
            if (portraits.Count == 0 || client.Width < 640 || client.Height < 360) return 0;
            Rectangle[] a = Areas(client);
            int result = 0;
            if (Fits(title, a[2]) && IsPrompt(new Pixels(title))) result |= 2;
            if (Fits(top, a[0]))
            {
                Pixels p = new Pixels(top);
                if (HasMarker(p, a[0], client)) result |= 1;
                else
                {
                    // Some regions use a different label. A strong match at one
                    // of the exact reserved positions is enough to request the team.
                    for (int i = 0; i < 10; i++)
                        if (Match(p, Local(Slot(client, i), a[0]), i) != null) { result |= 1; break; }
                }
            }
            return result;
        }

        private bool HasMarker(Pixels p, Rectangle area, Size client)
        {
            Rectangle r = Local(Box(client, 420, 28, 500, 64), area);
            // Request the team column even without the optional Chinese OCR language.
            return p.IsText(r, false) && (text.Read(p, r, 0, false).Contains("可用") || p.LooksLikeLabel(r));
        }

        private bool IsPrompt(Pixels p)
        {
            p.BrightenCaption();
            Rectangle r = p.Bounds;
            if (!p.IsText(r, false)) return false;
            string s = text.Read(p, r, 1, false);
            return s.Contains("选择你的英雄") || s.Contains("選擇你的英雄") ||
                   (s.Contains("选择") && s.Contains("英雄"));
        }

        // Called only by the capture worker. A user retry must also reconsider
        // an unchanged portrait or name which previously failed to match.
        internal void ForgetPlayer(bool all=false)
        {
            playerMiss.Reset();
            if(all)Array.Clear(cache,0,cache.Length);
            else Array.Clear(cache, 10, TeamSize);
            Array.Clear(teammateCaptions,0,TeamSize);
            text.ForgetPlayer(all);
        }

        internal LobbyResult Read(Bitmap[] crops, Size client,bool checkPlayer=false,bool readTeam=true)
        {
            var result = new LobbyResult();
            if (crops == null || portraits.Count == 0 || client.Width < 640 || client.Height < 360) return result;
            Rectangle[] a = Areas(client);
            var ids = new List<string>();
            var slots = new List<Rectangle>();
            bool marker = false;
            if (crops.Length > 0 && Fits(crops[0], a[0]))
            {
                var p = new Pixels(crops[0]);
                marker = HasMarker(p, a[0], client);
                for (int i = 0; i < 10; i++)
                {
                    Rectangle box = Slot(client, i);
                    string id = Match(p, Local(box, a[0]), i);
                    if (id == null || ids.Contains(id)) continue;
                    ids.Add(id);
                    slots.Add(box);
                }
            }
            // Top portraits are already visible behind the opening animation.
            // Keep them independent of the big choice cards and the player's row.
            if (crops.Length > 3 && Fits(crops[3],a[3]))
            {
                bool prompt=Fits(crops[2],a[2]) && IsPrompt(new Pixels(crops[2]));
                if(prompt || marker || ids.Count>0)
                    ReadCards(new Pixels(crops[3]),a[3],client,prompt,result);
            }
            if (crops.Length > 1 && Fits(crops[1],a[1]) && (!result.Cards || checkPlayer || readTeam))
                ReadTeam(new Pixels(crops[1]),a[1],client,result,readTeam,!result.Cards || checkPlayer);
            int chosen = Array.FindAll(result.Team,id=>id!=null).Length;
            result.Active = result.Cards || result.Hero != null || ids.Count >= 2 || chosen >= 2 || (marker && ids.Count + chosen > 0);
            if (result.Active)
            {
                result.Bench = ids.ToArray();
                result.Slots = slots.ToArray();
            }
            return result;
        }

        private static bool Fits(Bitmap b, Rectangle r)
        {
            return b != null && r.Width > 0 && r.Height > 0 && b.Width == r.Width && b.Height == r.Height;
        }

        private void ReadTeam(Pixels p, Rectangle area, Size client, LobbyResult result, bool readTeam, bool checkPlayer)
        {
            // A teammate's portrait or name must never select the player's hero.
            // Multiple highlighted rows during a swap are ambiguous.
            int player = -1;
            for (int i = 0; i < TeamSize && checkPlayer; i++)
            {
                Rectangle titleArea = Local(Box(client, 188, 176 + 120*i, 330, 206 + 120*i), area);
                if (!p.IsText(titleArea, true)) continue;
                if (player >= 0) { player = -1; break; }
                player = i;
            }
            if (player >= 0 && playerMiss.ElapsedMilliseconds >= 2000) ForgetPlayer();
            for (int row = 0; row < TeamSize; row++)
            {
                bool self = row == player;
                if (!self && !readTeam) continue;
                Rectangle tag = Local(Box(client, 188, 176 + 120*row, 330, 206 + 120*row), area);
                // Read the champion caption above the player name. It stays
                // useful when a skin or trade covers the teammate's artwork.
                string byName=self ? CardId(text.Read(p,tag,2,true)) : ReadTeammateCaption(p,tag,row,client);
                string id=byName;
                if(self || byName==null){
                    string byPortrait=Match(p,Local(TeamSlot(client,row),area),10+row);
                    id=byName!=null && byPortrait!=null && byName!=byPortrait ? null : byName??byPortrait;
                }
                if (readTeam) result.Team[row] = id;
                if (!self) continue;
                result.Hero = id;
                if (id == null) playerMiss.Start();
                else playerMiss.Reset();
            }
        }

        private string ReadTeammateCaption(Pixels pixels,Rectangle tag,int row,Size client)
        {
            if(!pixels.IsText(tag,false))return null;
            ulong signature=pixels.Fingerprint(tag);
            Cache previous=teammateCaptions[row];
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            bool same=previous!=null && previous.Signature==signature;
            if(same && (previous.Id!=null || now-previous.At<2*System.Diagnostics.Stopwatch.Frequency))return previous.Id;
            string id=CardId(text.Read(pixels,tag,12+row,false,refresh:same));
            if(id==null)
                id=captionTemplates.MatchCaption(pixels.Data,pixels.W,tag,client.Height*(14f/(19*720)));
            teammateCaptions[row]=new Cache {Signature=signature,Id=id,At=now};
            return id;
        }

        private string CardId(string name)
        {
            string id;
            return name.Length >= 2 && labels.TryGetValue(name, out id) ? id : null;
        }

        private void ReadCards(Pixels p, Rectangle area, Size client, bool prompt, LobbyResult result)
        {
            result.Cards=prompt;
            p.BrightenCaption();
            var spans = p.CaptionSpans();
            if (spans.Count < (prompt ? 1 : 2) || spans.Count > 3) return;
            // Before the heading fades in, require a full two/three-card layout
            // and two distinct exact names. A lone caption needs the heading.
            if(!prompt || spans.Count==1)
            {
                // In a 1280-wide client, the possible offsets from center
                // are ±108 for two cards and -216, 0, 216 for three.
                double unit=client.Width*108.0/1280;
                for(int i=0;i<spans.Count;i++)
                {
                    double cx=area.X+spans[i].X+spans[i].Width*.5;
                    double step=(cx-client.Width*.5)/unit;
                    double expected=spans.Count==1 ? Math.Round(step) : 2*i-spans.Count+1;
                    if(Math.Abs(expected)>2 || Math.Abs(step-expected)>.15)return;
                }
            }
            var ids=new List<string>();
            var slots=new List<Rectangle>();
            for (int i = 0; i < spans.Count; i++)
            {
                Rectangle span = spans[i];
                string id = CardId(text.Read(p, span, i + 3, false));
                // Some small glyphs are clearer before enlargement.
                if (id == null && span.Height < 90)
                    id = CardId(text.Read(p, span, i + 6, false));
                for (int mask=TextReader.LightCaption; id==null && mask<=TextReader.ThinCaption; mask+=3)
                {
                    // Bright outlines can join strokes (e.g. 王 misread as 干).
                    // Thin them progressively, still requiring a complete label.
                    string title = text.Read(p, span, mask + i, false);
                    if (2*span.Width <= title.Length*span.Height) id = CardId(title);
                }
                Rectangle focus = Rectangle.Inflate(span, 0, -span.Height / 6);
                if (id == null)
                {
                    // Dense characters can disappear at the normal OCR scale.
                    // Trim the role icon and margins so the caption gets a
                    // larger scale (3x at 720p). Check width on the full span.
                    string title = text.Read(p, focus, TextReader.FocusedCaption + i, false);
                    if (2*span.Width <= title.Length*span.Height) id = CardId(title);
                }
                if (id == null)
                {
                    // Windows OCR can drop characters or skip a short line entirely.
                    // Halve the H/9 padding so the copies form a single text run.
                    Rectangle crop = Rectangle.Inflate(span, -span.Height / 18, 0);
                    string pair = text.Read(p, crop, i + 9, false);
                    int n = pair.Length / 2;
                    // Both halves must be identical and match a complete label.
                    // Reject a short fragment read twice from a wider title.
                    if (n >= 2 && pair.Length == 2*n && 2*span.Width <= n*span.Height &&
                        string.CompareOrdinal(pair, 0, pair, n, n) == 0)
                        id = CardId(pair.Substring(0, n));
                }
                // Compare complete champion titles only. A close runner-up,
                // incomplete line or low correlation should leave the slot blank.
                if (id == null)
                    id = captionTemplates.MatchCaption(p.Data, p.W, focus, client.Height / 720f);
                if (id == null || ids.Contains(id)) continue;
                int cx = area.X + span.X + span.Width / 2;
                int half = (int)Math.Round(client.Width * 138.0 / 1920);
                ids.Add(id);
                slots.Add(Rectangle.FromLTRB(cx - half, 270 * client.Height / 1080,
                                             cx + half, 718 * client.Height / 1080));
            }
            if(!prompt && ids.Count<2)return;
            result.Cards=true;
            result.Choices=ids.ToArray();
            result.ChoiceSlots=slots.ToArray();
        }

        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        private static extern int LCMapStringW(uint locale, uint flags, string source, int length,
                                                StringBuilder destination, int capacity);

        private static string Clean(string value)
        {
            var s = new StringBuilder();
            foreach (char c in value) if (char.IsLetterOrDigit(c)) s.Append(c);
            // Windows zh-CN OCR can return a mixture of traditional and
            // simplified glyphs. Fold both the catalogue and OCR text before
            // exact matching, so a collision still leaves the label unknown.
            string raw = s.ToString();
            if (raw.Length == 0) return raw;
            const uint ChineseChina = 0x0804, SimplifiedChinese = 0x02000000;
            var mapped = new StringBuilder(raw.Length + 1);
            return LCMapStringW(ChineseChina, SimplifiedChinese, raw, -1, mapped, mapped.Capacity) > 0
                ? mapped.ToString() : raw;
        }

        private static Point[] MakeSamples()
        {
            var points = new List<Point>();
            for (int y = 0; y < Grid; y++)
                for (int x = 0; x < Grid; x++)
                {
                    int dx = 2*x + 1 - Grid, dy = 2*y + 1 - Grid;
                    if (dx*dx + dy*dy <= 156) points.Add(new Point(x, y));
                }
            return points.ToArray();
        }

        private sealed class Portrait
        {
            internal string Id;
            internal float[][] Shape;
            internal float[][] Core;
            internal float[][] Team;
        }

        // Both masks preserve the sample order of the bundled descriptors.
        private static float[] Subset(float[] source, Point[] points)
        {
            var v = new float[points.Length * 3];
            for (int j=0, n=0; n<points.Length; j++)
                if (samples[j]==points[n]) Array.Copy(source,j*3,v,n++*3,3);
            if (!Normalize(v)) Array.Clear(v,0,v.Length);
            return v;
        }

        private static int[] MakeNeighbors(Point[] points)
        {
            var edges = new List<int>();
            for (int i = 0; i < points.Length; i++)
                for (int j = i+1; j < points.Length; j++)
                    if (Math.Abs(points[i].X-points[j].X) + Math.Abs(points[i].Y-points[j].Y) == 1)
                    { edges.Add(i*3); edges.Add(j*3); }
            return edges.ToArray();
        }

        private static bool SimilarEdges(float[] a, float[] b, int[] edges)
        {
            // A few broad bands of color may correlate strongly with an icon.
            // Verify detail along neighboring sample pairs before accepting it.
            float dot = 0, aa = 0, bb = 0;
            for (int k = 0; k < edges.Length; k += 2)
                for (int c = 0; c < 3; c++)
                {
                    int i = edges[k]+c, j = edges[k+1]+c;
                    float da = a[i]-a[j], db = b[i]-b[j];
                    dot += da*db; aa += da*da; bb += db*db;
                }
            return dot > 0 && dot*dot > .21f*aa*bb;
        }

        private sealed class Cache
        {
            internal ulong Signature;
            internal string Id;
            internal long At;
        }

        private static bool Normalize(float[] v,bool faded=false)
        {
            float r = 0, g = 0, b = 0;
            for (int i = 0; i < v.Length; i += 3) { r += v[i]; g += v[i+1]; b += v[i+2]; }
            int count = v.Length/3;
            r /= count; g /= count; b /= count;
            float power = 0;
            for (int i = 0; i < v.Length; i += 3)
            {
                v[i] -= r; v[i+1] -= g; v[i+2] -= b;
                power += v[i]*v[i] + v[i+1]*v[i+1] + v[i+2]*v[i+2];
            }
            if (power < (faded ? 12 : 81) * v.Length) return false;
            float inverse = (float)(1 / Math.Sqrt(power));
            for (int i = 0; i < v.Length; i++) v[i] *= inverse;
            return true;
        }

        private static bool Sample(Pixels p, double cx, double cy, double width, double height, float[] v,
                                   bool faded=false, Point[] points=null)
        {
            double dx = width / Grid, dy = height / Grid;
            int n = 0;
            foreach (Point point in points ?? samples)
            {
                double x = cx + (point.X - 6.5) * dx, y = cy + (point.Y - 6.5) * dy;
                int ax = (int)(x - dx*.24), bx = (int)(x + dx*.24);
                int ay = (int)(y - dy*.24), by = (int)(y + dy*.24);
                if (ax < 0 || bx >= p.W || ay < 0 || by >= p.H) return false;
                int a = p.Data[ay*p.W + ax], b = p.Data[ay*p.W + bx];
                int c = p.Data[by*p.W + ax], d = p.Data[by*p.W + bx];
                v[n++] = ((a>>16 & 255)+(b>>16 & 255)+(c>>16 & 255)+(d>>16 & 255))*.25f;
                v[n++] = ((a>>8 & 255)+(b>>8 & 255)+(c>>8 & 255)+(d>>8 & 255))*.25f;
                v[n++] = ((a & 255)+(b & 255)+(c & 255)+(d & 255))*.25f;
            }
            return Normalize(v,faded);
        }

        private float Score(float[] v, float[] scores, Point[] points=null)
        {
            bool inner = points==core, team = points==teamFace;
            int[] edges = inner ? coreNeighbors : team ? teamNeighbors : neighbors;
            float peak = 0;
            for (int i = 0; i < portraits.Count; i++)
            {
                float[][] shapes = inner ? portraits[i].Core : team ? portraits[i].Team : portraits[i].Shape;
                for (int k = 0; k < shapes.Length; k++)
                {
                    float[] z = shapes[k];
                    float a = 0, b = 0, c = 0;
                    for (int j = 0; j < z.Length; j += 3)
                    {
                        a += z[j]*v[j]; b += z[j+1]*v[j+1]; c += z[j+2]*v[j+2];
                    }
                    float match = a+b+c;
                    if (match > scores[i] && match >= .77f && !SimilarEdges(v, z, edges)) match = .70f;
                    if(match>scores[i])scores[i]=match;
                    if(match>peak)peak=match;
                }
            }
            return peak;
        }

        private string Winner(float[] scores, float threshold, float margin)
        {
            float best = 0, next = 0;
            int index = -1;
            for (int i = 0; i < scores.Length; i++)
            {
                float score = scores[i];
                if (score > best) { next = best; best = score; index = i; }
                else if (score > next) next = score;
            }
            return index >= 0 && best >= threshold && best-next >= margin ? portraits[index].Id : null;
        }

        private string Match(Pixels p, Rectangle r, int slot)
        {
            ulong sig = p.Fingerprint(r);
            Cache old = cache[slot];
            if (old != null && old.Signature == sig) return old.Id;
            Cache item = cache[slot] = new Cache { Signature = sig };
            var v = new float[samples.Length*3];
            double x = r.X + r.Width*.5, y = r.Y + r.Height*.5;
            // During the fade, weak contrast can still preserve all edges.
            // Only retry fixed bench slots and require a clear winner below.
            bool faded=!Sample(p, x, y, r.Width*.84, r.Height*.84, v);
            if(faded && (slot>=10 || !Sample(p,x,y,r.Width*.84,r.Height*.84,v,true)))return null;
            var scores = new float[portraits.Count];
            Score(v, scores);
            string strong = Winner(scores, .86f, .13f);
            if (strong != null) return item.Id = strong;
            float highest = 0;
            for (int i = 0; i < scores.Length; i++) highest = Math.Max(highest, scores[i]);
            if (highest >= .43f)
            {
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        if (Sample(p, x + dx*r.Width*.048, y + dy*r.Height*.048, r.Width*.84, r.Height*.84, v,faded))
                            Score(v, scores);
                    }
                item.Id = faded ? Winner(scores,.84f,.13f) : Winner(scores,.77f,.11f);
            }
            if (slot >= 10)
            {
                if (item.Id != null) return item.Id;
                // The face can sit above or below the centre of the team ring
                // by about 5px at 720p. Stay within this row and require a
                // strong match against all champions, including earlier offsets.
                v = new float[teamFace.Length*3];
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (Sample(p, x + dx*r.Width/48.0, y + dy*r.Height/12.0, r.Width*.84, r.Height*.84, v, points:teamFace))
                            Score(v, scores, teamFace);
                return item.Id = Winner(scores, .86f, .13f);
            }
            if (item.Id != null && Winner(scores, .82f, .11f) != null) return item.Id;
            // A weak center match can be a different champion when displaced.
            // Only keep it if it still wins after comparing all offsets.
            string provisional = item.Id;

            // A vertically shifted bench portrait can score poorly at the
            // center even when its facial detail is intact. Retry the tight
            // descriptor at either vertical offset, retaining all competitors.
            for (int dy = -1; dy <= 1; dy++)
                if (Sample(p, x, y + dy*r.Height/16.0, r.Width*.57, r.Height*.57, v, faded))
                    Score(v, scores);
            item.Id = Winner(scores, .82f, .13f);
            if (item.Id != null) return item.Id;

            // At 720p the coarse step is already 2.3 pixels. A one-pixel
            // rounding shift can move fine facial detail between samples.
            // Only retry unresolved bench slots and keep all competing scores.
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if ((dx != 0 || dy != 0) && Sample(p, x + dx, y + dy, r.Width*.84, r.Height*.84, v,faded))
                        Score(v, scores);
            item.Id = Winner(scores, .82f, .13f);
            if(item.Id!=null)return item.Id;

            // Some client portraits are cropped closer than the bundled art.
            // Sample the full slot without reducing edge or uniqueness checks.
            int step=Math.Max(1,(int)Math.Round(r.Width/24.0));
            for(int dy=-1;dy<=1;dy++)
                for(int dx=-1;dx<=1;dx++)
                    if(Sample(p,x+dx*step,y+dy*step,r.Width,r.Height,v,faded))Score(v,scores);
            item.Id=Winner(scores,.84f,.13f);
            if (item.Id != null) return item.Id;

            // Some bench portraits sit well above or below center. The 84%
            // sample reaches 16.54 pixels from center on a 48px tile, so even
            // the largest offset stays within the fingerprinted slot.
            // A bright rim can mask a faded face in the center contrast test.
            // Allow dim samples here but require a strong, distinct winner.
            for (int dy = -7; dy <= 7; dy++)
            {
                if (Math.Abs(dy) < 4) continue;
                for (int dx = -1; dx <= 1; dx++)
                    if (Sample(p, x + dx*r.Width/48.0, y + dy*r.Height/48.0, r.Width*.84, r.Height*.84, v, true))
                        Score(v, scores);
            }
            if (provisional != null && Winner(scores, .77f, .11f) == provisional) return item.Id = provisional;
            item.Id = Winner(scores, .86f, .13f);
            if(item.Id!=null)return item.Id;

            return item.Id = MatchCloseUp(p,r,scores);
        }

        private string MatchCloseUp(Pixels p, Rectangle r, float[] scores)
        {
            // A zoomed portrait can also be panned towards the face. Find the
            // alignment first, then refine it with all champions competing.
            // Even at 11/48 displacement the outer sample stays inside this
            // slot (11/48 + 3.74/14 < 0.5), including the last bench slot.
            var v = new float[core.Length*3];
            double x = r.X + r.Width*.5, y = r.Y + r.Height*.5;
            double sx = r.Width/48.0, sy = r.Height/48.0;
            float best = 0;
            int bx = 0, by = 0;
            for(int dy=-10;dy<=10;dy+=2)
                for(int dx=-10;dx<=10;dx+=2)
                {
                    if(!Sample(p,x+dx*sx,y+dy*sy,r.Width*.93,r.Height*.93,v,true,core))continue;
                    float peak = Score(v,scores,core);
                    if(peak>best){best=peak;bx=dx;by=dy;}
                }
            if(best<.70f)return null;
            foreach(double scale in new[]{.84,.93,1.0})
                for(int dy=by-1;dy<=by+1;dy++)
                    for(int dx=bx-1;dx<=bx+1;dx++)
                        if(Sample(p,x+dx*sx,y+dy*sy,r.Width*scale,r.Height*scale,v,true,core))
                            Score(v,scores,core);
            // For near-perfect matches use the normal bench separation.
            return Winner(scores,.88f,.13f) ?? Winner(scores,.96f,.11f);
        }

        private sealed class Pixels
        {
            internal int W, H;
            internal int[] Data;
            internal Rectangle Bounds { get { return new Rectangle(0, 0, W, H); } }

            internal Pixels(Bitmap b)
            {
                W = b.Width; H = b.Height;
                Data = new int[W*H];
                BitmapData d = b.LockBits(Bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    if (d.Stride == W*4) Marshal.Copy(d.Scan0, Data, 0, W*H);
                    else for (int y = 0; y < H; y++) Marshal.Copy(IntPtr.Add(d.Scan0, y*d.Stride), Data, y*W, W);
                }
                finally { b.UnlockBits(d); }
            }

            internal ulong Fingerprint(Rectangle r)
            {
                ulong h = (ulong)(r.Width*65536 + r.Height);
                int step = Math.Max(1, r.Height / 28);
                for (int y = r.Top; y < r.Bottom; y += step)
                    for (int x = r.Left; x < r.Right; x += step)
                        h = unchecked((h ^ (uint)(Data[y*W+x] & 0xf8f8f8)) * 1099511628211UL);
                return h;
            }

            private static bool Ink(int c, bool gold)
            {
                int r = (c>>16)&255, g = (c>>8)&255, b = c&255;
                return gold ? r > 187 && g > 133 && b < 132 && r-b > 99
                            : r > 155 && g > 135 && b > 82;
            }

            internal bool IsText(Rectangle r, bool gold)
            {
                int count = 0, n = r.Width * r.Height, letterRows = 0;
                for (int y = r.Top; y < r.Bottom; y++)
                {
                    int strokes = 0;
                    bool previous = false;
                    for (int x = r.Left; x < r.Right; x++)
                    {
                        bool ink = Ink(Data[y*W+x], gold);
                        if (ink) { count++; if (!previous) strokes++; }
                        previous = ink;
                    }
                    if (strokes >= 3) letterRows++;
                }
                // A solid gold illustration in the lobby is not a highlighted
                // title. Require strokes on several separate scan lines.
                return letterRows >= Math.Max(2, r.Height/10) &&
                       count > n * (gold ? .017 : .009) && count < n*.44;
            }

            internal bool LooksLikeLabel(Rectangle r)
            {
                int ink = 0, outside = 0;
                for (int y = r.Top; y < r.Bottom; y++)
                    for (int x = r.Left; x < r.Right; x++)
                        if (Ink(Data[y*W+x], false))
                        {
                            ink++;
                            if (y < r.Top + r.Height*.1 || y >= r.Bottom - r.Height*.1) outside++;
                        }
                return ink > 0 && outside*5 < ink;
            }

            // The prompt and title strips fade in with the opening animation.
            // Scale their local copies only, ignoring isolated bright pixels.
            internal void BrightenCaption()
            {
                var levels=new int[256];
                foreach(int color in Data)levels[(color>>8)&255]++;
                int left=Math.Max(8,Data.Length/200), peak=255;
                while(peak>0 && (left-=levels[peak])>0)peak--;
                if(peak<72 || peak>=210)return;
                var lut=new int[256];
                for(int i=0;i<256;i++)lut[i]=Math.Min(255,i*235/peak);
                for(int i=0;i<Data.Length;i++)
                {
                    int c=Data[i];
                    Data[i]=(lut[c>>16&255]<<16) | (lut[c>>8&255]<<8) | lut[c&255];
                }
            }

            // Group bright letter columns by the much larger inter-card gap.
            internal List<Rectangle> CaptionSpans()
            {
                var spans = new List<Rectangle>();
                int start = -1, end = -1;
                for (int x = 0; x <= W; x++)
                {
                    int bright = 0;
                    if (x < W)
                        for (int y = 0; y < H; y++)
                        {
                            int c = Data[y*W+x];
                            if ((c >> 16 & 255) > 150 && (c >> 8 & 255) > 148 && (c & 255) > 122) bright++;
                        }
                    if (start >= 0 && (x == W || x-end > H*.35))
                    {
                        if (end-start > H*.30 && end-start < H*3.15)
                        {
                            int left = Math.Max(0, start-H/9), right = Math.Min(W, end+H/9+1);
                            spans.Add(Rectangle.FromLTRB(left, 0, right, H));
                        }
                        start = -1;
                    }
                    if (bright < Math.Max(2, H/40) || bright > H*.77) continue;
                    if (start < 0) start = x;
                    end = x;
                }
                return spans;
            }
        }

        // OCR is local and optional. Repeated static glyph masks reuse the result.
        private sealed class TextReader
        {
            private readonly OcrEngine engine;
            // Marker, prompt, player, three sets of opening captions, team rows,
            // then the lighter caption masks (independent from the team cache).
            internal const int LightCaption = 12 + TeamSize;
            internal const int ThinCaption = LightCaption + 3;
            internal const int FocusedCaption = ThinCaption + 3; // Same thin mask, tighter vertical crop.
            private readonly Cache[] prior = new Cache[FocusedCaption + 3];
            internal void ForgetPlayer(bool all)
            {
                if(all){Array.Clear(prior,0,prior.Length);return;}
                prior[2]=null; Array.Clear(prior,12,TeamSize);
            }

            internal TextReader()
            {
                try { engine = OcrEngine.TryCreateFromLanguage(new Language("zh-CN")); }
                catch (Exception) { } // No Chinese OCR language pack: keep portrait recognition.
            }

            internal string Read(Pixels p, Rectangle r, int index, bool gold,bool refresh=false)
            {
                if (engine == null) return "";
                int cutoff = index >= ThinCaption ? 278 : index >= LightCaption ? 244 : 216;
                int threshold = index >= ThinCaption ? 210 : index >= LightCaption ? 180 : 145;
                bool team = index >= 12 && index < LightCaption;
                ulong h = (ulong)(r.Width*65536 + r.Height);
                for (int y = r.Top; y < r.Bottom; y++)
                    for (int x = r.Left; x < r.Right; x++)
                    {
                        int c = p.Data[y*p.W + x];
                        int v = gold ? c>>16 & 255 : c>>8 & 255;
                        h = unchecked((h ^ (v > threshold ? 1UL : 0UL)) * 1099511628211UL);
                    }
                Cache hit = prior[index];
                if (!refresh && hit != null && hit.Signature == h) return hit.Id;
                bool repeat = index >= 9 && index < 12;
                double target = index < 3 || team ? 80.0 : 135.0;
                int scale = index >= 6 && index < 9 ? 1 : Math.Max(1, Math.Min(4, (int)Math.Round(target / r.Height)));
                int width = r.Width*scale;
                int w = (width*(repeat ? 2 : 1)+27) & ~3, height = r.Height*scale+24;
                byte[] image = new byte[w*height];
                for (int k = 0; k < image.Length; k++) image[k] = 255;
                for (int y = 0; y < r.Height*scale; y++)
                    for (int x = 0; x < width; x++)
                    {
                        int left = r.X+x/scale, top = r.Y+y/scale;
                        int right = Math.Min(left+1,r.Right-1), bottom = Math.Min(top+1,r.Bottom-1);
                        int sx = x%scale, sy = y%scale, channel = gold ? 16 : 8;
                        int a = (p.Data[top*p.W+left] >> channel & 255)*(scale-sx) +
                                (p.Data[top*p.W+right] >> channel & 255)*sx;
                        int b = (p.Data[bottom*p.W+left] >> channel & 255)*(scale-sx) +
                                (p.Data[bottom*p.W+right] >> channel & 255)*sx;
                        int v = (a*(scale-sy) + b*sy)/(scale*scale);
                        int offset = (y+12)*w+x+12;
                        image[offset] = (byte)Math.Max(0, Math.Min(255, (cutoff-v)*2));
                        if (repeat) image[offset+width] = image[offset];
                    }
                try
                {
                    string value;
                    using (var writer = new DataWriter())
                    {
                        writer.WriteBytes(image);
                        using (var bitmap = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),
                                   BitmapPixelFormat.Gray8, w, height, BitmapAlphaMode.Ignore))
                        {
                            var done = new TaskCompletionSource<bool>();
                            var operation = engine.RecognizeAsync(bitmap);
                            operation.Completed = (op, status) => done.TrySetResult(true);
                            if (!done.Task.Wait(team ? 200 : 1600)) { operation.Cancel(); return ""; }
                            value = Clean(operation.GetResults().Text);
                        }
                    }
                    prior[index] = new Cache { Signature = h, Id = value };
                    return value;
                }
                catch (Exception) { return ""; }
            }
        }

        // The in-game HUD occupies a strip to the left of screen center.
        internal static Rectangle HudArea(Size client)
        {
            // Anchor to height so an ultrawide monitor does not move the search
            // into the left side of the map. A missing or relocated HUD is fine.
            int cx = client.Width/2, h = client.Height;
            return Rectangle.FromLTRB(Math.Max(0, cx-(int)(h*.43)), (int)(h*.838),
                                      Math.Max(0, cx-(int)(h*.055)), h);
        }

        private struct Ring
        {
            internal int X, Y, R, Weight;
        }

        private static List<Ring> Circles(Pixels p, int step)
        {
            // Low-resolution concentric contrast, one vote per direction. Retain
            // only distinct rings before trying the much costlier icon classifier.
            int w = p.W/step, h = p.H/step;
            int[] luma = new int[w*h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int c = p.Data[(y*step+step/2)*p.W + x*step+step/2];
                    luma[y*w+x] = ((c >> 16 & 255) + 2*(c>>8 & 255) + (c&255))/4;
                }
            var candidates = new List<Ring>();
            const int rays = 20;
            var inner = new int[rays];
            var outer = new int[rays];
            for (int r = Math.Max(5, h*12/100); r <= h*35/100; r++)
            {
                for (int i = 0; i < rays; i++)
                {
                    double a = i * (2*Math.PI/rays);
                    inner[i] = (int)Math.Round((r-1)*Math.Cos(a)) + w*(int)Math.Round((r-1)*Math.Sin(a));
                    outer[i] = (int)Math.Round((r+1)*Math.Cos(a)) + w*(int)Math.Round((r+1)*Math.Sin(a));
                }
                // The disk sits just above the bottom edge. Small rings well
                // inside a larger portrait can otherwise resemble other heroes.
                for (int y = Math.Max(Math.Max(r+1, h/3), h-2*r); y < h-r-1; y++)
                    for (int x = r+1; x < w-r-1; x++)
                    {
                        int total = 0, hits = 0, offset = y*w+x;
                        for (int i = 0; i < rays; i++)
                        {
                            int delta = Math.Abs(luma[offset+outer[i]] - luma[offset+inner[i]]);
                            if (delta > 22) hits++;
                            total += Math.Min(90, delta);
                        }
                        if (hits < 13 || total < 720) continue;
                        int weight = total + 32*hits;
                        if (candidates.Count == 22 && candidates[21].Weight >= weight) continue;
                        int k = 0;
                        for (; k < candidates.Count; k++)
                        {
                            Ring old = candidates[k];
                            if (Math.Abs(x-old.X) <= 2 && Math.Abs(y-old.Y) <= 2 && Math.Abs(r-old.R) <= 3) break;
                        }
                        if (k < candidates.Count)
                        {
                            if (candidates[k].Weight >= weight) continue;
                            candidates.RemoveAt(k);
                        }
                        k = 0;
                        while (k < candidates.Count && candidates[k].Weight > weight) k++;
                        candidates.Insert(k, new Ring { X=x, Y=y, R=r, Weight=weight });
                        if (candidates.Count > 22) candidates.RemoveAt(22);
                    }
            }
            return candidates;
        }

        internal string ReadHud(Bitmap cropped, Size client)
        {
            if (portraits.Count == 0 || client.Height < 480 || !Fits(cropped, HudArea(client))) return null;
            Pixels p = new Pixels(cropped);
            int step = Math.Max(1, (int)Math.Round(client.Height / 360.0));
            var scores = new float[portraits.Count];
            var v = new float[samples.Length*3];
            var shortlist = new List<Ring>();
            var local = new float[portraits.Count];
            foreach (Ring ring in Circles(p, step))
            {
                double side = 1.66 * ring.R * step;
                if (!Sample(p, (ring.X+.5)*step, (ring.Y+.5)*step, side, side, v)) continue;
                Array.Clear(local, 0, local.Length);
                Score(v, local);
                float best = 0;
                for (int i = 0; i < scores.Length; i++)
                {
                    scores[i] = Math.Max(scores[i], local[i]);
                    best = Math.Max(best, local[i]);
                }
                if (best > .64f && shortlist.Count < 4) shortlist.Add(ring);
            }
            string strong = Winner(scores, .86f, .14f);
            if (strong != null) return strong;
            // Small portraits can fall between the first offsets. Refine
            // only unresolved circles, retaining scores for all other heroes.
            for(int pass=0;pass<2;pass++)
            {
                foreach (Ring ring in shortlist)
                {
                    double side = (pass==0 ? 1.62 : 1.66) * ring.R * step;
                    double offset = ring.R * (pass==0 ? .108 : .08);
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if(pass==1 && dx==0 && dy==0)continue;
                            double x = (ring.X + .5 + dx*offset)*step;
                            double y = (ring.Y + .5 + dy*offset)*step;
                            if (Sample(p, x, y, side, side, v)) Score(v, scores);
                        }
                }
                string winner=pass==0 ? Winner(scores,.82f,.13f) : Winner(scores,.86f,.14f);
                if(winner!=null)return winner;
            }
            return null;
        }
    }
}
