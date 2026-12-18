using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Tide;

class OfferIcons
{
    static Dictionary<string,int> cells;
    static Bitmap atlas;
    static Dictionary<string,string> names;
    static void Check(bool ok,string message)
    {
        if(!ok){Console.Error.WriteLine(message);Environment.Exit(1);}
    }
    static Bitmap Icons(Size size,string[] ids)
    {
        var rect=CardReader.IconBand(size);
        var img=new Bitmap(rect.Width,rect.Height);
        var centers=CardReader.Anchors(size,ids.Length);
        using(var g=Graphics.FromImage(img)){
            g.Clear(Color.FromArgb(24,31,42));
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            for(int i=0;i<ids.Length;i++){
                if(ids[i]=="")continue;
                int k=cells["augments/"+ids[i]],side=(int)Math.Round(.088*size.Height);
                int x=centers[i].X-rect.X-side/2, y=(int)Math.Round(.313*size.Height)-rect.Y-side/2;
                g.DrawImage(atlas,new Rectangle(x,y,side,side),k%24*52+1,k/24*52+1,50,50,GraphicsUnit.Pixel);
            }
        }
        return img;
    }
    static Bitmap Titles(Size size,string[] ids)
    {
        var rect=CardReader.Band(size);
        var img=new Bitmap(rect.Width,rect.Height);
        var centers=CardReader.Anchors(size,ids.Length);
        using(var g=Graphics.FromImage(img))
        using(var font=new Font("Microsoft YaHei",(float)(26*size.Height/1080.0),FontStyle.Bold,GraphicsUnit.Pixel))
        using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center}){
            g.Clear(Color.FromArgb(38,39,52));
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            for(int i=0;i<ids.Length;i++)
                g.DrawString(names[ids[i]],font,Brushes.Ivory,centers[i].X-rect.X,(float)(size.Height*.41-rect.Y),fmt);
        }
        return img;
    }
    [MTAThread]
    static int Main(string[] args)
    {
        string root=args[0];
        var js=new JavaScriptSerializer{MaxJsonLength=33554432};
        var stats=js.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(root,"data","stats.json")));
        var aug=(Dictionary<string,object>)stats["augments"];
        names=aug.ToDictionary(p=>p.Key,p=>(string)((Dictionary<string,object>)p.Value)["name"]);
        cells=js.Deserialize<Dictionary<string,int>>(File.ReadAllText(Path.Combine(root,"assets","overlay.json")));
        atlas=new Bitmap(Path.Combine(root,"assets","overlay.png"));
        var verifier=new OfferIconReader(root);
        // 大腕 and 王冠之重 have distinctive outlines. 命运之武器 shares
        // its central symbol with multiple cards in the bundled atlas.
        string[] ids={"3018","3132","3081"};
        foreach(int height in new[]{720,1080,1440}){
            var size=new Size(height*16/9,height);
            var sw=Stopwatch.StartNew();
            using(var strip=Icons(size,ids)){
                var result=verifier.Verify(strip,size,ids,0);
                Check(result.SequenceEqual(ids),"Unexpected veto of exact title");
                var swapped=verifier.Verify(strip,size,new[]{"3132","3018","3081"},0);
                Console.WriteLine("{0}p conflict output [{1}] after {2}ms",height,String.Join(",",swapped),sw.ElapsedMilliseconds);
                Check(swapped[0]=="" && swapped[1]=="" && swapped[2]=="3081","Conflicting glyph must not replace OCR with a new ID");
                var approx=verifier.Verify(strip,size,ids,7);
                Check(approx[0]=="3018" && approx[1]=="3132" && approx[2]=="","Approximate OCR needs a distinct icon");
                var partial=verifier.Verify(strip,size,new[]{"3018","","3081"},0);
                Check(partial[1]=="","Icon alone must not create a new ID");
            }
            string[] four={"3081","3048","1058","1029"};
            using(var strip=Icons(size,new[]{"1205","1337","1058","1029"})){
                Check(verifier.Verify(strip,size,four,0).SequenceEqual(four),"Ambiguous weapon glyph overrode exact text or wrong four-card layout");
                Check(verifier.Verify(strip,size,four,2)[1]=="","Duplicate glyph resolved an uncertain title");
            }
            using(var strip=Icons(size,new[]{"3132","3048","1058","3018"})){
                var checkedFour=verifier.Verify(strip,size,four,0);
                Check(checkedFour[0]=="" && checkedFour[3]=="" && checkedFour[1]=="3048" && checkedFour[2]=="1058","Outer four-card slots were not checked");
            }
            using(var blank=Icons(size,new[]{"","",""})){
                Check(verifier.Verify(blank,size,ids,0).SequenceEqual(ids),"Blank patch vetoed exact OCR");
                Check(verifier.Verify(blank,size,ids,7).All(String.IsNullOrEmpty),"Blank patch supported an uncertain title");
            }
        }
        var screen=new Size(1920,1080);
        var reader=new CardReader(names);
        using(var band=Titles(screen,ids))
        using(var conflicting=Icons(screen,new[]{"3132","3132","3081"})){
            var observed=reader.Read(band,screen);
            Console.WriteLine("Actual title OCR: [{0}]",String.Join(",",observed));
            if(reader.Status.Contains("安装") || reader.Status.Contains("无法启动")){
                Console.WriteLine("Windows zh-CN OCR unavailable; title cache integration skipped.");
            } else {
                Check(reader.NeedsIconCheck && observed.Length==3 && observed[0]==ids[0],"First title read was not recognized");
                var checkedIds=reader.VerifyIcons(conflicting,screen,observed,root);
                Check(checkedIds[0]=="" && !reader.NeedsIconCheck,"Conflict not rejected");
                Check(reader.Read(band,screen).SequenceEqual(checkedIds) && !reader.NeedsIconCheck,"Unchanged title replayed a vetoed ID");
                reader.ForgetOffer();
                Check(reader.Read(band,screen)[0]==ids[0] && reader.NeedsIconCheck,"Manual rescan did not invalidate verification");
                using(var blank=new Bitmap(band.Width,band.Height))reader.Read(blank,screen);
                Check(reader.Read(band,screen)[0]==ids[0] && reader.NeedsIconCheck,"New offer did not request verification");
                // Simulate a single OCR substitution without relying on the
                // Windows text recognizer to misread any particular letter.
                var nearNames=new Dictionary<string,string>(names);
                nearNames["3132"]="王冠之力";
                var near=new CardReader(nearNames);
                var pending=near.Read(band,screen);
                Check(near.NeedsIconCheck && pending.Length==3 && pending[1]=="","Tentative text leaked before verification");
                using(var matching=Icons(screen,ids)){
                    var supported=near.VerifyIcons(matching,screen,pending,root);
                    Check(supported.SequenceEqual(ids),"Unique glyph did not support a one-character OCR correction");
                    Check(near.Read(band,screen).SequenceEqual(ids) && !near.NeedsIconCheck,"Supported correction was not cached");
                }
            }
        }
        // Rotate a short title and the shared weapon glyph through all four
        // slots. Different Windows OCR versions may abstain on different text.
        // Count those separately from misidentification and layout failures.
        if(!reader.Status.Contains("安装") && !reader.Status.Contains("无法启动")){
            string[] set={"3018","3132","3081","1058"};
            int correct=0, blankSlots=0;
            foreach(int height in new[]{720,1080,1440}){
                var size=new Size(height*16/9,height);
                for(int shift=0;shift<4;shift++){
                    var cards=set.Skip(shift).Concat(set.Take(shift)).ToArray();
                    reader.ForgetOffer();
                    using(var band=Titles(size,cards))
                    using(var strip=Icons(size,cards)){
                        var result=reader.VerifyIcons(strip,size,reader.Read(band,size),root);
                        Console.WriteLine("Four cards {0}p expected [{1}] read [{2}]",height,String.Join(",",cards),String.Join(",",result));
                        Check(result.Length==4,"Four-card layout was not detected");
                        for(int i=0;i<4;i++){
                            if(String.IsNullOrEmpty(result[i])){blankSlots++;continue;}
                            Check(result[i]==cards[i],"Wrong ID on a four-card offer");
                            correct++;
                        }
                        Check(result.Count(id=>!String.IsNullOrEmpty(id))>=2,"Not enough titles to show an offer");
                        Check(reader.Read(band,size).SequenceEqual(result),"Unstable four-card observations");
                    }
                }
            }
            Console.WriteLine("Four cards: correct={0}, blank={1}, wrong=0",correct,blankSlots);
        }
        atlas.Dispose();
        Console.WriteLine("Offer cross-check passed");
        return 0;
    }
}
