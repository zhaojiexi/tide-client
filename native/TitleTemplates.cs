using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Tide
{
    // Local, worker-owned cache of rendered headings. Compare the entire
    // visible name, including punctuation, never an individual glyph.
    internal sealed class TitleTemplates
    {
        private const int Columns=96,Rows=20;
        private sealed class Shape
        {
            internal string Id;
            internal int Width,Height;
            internal float[] Signal;
        }
        private readonly Dictionary<string,string> names;
        private readonly FontStyle style;
        private readonly Dictionary<SizeF,List<Shape>> banks=new Dictionary<SizeF,List<Shape>>();

        internal TitleTemplates(Dictionary<string,string> names,FontStyle style=FontStyle.Bold)
        {
            this.names=new Dictionary<string,string>(names);
            this.style=style;
        }

        // Clip empty margins and normalize brightness. Require a complete
        // line of light text on a dark background, with real internal detail.
        private static Shape Extract(Bitmap image,Rectangle rect,byte[] pixels=null,byte[] line=null)
        {
            int w=rect.Width,h=rect.Height;
            if(w<8 || h<6 || !new Rectangle(Point.Empty,image.Size).Contains(rect))return null;
            int low=255,high=0;
            if(pixels==null)pixels=new byte[w*h];
            if(line==null)line=new byte[w*4];
            var data=image.LockBits(rect,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try{
                for(int y=0;y<h;y++){
                    Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),line,0,line.Length);
                    for(int x=0;x<w;x++){
                        int green=line[4*x+1];
                        pixels[y*w+x]=(byte)green;
                        low=Math.Min(low,green);
                        high=Math.Max(high,green);
                    }
                }
            }finally{image.UnlockBits(data);}
            return Extract(pixels,w,h,low,high);
        }

        private static Shape Extract(byte[] pixels,int w,int h,int low,int high)
        {
            int left=w,right=-1,top=h,bottom=-1;
            if(high-low<80 || high<130)return null;
            // Pick the same relative stroke coverage for antialiased text
            // even when the panel and the title use different colours.
            int threshold=(low+high+1)/2;
            for(int y=0;y<h;y++)for(int x=0;x<w;x++){
                if(pixels[y*w+x]<threshold)continue;
                left=Math.Min(left,x);right=Math.Max(right,x);
                top=Math.Min(top,y);bottom=Math.Max(bottom,y);
            }
            int width=right-left+1,height=bottom-top+1;
            if(width<8 || height<6)return null;
            float[] signal=new float[Rows*Columns];
            double sum=0,power=0;
            for(int y=0;y<Rows;y++){
                int start=(top+(2*y+1)*height/(Rows*2))*w+left;
                for(int x=0;x<Columns;x++){
                    int v=pixels[start+(2*x+1)*width/(Columns*2)];
                    signal[y*Columns+x]=v;sum+=v;power+=v*v;
                }
            }
            double mean=sum/signal.Length;
            power-=sum*mean;
            if(power<signal.Length*25*25)return null;
            double gain=1/Math.Sqrt(power);
            for(int i=0;i<signal.Length;i++)signal[i]=(float)((signal[i]-mean)*gain);
            return new Shape{Width=width,Height=height,Signal=signal};
        }

        private List<Shape> Bank(SizeF size)
        {
            List<Shape> bank;
            if(banks.TryGetValue(size,out bank))return bank;
            float pixels=size.Width;
            bank=new List<Shape>();
            int length=1;
            foreach(string word in names.Values)if(!String.IsNullOrEmpty(word))length=Math.Max(length,word.Length);
            int w=(int)Math.Ceiling(pixels*(length+2)),h=(int)Math.Ceiling(pixels*2);
            using(var image=new Bitmap(w,h))
            using(var g=Graphics.FromImage(image))
            using(var font=new Font("Microsoft YaHei",pixels,style,GraphicsUnit.Pixel))
            using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center}){
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                if(size.Height!=pixels)g.ScaleTransform(1,size.Height/pixels);
                var buffer=new byte[w*h];
                var line=new byte[w*4];
                foreach(var pair in names){
                    if(String.IsNullOrWhiteSpace(pair.Value))continue;
                    g.Clear(Color.FromArgb(35,35,35));
                    g.DrawString(pair.Value,font,Brushes.Ivory,w/2,h/2,fmt);
                    Shape shape=Extract(image,new Rectangle(0,0,w,h),buffer,line);
                    if(shape==null)continue;
                    shape.Id=pair.Key;
                    bank.Add(shape);
                }
            }
            // Keep a bounded amount of memory even after multiple resizes.
            if(banks.Count>=5)banks.Clear();
            banks[size]=bank;
            return bank;
        }

        internal string Match(Bitmap image,Rectangle region,params float[] fontSizes)
        {
            return Match(Extract(image,region),Array.ConvertAll(fontSizes,px=>new SizeF(px,px)));
        }

        // The lobby reader already has a brightness-adjusted pixel buffer.
        internal string MatchCaption(int[] argb,int stride,Rectangle region,float scale)
        {
            int w=region.Width,h=region.Height;
            if(w<8 || h<6 || stride<=0 || !new Rectangle(0,0,stride,argb.Length/stride).Contains(region))return null;
            var pixels=new byte[w*h];
            int low=255,high=0;
            for(int y=0;y<h;y++)for(int x=0;x<w;x++){
                int green=argb[(region.Y+y)*stride+region.X+x]>>8&255;
                pixels[y*w+x]=(byte)green;
                low=Math.Min(low,green);
                high=Math.Max(high,green);
            }
            // Lobby titles advance about 19px per character with 18px of
            // vertical detail at 720p. Also allow normal square glyphs.
            float px=(float)Math.Round(scale*19);
            return Match(Extract(pixels,w,h,low,high),new[]{
                new SizeF(19*scale,18*scale),new SizeF(px,px),new SizeF(px-1,px-1),
                new SizeF(px+1,px+1),new SizeF(px+2,px+2)});
        }

        private string Match(Shape sample,SizeF[] fontSizes)
        {
            if(sample==null)return null;
            string id=null;
            float best=0,second=0;
            foreach(SizeF size in fontSizes){
                if(!(size.Width>=8 && size.Width<=96) || sample.Height<size.Height*.65 || sample.Height>size.Height*1.3)continue;
                foreach(Shape glyph in Bank(size)){
                    if(Math.Abs(sample.Width-glyph.Width)>3 || Math.Abs(sample.Height-glyph.Height)>2)continue;
                    float score=0;
                    for(int i=0;i<sample.Signal.Length;i++)score+=sample.Signal[i]*glyph.Signal[i];
                    if(score>best){
                        if(glyph.Id!=id)second=best;
                        best=score;id=glyph.Id;
                    }else if(glyph.Id!=id && score>second)second=score;
                }
            }
            return best>=.90f && best-second>=.07f ? id : null;
        }
    }
}
