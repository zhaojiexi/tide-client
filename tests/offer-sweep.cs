using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Tide;
using Windows.Globalization;
using Windows.Media.Ocr;

// Exercise the installed Windows recognizer on synthetic offers. No client,
// screenshots or injected OCR answers are needed.
class OfferSweep
{
    static string[] Scan(CardReader reader, string root, Size size, Bitmap band, Bitmap icons, string[] confirmed)
    {
        var titles = reader.Read(band, size, true, confirmed);
        if (reader.Status.Contains("不可用") || reader.Status.Contains("无法启动") || reader.Status.Contains("安装"))
            throw new Exception(reader.Status);
        return reader.NeedsIconCheck ? reader.VerifyIcons(icons, size, titles, root) : titles;
    }

    static int Run(CardReader reader, string root, string[] ids, int height, int count, bool compact, StreamWriter csv)
    {
        var size = new Size(height*16/9, height);
        string style = compact ? "compact" : "standard";
        int blank=0, wrong=0, recovered=0, layout=0;
        // A cyclic window puts every ordinary augment in every position once.
        for (int start=0; start<ids.Length; start++)
        {
            var expected = Enumerable.Range(0,count).Select(i=>ids[(start+i)%ids.Length]).ToArray();
            reader.ForgetOffer();
            using (var band = OfferIcons.Titles(size,expected,compact:compact))
            using (var icons = OfferIcons.Icons(size,expected,compact))
            {
                var first = Scan(reader,root,size,band,icons,null);
                var seen = first;
                if (first.Length!=count || first.Any(String.IsNullOrEmpty))
                {
                    // A partial offer can retry missing titles after two identical
                    // observations. Never supply expected IDs as confirmations.
                    seen = Scan(reader,root,size,band,icons,null);
                    if (seen.Length==count && seen.SequenceEqual(first) && seen.Count(id=>!String.IsNullOrEmpty(id))>=2)
                        seen = Scan(reader,root,size,band,icons,seen);
                }
                if ((first.Length!=0 && first.Length!=count) || seen.Length!=count) layout++;
                for (int i=0; i<count; i++)
                {
                    string initial = first.ElementAtOrDefault(i) ?? "";
                    string got = seen.ElementAtOrDefault(i) ?? "";
                    string outcome = "correct";
                    if ((initial!="" && initial!=expected[i]) || (got!="" && got!=expected[i]))
                    {
                        wrong++;
                        outcome = "wrong";
                    }
                    else if (got=="") { blank++; outcome="blank"; }
                    else if (initial=="") { recovered++; outcome="recovered"; }
                    if (outcome=="blank" || outcome=="wrong")
                        Console.WriteLine("{0} {1}p x{2} slot={3} expected={4}/{5} first={6} final={7} {8}",
                            outcome,height,count,i+1,expected[i],OfferIcons.names[expected[i]],initial,got,style);
                    csv.WriteLine("{0},{1},{2},{3},{4},{5},{6},{7},{8}",
                        style,count,height,start,i+1,expected[i],initial,got,outcome);
                }
            }
        }
        csv.Flush();
        Console.WriteLine("{0}p x{1} slots={2} correct={3} (recovered={4}) blank={5} wrong={6} layoutErrors={7} {8}",
            height,count,count*ids.Length,count*ids.Length-blank-wrong,recovered,blank,wrong,layout,style);
        return blank+wrong+layout;
    }

    [MTAThread]
    static int Main(string[] args)
    {
        try
        {
            var timer = Stopwatch.StartNew();
            if (!OcrEngine.IsLanguageSupported(new Language("zh-CN")))
                throw new Exception("Windows zh-CN OCR is required for the offer sweep.");
            string root=args[0];
            var js = new JavaScriptSerializer { MaxJsonLength=int.MaxValue };
            var stats = js.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(root,"data","stats.json")));
            var catalog = (Dictionary<string,object>)stats["augments"];
            OfferIcons.names = catalog.Where(p=>!CardReader.IsPentakillId(p.Key))
                .ToDictionary(p=>p.Key,p=>(string)((Dictionary<string,object>)p.Value)["name"]);
            OfferIcons.cells = js.Deserialize<Dictionary<string,int>>(File.ReadAllText(Path.Combine(root,"assets","overlay.json")));
            var ids = OfferIcons.names.Keys.OrderBy(int.Parse).ToArray();
            if (ids.Length<4) throw new Exception("Expected at least four ordinary augments.");
            var reader = new CardReader(OfferIcons.names);
            int errors=0;
            Console.WriteLine("Testing {0} ordinary augments, {1} slot checks. CSV: {2}",ids.Length,ids.Length*42,args[1]);
            using (OfferIcons.atlas = new Bitmap(Path.Combine(root,"assets","overlay.png")))
            using (var csv = new StreamWriter(args[1],false,new UTF8Encoding(true)))
            {
                csv.WriteLine("style,slots,height,frame,position,expectedId,firstId,observedId,outcome");
                foreach (bool compact in new[]{true,false})
                foreach (int height in new[]{1080,720,1440})
                foreach (int count in new[]{3,4})
                    errors += Run(reader,root,ids,height,count,compact,csv);
            }
            Console.WriteLine("{0} offer sweep in {1:F1}s",errors==0?"PASS":"FAIL",timer.Elapsed.TotalSeconds);
            return errors==0 ? 0 : 1;
        }
        catch (Exception ex) { Console.Error.WriteLine("FAIL "+ex.Message); return 1; }
    }
}
