using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Tide;

class OfferIcons
{
    internal static Dictionary<string,int> cells;
    internal static Bitmap atlas;
    internal static Dictionary<string,string> names;
    static void Check(bool ok,string message)
    {
        if(!ok){Console.Error.WriteLine(message);Environment.Exit(1);}
    }
    internal static Bitmap Icons(Size size,string[] ids,bool compact=false)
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
                int k=cells["augments/"+ids[i]],side=(int)Math.Round((compact?.128:.088)*size.Height);
                int x=centers[i].X-rect.X-side/2, y=(int)Math.Round((compact?.288:.313)*size.Height)-rect.Y-side/2;
                g.DrawImage(atlas,new Rectangle(x,y,side,side),k%24*52+1,k/24*52+1,50,50,GraphicsUnit.Pixel);
            }
        }
        return img;
    }
    internal static Bitmap Titles(Size size,string[] ids,int offset=0,bool tags=false,bool compact=false,bool thin=false)
    {
        var rect=CardReader.Band(size);
        var img=new Bitmap(rect.Width,rect.Height);
        var centers=CardReader.Anchors(size,ids.Length);
        using(var g=Graphics.FromImage(img))
        using(var font=new Font("Microsoft YaHei",(float)((thin?(compact?19:25):(compact?20:26))*size.Height/1080.0),
                                thin?FontStyle.Regular:FontStyle.Bold,GraphicsUnit.Pixel))
        using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center}){
            g.Clear(compact?Color.FromArgb(4,18,21):Color.FromArgb(38,39,52));
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            for(int i=0;i<ids.Length;i++){
                if(String.IsNullOrEmpty(ids[i]))continue;
                float x=centers[i].X-rect.X, y=(float)(size.Height*(compact?.412:.41)-rect.Y)+offset;
                g.DrawString(names[ids[i]],font,thin?Brushes.LightGray:Brushes.Ivory,x,y,fmt);
                if(thin)
                    foreach(int side in new[]{-1,1})
                        g.FillRectangle(Brushes.LightGray,x+side*size.Height*.142f-1,0,2,rect.Height);
                if(compact || (tags && i<2)){
                    float w=size.Height*.032f;
                    g.FillRectangle(Brushes.Ivory,x-w/2,y+size.Height*.018f,w,size.Height*.013f);
                    if(i==0)g.FillRectangle(Brushes.Ivory,x+w*.65f,y+size.Height*.018f,w,size.Height*.013f);
                }
            }
        }
        return img;
    }
    static void KdaTitles(string root)
    {
        var size=new Size(1920,1080);
        var cards=new[]{"3085","1105","1386"};
        using(var band=Titles(size,cards,0,true))
        using(var strip=Icons(size,cards))
        using(var conflict=Icons(size,new[]{"3085","1105","3132"})){
            foreach(string title in new[]{"转得我眩晕了","转得我眩暈了","轉得我眩暈了"}){
                var reader=new CardReader(names,(sheet,count,timeout)=>{
                    Check(count==3,"Unexpected retry for a complete K/DA heading");
                    return new[]{names["3085"],names["1105"],title};
                });
                var first=reader.Read(band,size);
                Check(first.SequenceEqual(cards),"K/DA offer lost an exact heading "+title);
                Check(reader.VerifyIcons(strip,size,first,root).SequenceEqual(cards),"K/DA icon rejected "+title);
                reader.ForgetOffer();
                Check(reader.VerifyIcons(conflict,size,reader.Read(band,size),root)[2]=="","K/DA title bypassed a distinct icon conflict");
            }
        }
        Console.WriteLine("PASS K/DA offer, alternate glyphs and conflicting artwork");
    }
    static void SeparatorTitles(string root)
    {
        var size=new Size(1920,1080);
        var cards=new[]{"2026","2018","1136"};
        using(var band=Titles(size,cards,0,true))
        using(var strip=Icons(size,cards))
        using(var conflict=Icons(size,new[]{"2026","3132","1136"})){
            foreach(string raw in new[]{"纯粹主义者 - 术师","纯粹主义者—术师","纯粹主义者术师","纯粹主义者一术师"}){
                var reader=new CardReader(names,(sheet,count,timeout)=>new[]{names["2026"],raw,names["1136"]});
                Check(reader.VerifyIcons(strip,size,reader.Read(band,size),root).SequenceEqual(cards),"Missed separator "+raw);
                reader.ForgetOffer();
                Check(reader.VerifyIcons(conflict,size,reader.Read(band,size),root)[1]=="","Separator bypassed icon veto");
            }
            // A genuine 一 takes precedence, including a future catalog match.
            var extra=new Dictionary<string,string>(names){{"9001","纯粹主义者一术师"},{"9002","霜—焰"}};
            var exact=new CardReader(extra,(sheet,count,timeout)=>new[]{"一起抱抱","纯粹主义者一术师","霜一焰"});
            Check(exact.Read(band,size).SequenceEqual(new[]{"3149","9001","9002"}),"Literal 一 or new dash title lost");
            var misplaced=new CardReader(names,(sheet,count,timeout)=>count==1?new[]{""}:
                new[]{names["2026"],"纯粹一主义者术师",names["1136"]});
            Check(misplaced.Read(band,size)[1]=="","Removed 一 outside a catalog separator");
        }
        Console.WriteLine("PASS catalog separators, literal 一, collision and conflicting icon");
    }
    static void PrismaticTitles(string root)
    {
        var size=new Size(1920,1080);
        foreach(var cards in new[]{new[]{"1041","1329","1194"},new[]{"1041","3132","1329","1194"}}){
            var raw=cards.Select(id=>(id=="3132" ? "" : "丨")+names[id]).ToArray();
            var reader=new CardReader(names,(sheet,count,timeout)=>{
                Check(count==cards.Length,"Prismatic title required isolated OCR");
                return raw;
            });
            using(var band=Titles(size,cards))
            using(var icons=Icons(size,cards)){
                var first=reader.Read(band,size);
                Check(first.SequenceEqual(cards) && reader.NeedsIconCheck,"Prismatic first pass missed a title");
                Check(reader.VerifyIcons(icons,size,first,root).SequenceEqual(cards),"Prismatic slot mismatch");
                if(cards.Length==3){
                    reader.ForgetOffer();
                    using(var conflict=Icons(size,new[]{"1041","3132","1194"}))
                        Check(reader.VerifyIcons(conflict,size,reader.Read(band,size),root)[1]=="","Border bypassed icon veto");
                }
            }
        }
        Console.WriteLine("PASS glowing borders on all three titles and mixed four-card offers");
    }
    static void DonationTitle(string root)
    {
        var size=new Size(1920,1080);
        var cards=new[]{"1116","1384","3131"};
        using(var band=Titles(size,cards))
        using(var strip=Icons(size,cards))
        using(var conflict=Icons(size,new[]{"1116","3018","3131"})){
            foreach(string raw in new[]{"捐赠","捐贈","1捐贈","１ 捐 贈","1捐赠","丨捐赠"}){
                var probe=new CardReader(names,(sheet,count,timeout)=>{
                    Check(count==3,"Normalized donation title unnecessarily retried");
                    return new[]{names["1116"],raw,names["3131"]};
                });
                var found=probe.Read(band,size);
                Check(found.SequenceEqual(cards) && probe.NeedsIconCheck,"Donation normalization failed "+raw);
                Check(probe.VerifyIcons(strip,size,found,root).SequenceEqual(cards),"Matching donation icon rejected");
                probe.ForgetOffer();
                Check(probe.VerifyIcons(conflict,size,probe.Read(band,size),root)[1]=="","Donation bypassed conflicting icon");
            }
            foreach(string raw in new[]{"2捐贈","11捐贈","捐贈1","1大腕","1力量","贈",
                    "丨大腕","丨丨精怪魔法","精怪丨魔法","精怪魔法丨","一精怪魔法","I精怪魔法"}){
                var probe=new CardReader(names,(sheet,count,timeout)=>count==1 ?
                    new[]{""} : new[]{names["1116"],raw,names["3131"]});
                Check(probe.Read(band,size).SequenceEqual(new[]{"1116","","3131"}),"Overbroad title correction "+raw);
            }
        }
        Console.WriteLine("PASS donation title normalization, leading stroke and icon veto");
    }
    static void ShortTitleChecks()
    {
        var reader=new CardReader(new Dictionary<string,string>{
            {"a","溢流"},{"b","捐赠"},{"c","魔法飞弹"},{"d","浪潮"},{"e","浪"}
        },(sheet,count,timeout)=>new string[count]);
        foreach(string second in new[]{"溢流","捐赠","溢","",null}){
            int calls=0;
            bool fragment;
            string matched=reader.ConfirmTightTitle("溢流",3,false,scale=>{
                Check(scale==4+calls,"Repeated or unexpected title scale");
                return ++calls==1 ? second : "溢流";
            },out fragment);
            Check(!fragment && (matched=="溢流")==(second=="溢流" || second=="") && calls==(second=="" ? 2 : 1),
                  "Conflicting, missing or timed-out short title mishandled");
        }
        bool usedFragment;
        foreach(string last in new[]{"","溢","捐赠",null}){
            Check(reader.ConfirmTightTitle("溢流",3,false,scale=>scale==4 ? "" : last,out usedFragment)==null,
                  "Short title accepted without an independent full match");
        }
        Check(reader.ConfirmTightTitle("魔法飞弹",3,true,scale=>scale==4 ? "" : "魔法飞弹",out usedFragment)==null,
              "Unexpected extra OCR for a longer title");
        foreach(string first in new[]{"溢","溢流"}){
            string second=first=="溢" ? "溢流" : "流";
            int calls=0;
            Check(reader.ConfirmTightTitle(first,3,true,scale=>{
                Check(scale==4+calls,"Fragment retry reused an OCR scale");
                return ++calls==1 ? second : "溢流";
            },out usedFragment)=="溢流" && usedFragment && calls==2,"Fragment did not recover a twice-read full title");
            Check(reader.ConfirmTightTitle(first,3,true,scale=>scale==4 ? second : "捐赠",out usedFragment)==null,
                  "Fragment recovery accepted a conflicting full title");
        }
        foreach(string first in new[]{"浪","捐","流"}){
            Check(reader.ConfirmTightTitle(first,3,true,scale=>first=="浪" ? "浪潮" : "捐赠",out usedFragment)==
                  (first=="捐" ? "捐赠" : null),"Fragment accepted a standalone title or unrelated heading");
        }
        Console.WriteLine("PASS two-character title, blank scale, fragment, conflict and timeout");
    }

    static void IdleOfferChecks(string root)
    {
        var size=new Size(1920,1080);
        var bounds=CardReader.Band(size);
        foreach(var cards in new[]{new[]{"3085","1105","1386"},new[]{"3085","1105","1386","3132"}}){
            int reads=0;
            var reader=new CardReader(names,(sheet,count,timeout)=>{
                reads++;
                Check(count==cards.Length,"Idle probe changed the offer layout");
                return cards.Select(id=>names[id]).ToArray();
            },liveVerification:true);
            using(var blank=new Bitmap(bounds.Width,bounds.Height))
            using(var titles=Titles(size,cards,-14))
            using(var icons=Icons(size,cards)){
                using(var g=Graphics.FromImage(blank))g.FillRectangle(Brushes.White,120,15,18,18);
                Check(reader.Read(blank,size).Length==0 && reader.Diagnostic!="idle probe","Cold scan skipped the layout");
                Check(reader.Read(blank,size).Length==0 && reader.Diagnostic=="idle probe" && reads==0,
                      "A single bright area forced a full scan while idle");
                var first=reader.VerifyIcons(icons,size,reader.Read(titles,size),root);
                Check(first.SequenceEqual(cards) && reads==1,"An offer did not wake idle detection on the next frame");
                var pending=reader.VerifyIcons(icons,size,reader.Read(titles,size,true,new string[cards.Length]),root);
                Check(pending.SequenceEqual(cards) && reads==2 && reader.FreshSlots==(1<<cards.Length)-1,
                      "Idle detection interrupted independent frame confirmation");
                Check(reader.Read(blank,size,true,pending).Length==0 && reader.Diagnostic!="idle probe",
                      "Idle probe ran while an offer was still tracked");
                reader.Read(blank,size);
                Check(reader.Read(blank,size,true,null,true).Length==0 && reader.Diagnostic!="idle probe",
                      "Manual rescan was skipped");
                reader.Read(blank,size);
                reader.ForgetOffer();
                Check(reader.Read(blank,size).Length==0 && reader.Diagnostic!="idle probe","Focus reset retained idle state");
                if(cards.Length==3){
                    System.Threading.Thread.Sleep(1250);
                    Check(reader.Read(blank,size).Length==0 && reader.Diagnostic!="idle probe","Periodic layout recheck skipped");
                }
            }
        }
        Console.WriteLine("PASS idle layout probe, three and four cards, two-frame confirmation, manual rescan and timed recheck");
    }
    static void OriginalOffer(string root,string file,OfferIconReader verifier,string[] expected)
    {
        var reader=new CardReader(names,liveVerification:true);
        using(var frame=new Bitmap(file))
        using(var band=frame.Clone(CardReader.Band(frame.Size),PixelFormat.Format32bppArgb))
        using(var icons=frame.Clone(CardReader.IconBand(frame.Size),PixelFormat.Format32bppArgb)){
            foreach(bool rescan in new[]{false,true}){
                reader.ForgetOffer();
                var first=reader.Read(band,frame.Size,true,null,rescan);
                Check(reader.NeedsIconCheck,"Original offer did not request icon verification");
                var result=reader.VerifyIcons(icons,frame.Size,first,root);
                Check(result.SequenceEqual(expected),"Original offer misread: "+String.Join(",",result));
                var second=reader.Read(band,frame.Size,true,null,rescan);
                Check(reader.NeedsIconCheck && reader.FreshSlots==(1<<expected.Length)-1 &&
                      reader.VerifyIcons(icons,frame.Size,second,root).SequenceEqual(expected),
                      "Original offer failed live confirmation");
                Check(reader.Read(band,frame.Size,true,result,rescan).SequenceEqual(expected) &&
                      !reader.NeedsIconCheck,"Stable offer changed or requested another check");
            }
            if(expected[2]=="1384"){
                Check(verifier.Verify(icons,frame.Size,expected,4)[2]=="","Shared artwork confirmed uncertain text");
                Check(verifier.Verify(icons,frame.Size,expected,4,null,4)[2]=="1384","Large donation artwork missed");
            }
        }
        Console.WriteLine("PASS original offer [{0}], stable frame and rescan",String.Join(",",expected));
    }
    static void SharedIconConflict(string root)
    {
        // Exercise another shared symbol besides the one in the screenshot.
        // Its leading variant clears the ordinary veto margin at this scale.
        var size=new Size(1920,1080);
        var cards=new[]{"3071","1103","1403"};
        using(var band=Titles(size,cards))
        using(var shared=Icons(size,new[]{"1004","1103","1403"}))
        using(var distinct=Icons(size,new[]{"3132","1103","1403"})){
            foreach(string retry in new[]{names["3071"],names["1004"],"黄铜爆","",null}){
                int reads=0;
                var reader=new CardReader(names,(sheet,count,timeout)=>{
                    if(count==3)return cards.Select(id=>names[id]).ToArray();
                    Check(count==1 && ++reads==1 && timeout<=300,"Unbounded shared-symbol retry");
                    if(retry==null)throw new TimeoutException();
                    return new[]{retry};
                });
                var result=reader.VerifyIcons(shared,size,reader.Read(band,size),root);
                var expected=retry==names["3071"] ? cards : new[]{"","1103","1403"};
                Check(reads==1 && result.SequenceEqual(expected),"Unexpected shared-symbol result "+String.Join(",",result));
                Check(reader.Read(band,size,true,result).SequenceEqual(expected) && !reader.NeedsIconCheck,
                      "Repeated shared-symbol retry on an unchanged frame");
                reader.ForgetOffer();
                Check(reader.VerifyIcons(distinct,size,reader.Read(band,size),root)[0]=="" && reads==1,
                      "A distinct conflicting icon must still veto the title");
            }
        }
        Console.WriteLine("PASS repeated exact title, shared symbol, disagreement, timeout and unique icon veto");
    }
    static void ExclamationTitles(string root)
    {
        // Draw at Stack's native scale. The OCR transcript is deliberately
        // identical for both titles, so only the strokes and icon can decide.
        var size=new Size(2844,1600);
        var cards=new[]{"3116","1038","3004"};
        var plain=new[]{"3116","1038","1322"};
        var unverified=new[]{"3116","1038",""};
        var rect=CardReader.Band(size);
        int cx=CardReader.Anchors(size,3)[2].X-rect.Left,cy=rect.Height/2;
        using(var marked=Icons(size,cards))
        using(var normal=Icons(size,plain))
        using(var blank=new Bitmap(marked.Width,marked.Height)){
            using(var g=Graphics.FromImage(blank))g.Clear(Color.Black);
            foreach(bool exclamation in new[]{true,false})
            using(var band=Titles(size,unverified)){
                using(var g=Graphics.FromImage(band))
                using(var font=new Font("Microsoft YaHei",29,FontStyle.Bold,GraphicsUnit.Pixel))
                using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center}){
                    g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                    g.DrawString(names["1322"],font,Brushes.Ivory,cx-(exclamation?8:0),cy,fmt);
                    // A short strip of border glow survives the full-height border filter.
                    g.FillRectangle(Brushes.LightGray,cx+211,cy-23,5,48);
                    if(exclamation){
                        g.FillRectangle(Brushes.White,cx+59,cy-7,3,14);
                        g.FillRectangle(Brushes.White,cx+59,cy+11,3,3);
                    }
                }
                if(exclamation)foreach(string raw in new[]{"1罪恶快感！","丨罪恶快感!"}){
                    var exact=new CardReader(names,(sheet,count,timeout)=>new[]{names["3116"],names["1038"],raw});
                    var first=exact.Read(band,size);
                    Check(exact.VerifyIcons(marked,size,first,root).SequenceEqual(cards),"Border obscured marked title "+raw);
                }
                foreach(string text in new[]{"罪恶快感","罪恶快感'","1罪恶快感，"}){
                    var probe=new CardReader(names,(sheet,count,timeout)=>count==1 ?
                        new[]{text} : new[]{"1"+names["3116"],"1"+names["1038"],text});
                    Func<Bitmap,string[]> scan=strip=>{
                        probe.ForgetOffer();
                        var found=probe.Read(band,size);
                        Check(found.SequenceEqual(unverified) && probe.NeedsIconCheck,"Ambiguous title escaped before icon verification");
                        return probe.VerifyIcons(strip,size,found,root);
                    };
                    Check(scan(blank).SequenceEqual(unverified),"Blank icon resolved ambiguous punctuation");
                    if(exclamation){
                        Check(scan(normal).SequenceEqual(unverified),"1322 icon accepted a visible exclamation");
                        Check(scan(marked).SequenceEqual(cards),"Failed to recover 3004 from missing OCR punctuation");
                        var live=new CardReader(names,(sheet,count,timeout)=>count==1 ?
                            new[]{text} : new[]{names["3116"],names["1038"],text},liveVerification:true);
                        for(int pass=0;pass<4;pass++){
                            // Keep the last card awaiting confirmation through the single-slot review.
                            var ids=live.Read(band,size,true,unverified);
                            if(live.NeedsIconCheck)ids=live.VerifyIcons(marked,size,ids,root);
                            Check(ids.SequenceEqual(cards),"Lost 3004 on live review, pass "+pass);
                        }
                        Check(live.Diagnostic.Contains("slot=3"),"Punctuation test did not reach the single-slot review");
                    }else{
                        Check(scan(normal).SequenceEqual(plain),"Plain 1322 failed despite matching title and icon");
                    }
                }
            }
        }
        Console.WriteLine("PASS shared-art 1322 / 3004 title punctuation and icon confirmation");
    }
    static void TemplateChecks(OfferIconReader verifier)
    {
        var size=new Size(1920,1080);
        var cards=new[]{"1311","2043","2016"};
        var templates=new TitleTemplates(names);
        var centers=CardReader.Anchors(size,3);
        var area=CardReader.Band(size);
        using(var band=Titles(size,cards))
        using(var empty=Titles(size,new[]{"","",""})){
            for(int i=0;i<cards.Length;i++){
                var region=new Rectangle(centers[i].X-area.X-120,band.Height/2-19,240,38);
                Check(templates.Match(band,region,21,26)==cards[i],"Missing complete heading "+cards[i]);
                Check(templates.Match(empty,region,21,26)==null,"Blank region matched a template");
                if(i!=0)continue;
                var ambiguous=new TitleTemplates(new Dictionary<string,string>{
                    {cards[0],names[cards[0]]},{cards[1],names[cards[0]]}});
                Check(ambiguous.Match(band,region,26)==null,"Identical headings were not rejected");
            }
        }
        using(var strip=Icons(size,cards))
        using(var blank=Icons(size,new[]{"","",""}))
        using(var conflict=Icons(size,new[]{"3132","3132","3132"})){
            Check(verifier.Verify(strip,size,cards,7,null,7).SequenceEqual(cards),"Matching heading and artwork disagreed");
            Check(verifier.Verify(blank,size,cards,7,null,7).All(String.IsNullOrEmpty),"Template accepted without artwork");
            Check(verifier.Verify(conflict,size,cards,7,null,7).All(String.IsNullOrEmpty),"Template bypassed icon conflict");
        }
        var coloured=new[]{"2096","2065","1092"};
        foreach(int h in new[]{720,1440}){
            var screen=new Size(h*16/9,h);
            using(var strip=Icons(screen,coloured))
                Check(verifier.Verify(strip,screen,coloured,0).SequenceEqual(coloured),"Opaque halo vetoed an exact title");
        }
        Console.WriteLine("PASS full title templates, ambiguous text, icon support and coloured artwork");
    }
    static void TaggedTitles(string root,Size size)
    {
        var cards=new[]{"3071","1151","3263"};
        int reads=0;
        var probe=new CardReader(names,(sheet,count,timeout)=>{
            Check(count==3,"Wrong number of tagged titles");
            for(int i=0;i<2;i++){
                int start=(i*112+90)*464;
                Check(sheet.Skip(start).Take(8*464).All(b=>b==255),"Category tags leaked into title OCR");
            }
            reads++;
            return cards.Select(id=>names[id]).ToArray();
        });
        using(var strip=Icons(size,cards)){
            foreach(int sign in new[]{0,1,-1}){
                int offset=sign*(int)(size.Height*.018);
                using(var band=Titles(size,cards,offset,true)){
                    probe.ForgetOffer();
                    int before=reads;
                    var ids=probe.VerifyIcons(strip,size,probe.Read(band,size),root);
                    Check(ids.SequenceEqual(cards),"Missed a tagged offer at offset "+offset);
                    Check(probe.Read(band,size).SequenceEqual(ids) && reads==before+1,"Unstable tagged offer");
                }
            }
        }
        Console.WriteLine("PASS {0}p shifted titles and category tags",size.Height);
    }

    static void FailedOfferRetry(string root)
    {
        var size=new Size(1920,1080);
        var cards=new[]{"3071","1151","3263"};
        var rect=CardReader.Band(size);
        using(var band=Titles(size,cards))
        using(var strip=Icons(size,new[]{"","",""})){
            // The six bright sides also pass through the four-card sample
            // columns. A border is not a fourth title.
            using(var g=Graphics.FromImage(band))
                foreach(var point in CardReader.Anchors(size,3))
                    foreach(int dx in new[]{-154,154})
                        g.FillRectangle(Brushes.Ivory,point.X-rect.X+dx-4,0,8,band.Height);
            int batches=0,singles=0;
            var probe=new CardReader(names,(sheet,count,timeout)=>{
                if(count==1)return new[]{names[cards[singles++%3]]};
                Check(count==3,"Card edges were mistaken for four titles");
                batches++;
                return new[]{names["3071"],"面包和奶醯","超坚走风采"};
            });
            foreach(bool manual in new[]{false,true}){
                probe.ForgetOffer();
                Func<string[]> read=()=>probe.VerifyIcons(strip,size,probe.Read(band,size,true,null,manual),root);
                Check(read().Count(id=>!String.IsNullOrEmpty(id))<2,"Unconfirmed guesses leaked");
                Check(read().SequenceEqual(cards),"Failed result prevented an independent retry");
                Check(read().SequenceEqual(cards),"Recovered names did not remain stable");
            }
            Check(batches==2 && singles==6,"Expected just one batch and one isolated pass per offer");
            int calls=0;
            var blank=new CardReader(names,(sheet,count,timeout)=>{
                calls++;
                return new string[count];
            });
            for(int i=0;i<10;i++)Check(blank.Read(band,size).Length==0,"Empty OCR created a card");
            Check(calls==4,"Repeated OCR on an unchanged failed offer");
            var duplicate=new CardReader(names,(sheet,count,timeout)=>count==1?
                new[]{names[cards[0]]}:new string[count]);
            Check(duplicate.Read(band,size).Length==0 && duplicate.Read(band,size).Length==0,
                "Duplicate isolated names cannot establish an offer");
            var missingMark=new CardReader(names,(sheet,count,timeout)=>new[]{names["1322"],names["3131"],names["1077"]});
            Check(missingMark.Read(band,size)[0]=="","A possibly dropped exclamation needs icon confirmation");
            using(var g=Graphics.FromImage(band))g.Clear(Color.Black);
            int blankCalls=0;
            var dark=new CardReader(names,(sheet,count,timeout)=>{blankCalls++;return new string[count];});
            Check(dark.Read(band,size,true,null,true).Length==0 && blankCalls==0,"OCR on a blank rescan");
        }
        Console.WriteLine("PASS 1080p bright frames, cold start, automatic/manual retry and failure bounds");
    }
    static void FourAfterFocus(string root,Size size)
    {
        var cards=new[]{"3081","3018","3132","1058"};
        int batches=0,singles=0;
        bool first=false;
        var probe=new CardReader(names,(sheet,count,timeout)=>{
            if(count==1){
                if(first)return new[]{""};
                return new[]{names[cards[singles++%4]]};
            }
            Check(count==4 && first,"Unexpected batch after a four-card miss");
            batches++;
            // Swapped middle titles fail icon verification. The fourth line
            // is missing, leaving only the first slot on the initial frame.
            return new[]{names[cards[0]],names[cards[2]],names[cards[1]],null};
        });
        using(var band=Titles(size,cards))
        using(var strip=Icons(size,cards)){
            Func<string[]> read=()=>probe.VerifyIcons(strip,size,probe.Read(band,size),root);
            for(int pass=1;pass<=2;pass++){
                if(pass==2)probe.ForgetOffer(); // Returning to the same offer after focus loss.
                first=true;
                Check(read().SequenceEqual(new[]{cards[0],"","",""}),"Expected one surviving four-card slot");
                first=false;
                Check(read().SequenceEqual(cards),"Unchanged four-card offer did not recover all slots");
                Check(read().SequenceEqual(cards),"Recovered four-card offer was unstable");
                Check(batches==pass && singles==4*pass,"Four-card retry did not run exactly once per focus");
            }
        }
        Console.WriteLine("PASS {0}p isolated four-card retry and focus return",size.Height);
    }
    static void FourAfterReroll(string root,Size size)
    {
        var start=new[]{"3018","3071","1151","3263"};
        var cards=new[]{"3018","3132","3081","1058"};
        var alone=new[]{"3018","","",""};
        using(var initial=Titles(size,start))
        using(var oldStrip=Icons(size,start))
        using(var band=Titles(size,cards))
        using(var strip=Icons(size,cards)){
            foreach(var mode in new[]{"recover","blank","timeout","duplicate"}){
                int batches=0,singles=0;
                bool retry=false;
                var probe=new CardReader(names,(sheet,count,timeout)=>{
                    if(count==4){
                        if(++batches==1)return start.Select(id=>names[id]).ToArray();
                        return new string[4]; // All OCR lines dropped during the reroll.
                    }
                    if(!retry)return new[]{""};
                    Check(count==1 && ++singles<=3,"Retried the stable slot or repeated a failed pass");
                    if(mode=="timeout")throw new TimeoutException();
                    if(mode=="blank")return new[]{""};
                    return new[]{names[cards[mode=="duplicate"?1:singles]]};
                });
                var confirmed=probe.VerifyIcons(oldStrip,size,probe.Read(initial,size),root);
                Check(confirmed.SequenceEqual(start),"Missing original four-card offer");
                Func<string[]> read=()=>probe.VerifyIcons(strip,size,probe.Read(band,size,true,confirmed),root);
                confirmed=read();
                Check(confirmed.SequenceEqual(alone),"Reroll lost the lone unchanged badge");
                retry=true;
                var expected=mode=="recover"?cards:alone;
                for(int i=0;i<6;i++)
                    Check(read().SequenceEqual(expected),"Unexpected four-card retry after reroll: "+mode);
                Check(batches==2 && singles==(mode=="timeout"?1:mode=="duplicate"?2:3),
                      "Expected one isolated pass on the changed slots: "+mode);
            }
        }
        Console.WriteLine("PASS {0}p four-card reroll with one confirmed badge, bounded success and failure",size.Height);
    }
    static void SmallTitleRetry(string root)
    {
        var size=new Size(1280,720);
        var cards=new[]{"3071","1151","3263"};
        using(var band=Titles(size,cards,0,true))
        using(var empty=Icons(size,new[]{"","",""}))
        using(var conflict=Icons(size,new[]{"","3132",""})){
            var retry=names["1151"];
            var probe=new CardReader(names,(sheet,count,timeout)=>count==1 ? new[]{retry} :
                new[]{names["3071"],"面包和奶醯",names["3263"]});
            Check(probe.VerifyIcons(empty,size,probe.Read(band,size),root).SequenceEqual(cards),
                  "An exact enlarged reading should corroborate the first near-match");
            probe.ForgetOffer();
            Check(probe.VerifyIcons(conflict,size,probe.Read(band,size),root)[1]=="",
                  "A conflicting glyph must still veto a second reading");
            probe.ForgetOffer();
            retry=names["1103"];
            Check(probe.VerifyIcons(empty,size,probe.Read(band,size),root)[1]=="",
                  "A different exact title must not validate a near-match");
        }
        Console.WriteLine("PASS 720p exact retry, contradictory text and icon veto");
    }
    // Deliberately suppress one line of the batch OCR. This exercises the
    // original title pixels and atlas even on PCs with another OCR version.
    static void RetryCase(string root,Size size,string[] cards,int slot,string retryText,string glyph,bool accept)
    {
        string[] words=cards.Select(id=>names[id]).ToArray();
        words[slot]=null;
        int batches=0,retries=0;
        byte[] original=null;
        var probe=new CardReader(names,(sheet,count,timeout)=>{
            if(count!=1){
                Check(count==cards.Length,"Wrong batch layout");
                batches++;original=(byte[])sheet.Clone();
                return (string[])words.Clone();
            }
            retries++;
            Check(timeout>0 && timeout<=300,"Single-title OCR exceeded its budget");
            const int width=464,height=112;
            Check(original!=null && sheet.Length==width*height,"Retry was not an isolated title");
            int ink=0;
            for(int y=0;y<height;y++){
                int sy=(int)Math.Round((y-height/2)/1.25)+height/2;
                for(int x=0;x<width;x++){
                    int sx=(int)Math.Round((x-width/2)/1.25)+width/2;
                    byte expected=original[(slot*height+sy)*width+sx];
                    Check(sheet[y*width+x]==expected,"Retry changed source slot or zoom factor");
                    if(expected<128)ink++;
                }
            }
            Check(ink>0,"Missing ink in retry crop");
            if(retryText==null)throw new TimeoutException();
            return new[]{retryText};
        });
        string[] icons=(string[])cards.Clone();icons[slot]=glyph;
        string[] pending=(string[])cards.Clone();pending[slot]="";
        using(var band=Titles(size,cards))
        using(var strip=Icons(size,icons)){
            var provisional=probe.Read(band,size);
            Check(provisional.SequenceEqual(pending) && probe.NeedsIconCheck,"Retry leaked without icon confirmation or damaged an exact slot");
            var result=probe.VerifyIcons(strip,size,provisional,root);
            Check(result.SequenceEqual(accept?cards:pending),"Unexpected retry decision for slot "+slot+" / icon "+glyph+" / title "+retryText);
            Check(probe.Read(band,size).SequenceEqual(result) && !probe.NeedsIconCheck,"Retry result was not cached");
            Check(batches==1 && retries==1,"Unchanged titles repeated batch or single OCR");
            if(accept){
                probe.ForgetOffer();
                Check(probe.Read(band,size,false).SequenceEqual(pending) && !probe.NeedsIconCheck && batches==2 && retries==1,"Retried without usable icon data");
                var recheck=probe.Read(band,size);
                Check(probe.VerifyIcons(strip,size,recheck,root).SequenceEqual(cards) && batches==3 && retries==2,"Re-enabled icon data did not recheck the title");
                probe.ForgetOffer();
                Check(probe.Read(band,size).SequenceEqual(pending) && batches==4 && retries==3,"Manual rescan did not recheck the title");
            }
        }
    }
    static void DuplicateRetries(string root,Size size)
    {
        // Both icons deliberately agree with the duplicate. Neither newly
        // read ID can own the slot, even when the art would support either.
        var pending=new[]{"3132","","","1058"};
        int retries=0;
        var probe=new CardReader(names,(sheet,count,timeout)=>{
            if(count==4)return new[]{names["3132"],null,null,names["1058"]};
            retries++;
            return new[]{"大腕"};
        });
        using(var band=Titles(size,new[]{"3132","3018","3081","1058"}))
        using(var strip=Icons(size,new[]{"3132","3018","3018","1058"})){
            var result=probe.VerifyIcons(strip,size,probe.Read(band,size),root);
            Check(retries==2 && result.SequenceEqual(pending),"Duplicate retry IDs must both be rejected");
            Check(probe.Read(band,size).SequenceEqual(pending) && retries==2 && !probe.NeedsIconCheck,"Duplicate retry result was not cached");
        }
    }
    static void RetryChecks(string root,Size size)
    {
        var cards=new[]{"3132","3018","3081","1058"};
        RetryCase(root,size,cards,1,"大腕","3018",true);
        RetryCase(root,size,new[]{"3018","3132","3081"},0,"大腕","3018",true);
        RetryCase(root,size,cards,1,"大腕","3132",false); // conflicting icon
        RetryCase(root,size,cards,1,"大腕","",false); // absent icon
        RetryCase(root,size,cards,2,"命运之武器","3081",false); // shared artwork
        RetryCase(root,size,cards,1,"大力","3018",false); // different real short title
        RetryCase(root,size,cards,1,"大","3018",false);
        RetryCase(root,size,cards,1,"王冠之重","3132",false); // already in slot zero
        RetryCase(root,size,cards,1,"","3018",false);
        RetryCase(root,size,cards,1,null,"3018",false); // timeout
        DuplicateRetries(root,size);
        // A blank patch, no known batch title or a fully recognized offer
        // must not cause a second call to OCR.
        int calls=0;
        var words=cards.Select(id=>names[id]).ToArray();
        var probe=new CardReader(names,(sheet,count,timeout)=>{
            calls++;Check(count==4,"Unnecessary isolated OCR job");return (string[])words.Clone();
        });
        using(var band=Titles(size,cards)){
            Check(probe.Read(band,size).SequenceEqual(cards),"Clean offer lost an exact title");
            probe.ForgetOffer();words[0]="王冠之力";
            Check(probe.Read(band,size).SequenceEqual(new[]{"","3018","3081","1058"}),"Approximate title should wait for its icon without a second OCR call");
            probe.ForgetOffer();words=new string[4];
            Check(probe.Read(band,size).Length==0,"Offer accepted without any exact title");
        }
        probe.ForgetOffer();
        words=new[]{names["3132"],"",names["3081"],names["1058"]};
        using(var band=Titles(size,new[]{"3132","","3081","1058"})){
            Check(probe.Read(band,size).SequenceEqual(new[]{"3132","","3081","1058"}),"Blank title patch should remain blank");
        }
        Check(calls==4,"Unexpected batch OCR call count");
        Console.WriteLine("PASS isolated 1.25x retry, exact names, icon evidence, timeout, cache and rescan");
    }
    static void RerollChecks(string root, Size size)
    {
        foreach(var ids in new[]{new[]{"3132","3018","3081"},new[]{"3132","3018","3081","1058"}})
        using(var band=Titles(size,ids))
        using(var strip=Icons(size,ids)){
            bool retry=false;
            int singles=0;
            var partial=new CardReader(names,(sheet,count,timeout)=>{
                if(count>1)return ids.Select((id,i)=>i==1 ? "" : names[id]).ToArray();
                if(retry)++singles;
                return new[]{retry ? names["3018"] : ""};
            });
            var result=partial.VerifyIcons(strip,size,partial.Read(band,size),root);
            Check(result.Length==ids.Length && String.IsNullOrEmpty(result[1]),"Premature recovery");
            var stable=(string[])result.Clone();
            stable[1]=null;
            retry=true;
            var pending=partial.Read(band,size,true,stable);
            Check(singles==1 && partial.NeedsIconCheck && String.IsNullOrEmpty(pending[1]),"Only retry confirmed gaps");
            Check(partial.VerifyIcons(strip,size,pending,root).SequenceEqual(ids),"Incomplete stable offer");
            Check(partial.Read(band,size,true,stable).SequenceEqual(ids) && singles==1,"Repeated partial retry");
        }
        // After the two right-hand cards reroll, simulate batch OCR dropping
        // the first line even though its actual pixels have not changed.
        string[] words=null;
        int calls=0;
        var probe=new CardReader(names,(sheet,count,timeout)=>{
            calls++;
            return count==1 ? new[]{""} : (string[])words.Clone();
        });
        string[] visible=null;
        Func<string[],string[],string[]> scan=(titles,icons)=>{
            using(var band=Titles(size,titles))
            using(var strip=Icons(size,icons)){
                var read=probe.Read(band,size,true,visible);
                return probe.VerifyIcons(strip,size,read,root);
            }
        };
        var start=new[]{"1001","3132","3081"};
        var end=new[]{"1001","2005","2115"};
        var missing=new[]{"","2005","2115"};
        words=start.Select(id=>names[id]).ToArray();
        visible=scan(start,start);
        Check(visible.SequenceEqual(start),"Initial three-card offer failed");
        words=new[]{"",names["2005"],names["2115"]};
        visible=scan(end,end);
        Check(visible.SequenceEqual(end),"Lost the unchanged left title after two rerolls");
        Check(scan(end,end).SequenceEqual(end) && calls==2,"Reroll repeated OCR on a known title");

        var alone=new[]{"1001","",""};
        visible=scan(alone,alone);
        Check(visible.SequenceEqual(alone),"Reroll animation lost a known title or retained a changed card");
        using(var band=Titles(size,end))
        using(var strip=Icons(size,end)){
            // Simulate bright card edges fading after the titles have settled.
            // Only change the quiet margins used for layout detection.
            using(var g=Graphics.FromImage(band)){
                int side=(int)(size.Height*.025);
                foreach(int y in new[]{band.Height/2-side,band.Height/2+side})
                    g.FillRectangle(Brushes.White,band.Width/3,y,band.Width*2/3,1);
            }
            visible=probe.VerifyIcons(strip,size,probe.Read(band,size,true,visible),root);
            Check(visible.SequenceEqual(alone),"Unstable layout promoted animated titles");
        }
        visible=scan(end,end);
        Check(visible.SequenceEqual(end),"Reroll animation broke continuity");
        var replaced=new[]{"3018","2005","2115"};
        Check(scan(replaced,replaced).SequenceEqual(missing),"A changed title inherited the old badge");
        probe.ForgetOffer();
        Check(scan(end,end).SequenceEqual(missing),"Manual rescan reused an earlier title");

        words=start.Select(id=>names[id]).ToArray();
        visible=scan(start,start);
        words=new[]{"",names["2005"],names["2115"]};
        Check(scan(end,replaced).SequenceEqual(missing),"Clear icon conflict did not veto a retained title");
        probe.ForgetOffer();
        words=start.Select(id=>names[id]).ToArray();
        visible=scan(start,start);
        words=new[]{"",names["1001"],names["2115"]};
        Check(scan(end,new[]{"1001","1001","2115"}).SequenceEqual(new[]{"","1001","2115"}),"Duplicated a retained ID");
        probe.ForgetOffer();
        words=start.Select(id=>names[id]).ToArray();
        visible=scan(start,start);
        var four=new[]{"1001","2005","2115","3132"};
        words=new[]{"",names["2005"],names["2115"],names["3132"]};
        Check(scan(four,four).SequenceEqual(new[]{"","2005","2115","3132"}),"Layout change carried the old title");
        words=four.Select(id=>names[id]).ToArray();
        probe.ForgetOffer();
        visible=scan(four,four);
        var swapped=new[]{"3018","2005","2115","3081"};
        words=new[]{names["3018"],"","",names["3081"]};
        Check(scan(swapped,swapped).SequenceEqual(swapped),"Lost unchanged middle titles on a four-card reroll");
        Console.WriteLine("PASS {0}p partial rerolls, animation, icon veto, reset and layout change",size.Height);
    }
    static void LateArtwork(string root)
    {
        var size=new Size(1920,1080);
        var cards=new[]{"3085","1105","1386"};
        var omitted=new[]{"3085","1105",""};
        using(var band=Titles(size,cards))
        using(var initial=Icons(size,new[]{"3085","1105","3132"}))
        using(var firstRetry=Icons(size,new[]{"3132","3132","3132"}))
        using(var final=Icons(size,new[]{"3132","3132","1386"})){
            int calls=0;
            var reader=new CardReader(names,(sheet,count,timeout)=>{
                calls++;
                return cards.Select(id=>names[id]).ToArray();
            });
            var result=reader.VerifyIcons(initial,size,reader.Read(band,size),root);
            Check(result.SequenceEqual(omitted),"Covered artwork should leave only one slot blank");
            System.Threading.Thread.Sleep(180);
            result=reader.VerifyIcons(firstRetry,size,reader.Read(band,size,true,omitted),root);
            Check(result.SequenceEqual(omitted),"A conflicting retry must not change other slots");
            System.Threading.Thread.Sleep(450);
            result=reader.VerifyIcons(final,size,reader.Read(band,size,true,omitted),root);
            Check(result.SequenceEqual(cards),"The correct late artwork did not fill the missing slot");
            Check(calls==1 && reader.Read(band,size).SequenceEqual(cards) && !reader.NeedsIconCheck,
                  "Late artwork must reuse text and stop retrying once verified");
        }
        Console.WriteLine("PASS late artwork retries only the missing slot");
    }

    static void ShiftedCompactTitles(string root,Size size,CardReader reader)
    {
        foreach(var cards in new[]{new[]{"3085","1105","1386"},new[]{"3085","1105","1386","3132"}})
        foreach(int dy in new[]{-25,-20,-15,-10,10,15,20,25}){
            reader.ForgetOffer();
            using(var band=Titles(size,cards,dy,compact:true))
            using(var icons=Icons(size,cards,compact:true)){
                string[] result=null;
                for(int i=0;i<5;i++)
                    result=reader.VerifyIcons(icons,size,reader.Read(band,size,true,i>=2?result:null),root);
                Check(result.SequenceEqual(cards),"Shifted compact title lost at "+dy+"px with "+cards.Length+" cards");
            }
        }
        Console.WriteLine("PASS 16 compact three/four-card title offsets with Windows OCR");
    }

    static Bitmap ShiftHorizontal(Bitmap raw,int dx)
    {
        var image=new Bitmap(raw.Width,raw.Height);
        using(var g=Graphics.FromImage(image)){
            g.Clear(raw.GetPixel(0,0));
            g.DrawImageUnscaled(raw,dx,0);
        }
        return image;
    }

    static void HorizontalLayout(string root,Size size,CardReader reader)
    {
        foreach(var cards in new[]{new[]{"3085","1105","1386"},new[]{"3085","1105","1386","3132"}})
        foreach(int dx in new[]{-48,-32,-16,16,32,48}){
            reader.ForgetOffer();
            using(var raw=Titles(size,cards,compact:true))
            using(var rawIcons=Icons(size,cards,compact:true))
            using(var band=ShiftHorizontal(raw,dx))
            using(var icons=ShiftHorizontal(rawIcons,dx)){
                string[] result=reader.VerifyIcons(icons,size,reader.Read(band,size),root);
                Check(result.SequenceEqual(cards),"Shifted offer lost at X="+dx+" with "+cards.Length+" cards");
                Check(reader.OfferAnchors.Zip(CardReader.Anchors(size,cards.Length),
                    (actual,standard)=>Math.Abs(actual.X-standard.X-dx)<=9).All(correct=>correct),
                    "The labels did not follow the detected card centers");
            }
        }
        Console.WriteLine("PASS 12 horizontal layouts with live OCR, icon recognition and badge positions");
    }

    static void ThinHeadingChecks(string root)
    {
        var reader=new CardReader(names,liveVerification:true);
        foreach(bool compact in new[]{true,false}){
            var size=compact?new Size(1920,1080):new Size(1600,900);
            var cards=compact?new[]{"1018","2099","3149"}:new[]{"1087","2157","1046","3025"};
            int dx=compact?0:-7;
            reader.ForgetOffer();
            using(var raw=Titles(size,cards,compact?0:-14,compact:compact,thin:true))
            using(var image=Icons(size,cards,compact))
            using(var band=ShiftHorizontal(raw,dx))
            using(var strip=ShiftHorizontal(image,dx)){
                string[] pending=null;
                for(int i=0;i<2;i++){
                    var first=reader.Read(band,size,true,new string[cards.Length]);
                    var result=reader.VerifyIcons(strip,size,first,root);
                    Check(result.SequenceEqual(cards) && reader.FreshSlots==(1<<cards.Length)-1,
                          "Thin headings, frame edges or sub-threshold horizontal drift broke live confirmation");
                    pending=result;
                }
                Check(reader.Read(band,size,true,pending).SequenceEqual(cards) && reader.FreshSlots==0,
                      "A stable thin heading must use the confirmed cache");
            }
        }
        Console.WriteLine("PASS thin titles, borders, small horizontal offsets and fresh two-frame confirmation");
    }

    static void LiveConfirmation(string root)
    {
        var size=new Size(1920,1080);
        foreach(var cards in new[]{new[]{"3085","1105","1386"},new[]{"3085","1105","1386","3132"}})
        using(var band=Titles(size,cards))
        using(var strip=Icons(size,cards)){
            foreach(bool isolated in new[]{false,true}){
                int batches=0,singles=0,captures=0;
                var reader=new CardReader(names,(sheet,count,timeout)=>{
                    if(count==1){
                        int slot=singles++%cards.Length;
                        return new[]{isolated ? names[cards[slot]] : ""};
                    }
                    batches++;
                    return cards.Select(id=>isolated ? "" : names[id]).ToArray();
                },liveVerification:true);
                Func<string[],string[]> scan=confirmed=>{
                    var raw=reader.Read(band,size,true,confirmed,beforeOcr:()=>captures++);
                    return reader.NeedsIconCheck ? reader.VerifyIcons(strip,size,raw,root) : raw;
                };
                var empty=new string[0];
                if(isolated)Check(scan(empty).Length==0,"A blank batch produced a candidate");
                var first=scan(empty);
                Check(first.SequenceEqual(cards),"Failed to read initial live titles");
                var second=scan(new string[cards.Length]);
                Check(second.SequenceEqual(first) && reader.FreshSlots==(1<<cards.Length)-1,
                      "Live confirmation failed to repeat the successful OCR path");
                Check(captures==(isolated?3:2) && batches==(isolated?1:2) && singles==(isolated?2*cards.Length:0),
                      "Unexpected number of independent captures or OCR calls");
                int before=captures;
                Check(scan(second).SequenceEqual(cards) && reader.FreshSlots==0 && captures==before &&
                      !reader.NeedsIconCheck,"A stable confirmed offer triggered more OCR or fresh evidence");
            }
        }
        var expected=new[]{"3018","3132","3081"};
        using(var band=Titles(size,expected))
        using(var good=Icons(size,expected))
        using(var changed=Icons(size,new[]{"3132","3018","3081"})){
            int singles=0;
            var reader=new CardReader(names,(sheet,count,timeout)=>count==1 ?
                                      new[]{names[expected[singles++%3]]} : expected.Select(id=>names[id]).ToArray(),
                                      liveVerification:true);
            var first=reader.VerifyIcons(good,size,reader.Read(band,size),root);
            Check(first.SequenceEqual(expected),"Missing first live offer");
            var next=reader.Read(band,size,true,new string[3]);
            Check(reader.NeedsIconCheck,"A cached icon verdict bypassed live confirmation");
            var checkedAgain=reader.VerifyIcons(changed,size,next,root);
            Check(checkedAgain[0]=="" && checkedAgain[1]=="" && checkedAgain[2]==expected[2],
                  "Second-frame artwork conflict must veto the affected slots");
            var retry=reader.Read(band,size,true,new string[3]);
            Check(reader.VerifyIcons(good,size,retry,root).SequenceEqual(expected) && singles==3,
                  "A lone surviving slot must not prevent recovery of the other titles");
        }
        Console.WriteLine("PASS two-frame live OCR for three and four cards, isolated recovery, icon veto and stable cache");
    }

    static void IndependentConfirmation()
    {
        var size=new Size(1920,1080);
        var expected=new[]{"3085","1105","1386"};
        var wrong=new[]{"3085","1105","3132"};
        int singles=0;
        var reader=new CardReader(names,(sheet,count,timeout)=>{
            if(count!=1)return wrong.Select(id=>names[id]).ToArray();
            return new[]{names[expected[singles++%3]]};
        },liveVerification:true);
        using(var band=Titles(size,expected)){
            var read=reader.Read(band,size,false);
            Check(read.SequenceEqual(wrong) && reader.FreshSlots==7,"Expected a simulated initial OCR mistake");
            read=reader.Read(band,size,false,new string[3]);
            Check(singles==1 && reader.FreshSlots==1,"Cache replay counted as an independent confirmation");
            read=reader.Read(band,size,false,new[]{"3085","",""});
            Check(singles==2 && reader.FreshSlots==2,"Did not independently read the second slot");
            read=reader.Read(band,size,false,new[]{"3085","1105",""});
            Check(singles==3 && reader.FreshSlots==4 && read.SequenceEqual(expected),
                  "Independent OCR did not correct the cached mistake");
        }
        Console.WriteLine("PASS independent per-slot OCR corrects an initially misread static title");
        int calls=0;
        var textOnly=new CardReader(names,(sheet,count,timeout)=>{
            calls++;
            if(count==1)return new[]{""};
            return expected.Select(id=>names[id]).ToArray();
        },liveVerification:true);
        using(var band=Titles(size,expected)){
            var first=textOnly.Read(band,size,false);
            var second=textOnly.Read(band,size,false,new string[3]);
            Check(first.SequenceEqual(expected) && second.SequenceEqual(expected) &&
                  textOnly.FreshSlots==1 && calls==3 && !textOnly.NeedsIconCheck,
                  "Missing artwork requires fresh exact title recovery, not cache replay");
        }
        Console.WriteLine("PASS fresh exact title recovery when a patch mismatch disables artwork");
    }

    static void KnownTitleAlias(string root)
    {
        var size=new Size(1920,1080);
        var cases=new Dictionary<string,string[]>{
            {"1005",new[]{"喂鸣喂鸣","鳴咿鳴咿","呜鸣警报","鸣鸣警报"}},
            {"1007",new[]{"大カ"}},{"1030",new[]{"光里卡"}},{"1044",new[]{"冰寨","冰赛"}},
            {"1063",new[]{"侠盗恆毅"}},{"1092",new[]{"易报"}},{"1136",new[]{"扇巴学"}},{"1138",new[]{"漫血"}}
        };
        var verifier=new OfferIconReader(root);
        int supported=0,ambiguous=0;
        using(var empty=Icons(size,new[]{"3085","","1386"}))
        using(var conflict=Icons(size,new[]{"3085","3132","1386"})){
            foreach(var entry in cases){
                var cards=new[]{"3085",entry.Key,"1386"};
                using(var band=Titles(size,cards))
                using(var matching=Icons(size,cards)){
                    bool unique=verifier.Verify(matching,size,cards,2)[1]==entry.Key;
                    foreach(string alias in entry.Value){
                        var reader=new CardReader(names,(sheet,count,timeout)=>count==1 ? new[]{""} :
                            new[]{names["3085"],alias,names["1386"]});
                        var first=reader.Read(band,size);
                        Check(first[1]=="" && reader.VerifyIcons(empty,size,first,root)[1]=="",
                              "Alias accepted without its artwork: "+alias);
                        reader.ForgetOffer();
                        Check(reader.VerifyIcons(conflict,size,reader.Read(band,size),root)[1]=="",
                              "Alias accepted against different artwork: "+alias);
                        reader.ForgetOffer();
                        var verified=reader.VerifyIcons(matching,size,reader.Read(band,size),root);
                        Check(verified[0]==cards[0] && verified[2]==cards[2] && verified[1]==(unique ? entry.Key : ""),
                              "Alias behaved differently from a tentative title with matching artwork: "+alias);
                        if(unique)supported++;
                        else ambiguous++;
                        reader.ForgetOffer();
                        Check(reader.Read(band,size,false)[1]=="","Alias survived with icon matching disabled: "+alias);
                    }
                }
            }
        }
        Check(supported>=5 && ambiguous>0,"Expected both distinctive and shared artwork");
        var retryCards=new[]{"3085","1005","1386"};
        using(var band=Titles(size,retryCards))
        using(var matching=Icons(size,retryCards)){
            var retry=new CardReader(names,(sheet,count,timeout)=>count==1 ? new[]{"喂鸣喂鸣"} :
                new[]{names["3085"],"",names["1386"]});
            var first=retry.Read(band,size);
            Check(first[1]=="" && retry.VerifyIcons(matching,size,first,root).SequenceEqual(retryCards),
                  "Known alias was missed when retrying a dropped OCR line");
            int slot=0;
            var manual=new CardReader(names,(sheet,count,timeout)=>{
                Check(count==1,"Manual retry did not read individual slots");
                int index=slot++;
                return new[]{index==1 ? "喂鸣喂鸣" : names[retryCards[index]]};
            });
            first=manual.Read(band,size,true,new string[3],true,true);
            Check(first[1]=="" && manual.VerifyIcons(matching,size,first,root).SequenceEqual(retryCards),
                  "Manual per-card retry skipped alias or bypassed icon verification");
            var fragment=new CardReader(names,(sheet,count,timeout)=>count==1 ? new[]{"喂"} :
                new[]{names["3085"],"喂",names["1386"]});
            Check(fragment.VerifyIcons(matching,size,fragment.Read(band,size),root)[1]=="",
                  "A one-character fragment was accepted as an alias");
        }
        Console.WriteLine("PASS whole-title OCR aliases, isolated retries, and icon veto ({0} supported, {1} ambiguous)",
                          supported,ambiguous);
    }

    static void SaveLayout(string root)
    {
        var size=new Size(1920,1080);
        string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"layout-"+Guid.NewGuid().ToString("N")+".txt");
        try{
            foreach(var cards in new[]{new[]{"3085","1105","1386"},new[]{"3085","1105","1386","3132"}}){
                // A new reader should carry the first resolution/layout entry
                // forward when a different card count is confirmed.
                var reader=new CardReader(names,(sheet,count,timeout)=>cards.Select(id=>names[id]).ToArray(),path);
                using(var band=Titles(size,cards,-20))
                using(var icons=Icons(size,cards)){
                    var result=reader.VerifyIcons(icons,size,reader.Read(band,size),root);
                    Check(result.SequenceEqual(cards),"Calibration fixture did not recognize its cards");
                }
                Check(File.Exists(path),"Known shifted titles did not save the layout");
                Check(File.ReadAllLines(path).Length==cards.Length-2,"Three- and four-card layout entries should coexist");
            }
        }finally{
            if(File.Exists(path))File.Delete(path);
        }
        Console.WriteLine("PASS separate three- and four-card layout entries survive reader restart");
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
        DonationTitle(root);
        KdaTitles(root);
        SeparatorTitles(root);
        PrismaticTitles(root);
        ShortTitleChecks();
        IdleOfferChecks(root);
        if(args.Length>1 && args[1]!="-")OriginalOffer(root,args[1],verifier,new[]{"1072","3118","1384"});
        if(args.Length>2 && args[2]!="-")OriginalOffer(root,args[2],verifier,new[]{"3071","1103","1403"});
        if(args.Length>3 && args[3]!="-")OriginalOffer(root,args[3],verifier,new[]{"2026","2018","1136"});
        if(args.Length>4 && args[4]!="-")OriginalOffer(root,args[4],verifier,new[]{"1041","1329","1194"});
        if(args.Length>5 && args[5]!="-")OriginalOffer(root,args[5],verifier,new[]{"3150","1072","1311","1133"});
        SharedIconConflict(root);
        ExclamationTitles(root);
        TemplateChecks(verifier);
        FailedOfferRetry(root);
        SmallTitleRetry(root);
        LateArtwork(root);
        KnownTitleAlias(root);
        SaveLayout(root);
        LiveConfirmation(root);
        IndependentConfirmation();
        foreach(int height in new[]{720,1080,1440}){
            var size=new Size(height*16/9,height);
            TaggedTitles(root,size);
            FourAfterFocus(root,size);
            FourAfterReroll(root,size);
            RerollChecks(root,size);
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
        RetryChecks(root,screen);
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
            ThinHeadingChecks(root);
            ShiftedCompactTitles(root,screen,reader);
            HorizontalLayout(root,screen,reader);
            string[] set={"3018","3132","3081","1058"};
            int correct=0, blankSlots=0, shortConfirmed=0;
            foreach(int height in new[]{720,1080,1440}){
                var size=new Size(height*16/9,height);
                for(int shift=0;shift<4;shift++){
                    var cards=set.Skip(shift).Concat(set.Take(shift)).ToArray();
                    reader.ForgetOffer();
                    using(var band=Titles(size,cards))
                    using(var strip=Icons(size,cards)){
                        var first=reader.Read(band,size);
                        var result=reader.VerifyIcons(strip,size,first,root);
                        Console.WriteLine("Four cards {0}p expected [{1}] read [{2}]",height,String.Join(",",cards),String.Join(",",result));
                        Check(result.Length==4,"Four-card layout was not detected");
                        for(int i=0;i<4;i++){
                            if(String.IsNullOrEmpty(result[i])){blankSlots++;continue;}
                            Check(result[i]==cards[i],"Wrong ID on a four-card offer");
                            if(result[i]=="3018" && String.IsNullOrEmpty(first[i]))shortConfirmed++;
                            correct++;
                        }
                        Check(result.Count(id=>!String.IsNullOrEmpty(id))>=2,"Not enough titles to show an offer");
                        Check(reader.Read(band,size).SequenceEqual(result) && !reader.NeedsIconCheck,"Unstable four-card observations");
                    }
                }
            }
            Console.WriteLine("Four cards: correct={0}, blank={1}, wrong=0",correct,blankSlots);
            Console.WriteLine("Short title 3018 recovered after icon confirmation: {0}",shortConfirmed);
        }
        atlas.Dispose();
        Console.WriteLine("Offer cross-check passed");
        return 0;
    }
}
