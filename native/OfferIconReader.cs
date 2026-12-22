using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace Tide
{
    // A card illustration can veto an OCR result, but can never supply an
    // ID by itself. Different augments sometimes use indistinguishable art.
    internal sealed class OfferIconReader
    {
        private const int Grid=14, Side=50;
        private readonly List<Glyph> glyphs=new List<Glyph>();
        // The scan worker verifies one slot at a time.
        private readonly RegionSum area=new RegionSum();
        private sealed class Glyph
        {
            internal string Id;
            internal float[] Shape;
            internal int[] Strokes;
        }

        internal OfferIconReader(string site)
        {
            string dir=Path.Combine(site,"assets");
            var index=new JavaScriptSerializer().Deserialize<Dictionary<string,int>>(
                File.ReadAllText(Path.Combine(dir,"overlay.json")));
            using(var atlas=new Bitmap(Path.Combine(dir,"overlay.png")))
            foreach(var entry in index){
                if(!entry.Key.StartsWith("augments/",StringComparison.Ordinal))continue;
                var box=new Rectangle(entry.Value%24*52+1,entry.Value/24*52+1,Side,Side);
                area.Load(atlas,box,true);
                var feature=new float[Grid*Grid];
                if(!area.Extract(0,0,Side,feature))continue;
                // Compare the eight most prominent strokes first. A mismatch
                // here cheaply rejects most unrelated icons at each offset.
                var order=new int[feature.Length];
                for(int i=0;i<order.Length;i++)order[i]=i;
                Array.Sort(order,(a,b)=>feature[b].CompareTo(feature[a]));
                Array.Resize(ref order,8);
                glyphs.Add(new Glyph{Id=entry.Key.Substring(9),Shape=feature,Strokes=order});
            }
        }

        // Integral sums of one slot, not the entire screen. Average each grid
        // cell to retain thin glyph strokes on lower resolution clients.
        private sealed class RegionSum
        {
            private int[] pixels;
            private int stride, height;
            internal void Load(Bitmap image, Rectangle box, bool alpha)
            {
                // Row zero and column zero stay zero. All other entries
                // are overwritten in order, including after a failed read.
                if(stride!=box.Width+1 || height!=box.Height){
                    pixels=new int[(box.Width+1)*(box.Height+1)];
                    stride=box.Width+1; height=box.Height;
                }
                var bits=image.LockBits(box,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                try {
                    var line=new byte[box.Width*4];
                    for(int y=0;y<height;y++){
                        Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),line,0,line.Length);
                        int sum=0;
                        for(int i=0,p=y*stride+1;i<line.Length;i+=4,p++){
                            // A coloured glyph may have an opaque dark halo.
                            // Compare its visible light, not its alpha silhouette.
                            int light=(line[i]+2*line[i+1]+line[i+2])/4;
                            sum+=alpha ? (light*line[i+3]+127)/255 : light;
                            pixels[p+stride]=pixels[p]+sum;
                        }
                    }
                } finally {image.UnlockBits(bits);}
            }
            internal bool Extract(int x,int y,int side,float[] output)
            {
                if(x<0 || y<0 || x+side>=stride || y+side>height || side<Grid)return false;
                double mean=0, power=0;
                int n=0;
                for(int row=0;row<Grid;row++){
                    int top=y+row*side/Grid, bottom=y+(row+1)*side/Grid;
                    int a=top*stride,b=bottom*stride;
                    for(int col=0;col<Grid;col++){
                        int l=x+col*side/Grid, r=x+(col+1)*side/Grid;
                        int v=pixels[b+r]-pixels[b+l]-pixels[a+r]+pixels[a+l];
                        float f=(float)v/((r-l)*(bottom-top));
                        output[n++]=f;mean+=f;power+=f*f;
                    }
                }
                mean/=n;
                power-=mean*mean*n;
                if(power<16*16*n)return false;
                double gain=1/Math.Sqrt(power);
                for(int i=0;i<n;i++)output[i]=(float)((output[i]-mean)*gain);
                return true;
            }
        }

        private static float Similarity(Glyph glyph,float[] signal)
        {
            // For unit vectors the squared distance is 2 * (1 - cosine).
            float distance=0;
            foreach(int i in glyph.Strokes){
                float d=glyph.Shape[i]-signal[i]; distance+=d*d;
            }
            if(distance>.48f)return 0;
            distance=0;
            for(int i=0;i<signal.Length;i++){
                float d=glyph.Shape[i]-signal[i]; distance+=d*d;
                if((i&31)==31 && distance>.48f)return 0;
            }
            return 1-distance*.5f;
        }

        private bool ScanGrid(Size size,int half,bool template,Glyph target,float[] peaks)
        {
            int h=size.Height;
            var signal=new float[Grid*Grid];
            int step=Math.Max(1,(int)Math.Round(h*.004));
            int y0=(int)Math.Round(h*.30)-CardReader.IconBand(size).Top;
            // Title fitting tolerates an offset of 0.8% of screen height
            // before moving the row. Cover that width for template matches
            // without lowering the score or accepting a neighboring card.
            int reach=template?2:1;
            // Card rows are centered by window height. Search only above the
            // OCR titles. Unknown layouts, covered icons and weak matches do
            // not overrule exact text.
            // Large card illustrations can fill the whole slot (14.8% of
            // window height). Keep the same bounds for outer four-card slots.
            for(int k=0;k<12;k++){
                int side=(int)Math.Round(h*(.060+.008*k));
                for(int dy=-11;dy<=10;dy++)for(int dx=-reach;dx<=reach;dx++){
                    if(!area.Extract(half+dx*step-side/2,y0+dy*step-side/2,side,signal))continue;
                    if(target!=null){
                        if(Similarity(target,signal)>=.88f)return true;
                        continue;
                    }
                    for(int i=0;i<glyphs.Count;i++){
                        float value=Similarity(glyphs[i],signal);
                        if(value>peaks[i])peaks[i]=value;
                    }
                }
            }
            return false;
        }

        private bool Accept(Bitmap strip,Size size,int center,string title,bool approximate,string rival,bool template,
                            out bool sharedConflict)
        {
            sharedConflict=false;
            int half=(int)Math.Ceiling(size.Height*.074);
            if(center<half || center+half>strip.Width)return !approximate;
            area.Load(strip,new Rectangle(center-half,0,2*half,strip.Height),false);
            // An exact title already succeeds at .88 anywhere in the grid.
            // Try just that glyph first. Ambiguous titles and conflicts
            // still require the full ranking, including ties.
            if(!approximate){
                var target=glyphs.Find(glyph=>glyph.Id==title);
                if(target!=null && ScanGrid(size,half,template,target,null))return true;
            }
            var peaks=new float[glyphs.Count];
            ScanGrid(size,half,template,null,peaks);
            float best=0, second=0, expected=0, other=-1;string id=null;
            for(int i=0;i<peaks.Length;i++){
                if(glyphs[i].Id==title)expected=peaks[i];
                if(glyphs[i].Id==rival)other=peaks[i];
                if(peaks[i]>best){second=best;best=peaks[i];id=glyphs[i].Id;}
                else second=Math.Max(second,peaks[i]);
            }
            // Some icons differ only in their faint outer ring. Require a
            // unique winner AND a much larger gap to the named icon before
            // rejecting exact text. Never distinguish identical artwork.
            // Exact homonyms distinguished only by punctuation can each
            // share artwork with unrelated titles. Require a top-scoring
            // icon and a clear lead over the other spelling, even on a tie.
            if(approximate && rival!=null)
                return other>=0 && expected>=.82f && expected>=best-.001f && expected-other>=.075f;
            // A full rendered heading can distinguish cards with the same
            // artwork. Allow only a near-tie from icon resampling.
            if(template)return expected>=.90f && expected>=best-.01f;
            if(approximate)return id==title && best>=.90f && best-second>=.03f;
            if(id==title || best<.92f || best-second<.025f || best-expected<.10f)return true;
            // Several cards use the same central symbol with different rims.
            // A rim can win even when the atlas uses older art for this card.
            // Only a fresh, independent title reading can resolve that conflict.
            int strong=0;
            foreach(float peak in peaks)if(peak>=.88f)strong++;
            sharedConflict=strong>=3;
            return false;
        }

        internal string[] Verify(Bitmap strip,Size size,string[] titles,int approximate,Dictionary<string,string> rivals=null,
                                 int templates=0,Func<int,bool> confirmTitle=null,int slotMask=-1,Point[] centers=null)
        {
            var slots=(string[])titles.Clone();
            int left=CardReader.IconBand(size).Left;
            Point[] anchors=centers ?? CardReader.Anchors(size,slots.Length);
            for(int i=0;i<slots.Length;i++){
                if((slotMask&(1<<i))==0 || String.IsNullOrEmpty(slots[i]))continue;
                string rival=null;
                if(rivals!=null)rivals.TryGetValue(slots[i],out rival);
                bool sharedConflict;
                if(!Accept(strip,size,anchors[i].X-left,slots[i],(approximate&(1<<i))!=0,rival,
                           (templates&(1<<i))!=0,out sharedConflict) &&
                   !(sharedConflict && confirmTitle!=null && confirmTitle(i)))slots[i]="";
            }
            return slots;
        }
    }
}
