using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
using System.Reflection;
using Tide;

class PentakillCards
{
    private static readonly string[] Qwe={"重型","力量","鞭挞"};
    private static readonly string[] Qwer={"重型","力量","鞭挞","厄运"};
    private static readonly string[] All={"3170","3171","3172","3173"};
    private static readonly Dictionary<string,string> Catalog=new Dictionary<string,string>{
        {"3018","大腕"},{"3132","王冠之重"},{"3081","命运之武器"}
    };
    private static int passed;

    private static void Check(bool ok,string what)
    {
        if(!ok){ Console.Error.WriteLine("FAIL "+what); Environment.Exit(1); }
        ++passed;
    }

    private static Bitmap Titles(Size size,string[] words,string fontName="Microsoft YaHei",FontStyle style=FontStyle.Bold)
    {
        var rect=CardReader.Band(size);
        var anchors=CardReader.Anchors(size,words.Length);
        var band=new Bitmap(rect.Width,rect.Height);
        float scale=size.Height/1080f;
        using(var g=Graphics.FromImage(band))
        using(var font=new Font(fontName,21*scale,style,GraphicsUnit.Pixel))
        using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center}){
            g.Clear(Color.FromArgb(31,34,47));
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            for(int i=0;i<words.Length;i++){
                int x=anchors[i].X-rect.X;
                foreach(int direction in new[]{-1,1})
                    g.FillRectangle(Brushes.Wheat,x+direction*154*scale-4*scale,0,8*scale,band.Height);
                if(!String.IsNullOrEmpty(words[i]))
                    g.DrawString(words[i],font,Brushes.Ivory,x,444*scale-rect.Y,fmt);
            }
        }
        return band;
    }

    private static void Verify(Size size,string[] labels,string[] text,string[] expected)
    {
        int calls=0;
        var reader=new CardReader(Catalog,(sheet,count,timeout)=>{
            calls++;
            if(count==1)return new[]{""};
            Check(count==labels.Length,"offer width");
            return (string[])text.Clone();
        });
        using(var band=Titles(size,labels)){
            foreach(bool icons in new[]{true,false}){
                var offer=reader.Read(band,size,icons);
                Check(offer.SequenceEqual(expected),"unexpected offer ["+String.Join(",",offer)+"] for "+String.Join(",",text));
                Check(CardReader.IsPentakill(offer)==(expected.Length>0),"map signal");
                Check(!reader.NeedsIconCheck,"ordinary icon check for a map offer");
                if(expected.Length==0)continue;
                int prior=calls;
                offer[0]="";
                Check(reader.Read(band,size,icons).SequenceEqual(expected) && prior==calls,"unstable cached offer");
                reader.ForgetOffer();
                Check(reader.Read(band,size,icons).SequenceEqual(expected) && calls>prior,"rescan");
            }
        }
    }

    private static void OrdinaryRecovery()
    {
        var size=new Size(1920,1080);
        var words=new[]{"属性叠属性！","循环往复","溢流"};
        var ids=new[]{"1403","1068","1311"};
        var names=new Dictionary<string,string>(Catalog);
        for(int i=0;i<words.Length;i++)names.Add(ids[i],words[i]);
        var reader=new CardReader(names);
        // Reproduce an omitted exclamation mark and a missing short line
        // in Stack, leaving real Windows OCR active on the original pixels.
        int calls=0;
        Func<byte[],int,int,string[]> missed=(sheet,count,timeout)=>{
            ++calls;
            return count==1 ? new[]{""} : new[]{"属性叠属性","循环往复",""};
        };
        typeof(CardReader).GetField("readText",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(reader,missed);
        using(var band=Titles(size,words,"SimSun",FontStyle.Regular)){
            var found=reader.Read(band,size);
            Console.WriteLine("Ordinary title recovery [{0}]",String.Join(",",found));
            Check(found.SequenceEqual(ids) && reader.NeedsIconCheck,"missed raw title or skipped icon verification");
            int prior=calls;
            Check(reader.Read(band,size).SequenceEqual(ids) && prior==calls,"unchanged offer triggered more OCR");
        }
        foreach(string rejected in new[]{"","力量",words[1]}){
            reader.ForgetOffer();
            using(var band=Titles(size,new[]{words[0],words[1],rejected},"SimSun",FontStyle.Regular)){
                var found=reader.Read(band,size);
                Check(found.SequenceEqual(new[]{"1403","1068",""}),"accepted empty, map or duplicate title "+rejected);
            }
        }
    }

    [MTAThread]
    static void Main()
    {
        string[] empty=new string[0],first=All.Take(3).ToArray();
        Check(!CardReader.IsPentakill(null) && !CardReader.IsPentakill(empty),"no offer");
        Check(!CardReader.IsPentakill(new[]{"3018",null,"3132"}),"ordinary cards");
        Check(CardReader.IsPentakill(new[]{"","3171",""}),"single visible badge still stays separate");
        for(int i=0;i<All.Length;i++)
            Check(CardReader.PentakillLabel(All[i])=="QWER"[i]+" "+Qwer[i],"skill name "+i);
        Check(CardReader.PentakillLabel("3018")=="技能强化","unknown skill");
        foreach(int h in new[]{720,1080,1440}){
            var size=new Size(h*16/9,h);
            Verify(size,Qwe,Qwe,first);
            Verify(size,Qwer,Qwer,All);
            Verify(size,Qwe,new[]{"重 型","","鞭 挞"},first);
            Verify(size,Qwe,new[]{"","力量","鞭挞"},first);
            Verify(size,Qwe,new[]{"重型","力量",""},new[]{"3170","3171",""});
            Verify(size,Qwe,new[]{"重型","","厄运"},new[]{"3170","","3173"});
            Verify(size,new[]{"重型","","鞭挞"},new[]{"重型","","鞭挞"},new[]{"3170","","3172"});
            for(int skip=0;skip<3;skip++){
                var words=Qwer.Where((name,i)=>i!=skip).ToArray();
                Verify(size,words,words,All.Where((id,i)=>i!=skip).ToArray());
            }
            Verify(size,Qwe,new[]{"重型","",""},empty);
            Verify(size,Qwe,new[]{"重型","大腕","鞭挞"},empty);
            Verify(size,Qwe,new[]{"重型","力量","力量"},empty);
            Verify(size,Qwe,new[]{"鞭挞","力量","重型"},empty);
            Verify(size,Qwer,new[]{"重型","鞭挞","","厄运"},empty);
            var engine=new CardReader(Catalog);
            Check(!engine.Status.Contains("安装") && !engine.Status.Contains("无法启动"),"missing Chinese OCR");
            foreach(var words in new[]{Qwe,Qwer}){
                using(var b=Titles(size,words)){
                    var match=engine.Read(b,size);
                    Console.WriteLine("{0}p x{1} [{2}]",h,words.Length,String.Join(",",match));
                    if(!CardReader.IsPentakill(match))match=engine.Read(b,size);
                    Check(match.SequenceEqual(All.Take(words.Length)) && !engine.NeedsIconCheck,"Windows OCR map "+h+"p");
                    Check(engine.Read(b,size).SequenceEqual(match),"Windows OCR cache");
                }
            }
            using(var band=Titles(size,new[]{"大腕","王冠之重","命运之武器"})){
                var normal=engine.Read(band,size,true,All);
                Check(!CardReader.IsPentakill(normal) && engine.NeedsIconCheck,"map state leaked into ordinary offer");
            }
        }
        OrdinaryRecovery();
        Console.WriteLine("Pentakill card checks passed: "+passed);
    }
}
