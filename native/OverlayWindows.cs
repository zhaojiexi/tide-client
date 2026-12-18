using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Tide
{
    // A separate, non-interactive layered window. Neither the game nor the client
    // owns this handle. The mouse and keyboard stay with the foreground application.
    internal class PassiveLabel : Form
    {
        [StructLayout(LayoutKind.Sequential, Pack=1)]
        private struct Blend { public byte op, flags, alpha, format; }
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window,IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc,IntPtr image);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr image);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("user32.dll", SetLastError=true)] private static extern bool UpdateLayeredWindow(
            IntPtr window, IntPtr screen, ref Point at, ref Size size, IntPtr dc, ref Point from,
            int key, ref Blend blend, int flags);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h,IntPtr top,int x,int y,int w,int height,uint flags);
        internal PassiveLabel()
        {
            FormBorderStyle=FormBorderStyle.None; ShowInTaskbar=false; StartPosition=FormStartPosition.Manual;
            AutoScaleMode=AutoScaleMode.None; TopMost=true;
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams {
            get {
                var cp=base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80000 | 0x20 | 0x80; // NOACTIVATE, LAYERED, TRANSPARENT, TOOLWINDOW
                return cp;
            }
        }
        internal void Present(Bitmap tile, Point p)
        {
            Size size=tile.Size;
            Point from=Point.Empty;
            var blend=new Blend {alpha=255,format=1};
            IntPtr dc=GetDC(IntPtr.Zero), buffer=CreateCompatibleDC(dc), img=IntPtr.Zero, old=IntPtr.Zero;
            try {
                img=tile.GetHbitmap(Color.FromArgb(0)); old=SelectObject(buffer,img);
                if (!UpdateLayeredWindow(Handle,dc,ref p,ref size,buffer,ref from,0,ref blend,2))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                if(!Visible) Show();
                SetWindowPos(Handle,new IntPtr(-1),p.X,p.Y,size.Width,size.Height,0x0010|0x0040);
            }
            finally {
                if(old!=IntPtr.Zero) SelectObject(buffer,old);
                if(img!=IntPtr.Zero) DeleteObject(img);
                DeleteDC(buffer);ReleaseDC(IntPtr.Zero,dc);
            }
        }
    }

    // Only this small control accepts a click. The panel and all other labels
    // remain click-through, and the game keeps keyboard focus.
    internal sealed class RescanButton : PassiveLabel
    {
        internal RescanButton()
        {
            SetStyle(ControlStyles.Selectable,false);
            Cursor=Cursors.Hand;
            AccessibleName="重新识别当前海克斯卡牌";
        }
        protected override CreateParams CreateParams {
            get { var cp=base.CreateParams; cp.ExStyle &= ~0x20; return cp; }
        }
        protected override void WndProc(ref Message message)
        {
            if(message.Msg==0x0021) { message.Result=new IntPtr(3); return; } // WM_MOUSEACTIVATE, MA_NOACTIVATE
            base.WndProc(ref message);
        }
    }

    internal enum RescanAction { None, Hero, Cards }

    internal static class LabelLayout
    {
        internal static float Scale(Size size) {
            return Math.Min((size.Height*.91f)/OverlayArt.Height,Math.Max(.94f,Math.Min(1.8f,size.Height/940f)));
        }
        internal static Point Corner(Size size,float scale)
        {
            return new Point(size.Width-(int)Math.Ceiling(59*scale), Math.Max(22,(int)(size.Height*.075)));
        }
        internal static Point PanelAt(Size size,float scale,int width)
        {
            var p=Corner(size,scale);
            return new Point(size.Width-width-(int)(9*scale),p.Y);
        }
        internal static Point DockAt(Size size,float scale,int width)
        {
            var p=Corner(size,scale);
            p.X+=(int)Math.Ceiling(50*scale)-width;
            return p;
        }
        internal static RescanAction ActionFor(bool lobby,bool waiting,OverlayOptions opt)
        {
            if(lobby || waiting)return opt.manual?RescanAction.None:RescanAction.Hero;
            return opt.cards?RescanAction.Cards:RescanAction.None;
        }
        internal static float PanelScale(Size size, int height)
        {
            return Math.Min(Scale(size),size.Height*.91f/height);
        }
        internal static Rectangle PanelBounds(Size size,float scale,bool waiting,int panelHeight)
        {
            int width=(int)Math.Ceiling((waiting?OverlayArt.WaitingWidth:OverlayArt.Width)*scale);
            int height=(int)Math.Ceiling(panelHeight*scale);
            return new Rectangle(PanelAt(size,scale,width),new Size(width,height));
        }
        internal static float HintScale(Size size)
        {
            return Math.Min(Scale(size),size.Height*.323f/OverlayArt.DestinyWidth);
        }
        internal static Point AtDestiny(Point anchor,Size size,Size tile)
        {
            return new Point(Math.Max(0,Math.Min(size.Width-tile.Width,anchor.X-tile.Width/2)),
                Math.Min(size.Height-tile.Height,(int)(size.Height*.70)));
        }
        internal static Rectangle RescanAt(Size size,float scale,bool waiting)
        {
            var p=PanelAt(size,scale,(int)Math.Ceiling((waiting?OverlayArt.WaitingWidth:OverlayArt.Width)*scale));
            p.Offset((int)Math.Round((waiting?200:254)*scale),(int)Math.Round((waiting?52:383)*scale));
            return new Rectangle(p,new Size((int)Math.Ceiling(94*scale),(int)Math.Ceiling(27*scale)));
        }
        internal static Point AtSlot(Rectangle r, Size size, Size tile, bool cards)
        {
            int y=cards?r.Bottom+3:r.Bottom+2;
            if (y+tile.Height>size.Height) y=r.Top-tile.Height-3;
            return new Point(Math.Max(0,Math.Min(size.Width-tile.Width,r.X+(r.Width-tile.Width)/2)),Math.Max(0,y));
        }
        internal static Point AtCard(Point anchor,Size size,Size tile)
        {
            return new Point(Math.Max(0,Math.Min(size.Width-tile.Width,anchor.X-tile.Width/2)),Math.Max(0,anchor.Y-tile.Height));
        }
    }

    // The local preview uses the same generated badges and panel as the desktop layer.
    // Its sample stage never reads the user's screen, inputs or game.
    internal sealed class OverlayPreview : Form
    {
        private readonly OverlayArt art;
        private readonly OverlayOptions opt;
        private readonly string hero;
        private readonly Bitmap scene;
        private int page;
        private bool open,lobbyConfirmed;
        private readonly string[] modes={"备战席","局内小窗","三选一"};
        private readonly string[] bench, cards;
        private readonly Timer leave = new Timer { Interval=950 };
        private readonly Timer feedback = new Timer { Interval=1800 };
        private static readonly Color White=OverlayArt.White,Gray=OverlayArt.Gray,Mint=OverlayArt.Mint,Gold=OverlayArt.Gold;
        internal OverlayPreview(OverlayData data,OverlayOptions config,string mode)
        {
            art=new OverlayArt(data); opt=config;
            hero=data.Hero(config.hero)!=null?config.hero:"157";
            bench=new[]{"157","222","4","99","64","114","22","103","81","67"}.Where(id=>data.Hero(id)!=null).ToArray();
            var chosen=(config.candidates??new string[0]).Where(id=>((Dictionary<string,object>)data.Hero(hero)["augments"]).ContainsKey(id));
            var sample=data.Popular(hero,config.stage).Take(9).Where((v,i)=>i==0 || i==3 || i==7).ToList();
            if(!chosen.Any() && sample.Count>=2 && data.DestinyItems(hero).Length>0)
                sample[1]=OverlayData.Destiny;
            cards=chosen.Concat(sample)
                .Concat(data.Popular(hero,config.stage)).Distinct().Take(3).ToArray();
            scene=new Bitmap(Path.Combine(Program.SiteDirectory,"assets","sky.png"));
            Text="潮汐海斗  ·  浮窗预览"; Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AutoScaleMode=AutoScaleMode.None;
            StartPosition=FormStartPosition.CenterParent; DoubleBuffered=true;
            MinimumSize=new Size(810,540);
            var a=Screen.PrimaryScreen.WorkingArea;
            ClientSize=new Size(Math.Min(a.Width-40,1280),Math.Min(a.Height-80,760));
            BackColor=Color.FromArgb(10,17,29);
            page=mode=="lobby"?0:mode=="panel"?1:2;open=page==1;lobbyConfirmed=opt.manual;
            leave.Tick+=delegate {leave.Stop();open=false;Invalidate();};
            feedback.Tick+=delegate {feedback.Stop();Invalidate();};
            MouseLeave+=delegate {if(open && !leave.Enabled) leave.Start();};
            ResizeRedraw=true;KeyPreview=true;
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing){leave.Dispose();feedback.Dispose();scene.Dispose();art.Dispose();}
            base.Dispose(disposing);
        }
        protected override void OnKeyDown(KeyEventArgs e) { if(e.KeyCode==Keys.Escape)Close();else base.OnKeyDown(e); }
        private bool Waiting { get { return page==0 && !lobbyConfirmed; } }
        private int PreviewHeight { get { return art.PanelHeight(Waiting?null:hero,opt,page==0); } }
        private bool OverRescan(Point at)
        {
            if(!open || LabelLayout.ActionFor(page==0,Waiting,opt)==RescanAction.None)return false;
            Size area=new Size(ClientSize.Width,ClientSize.Height-54);
            return LabelLayout.RescanAt(area,LabelLayout.PanelScale(area,PreviewHeight),Waiting).Contains(at.X,at.Y-54);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Y<52 && e.X>=168 && e.X<468) {
                leave.Stop();feedback.Stop();page=(e.X-168)/100;open=page==1;lobbyConfirmed=opt.manual;Invalidate();
            } else if(e.Button==MouseButtons.Left && OverRescan(e.Location)) {
                leave.Stop();Cursor=Cursors.Default;
                if(page==0)lobbyConfirmed=true;
                else {page=2;open=false;}
                feedback.Stop();feedback.Start();Invalidate();
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor=OverRescan(e.Location)?Cursors.Hand:Cursors.Default;
            Size area=new Size(ClientSize.Width,ClientSize.Height-54);
            float s=LabelLayout.PanelScale(area,PreviewHeight);
            var point=LabelLayout.Corner(area,s);
            var hot=new Rectangle(point,new Size((int)(50*s),(int)(50*s)));
            var body=LabelLayout.PanelBounds(area,s,Waiting,PreviewHeight);
            var p=new Point(e.X,e.Y-54);
            if(hot.Contains(p) || (open && body.Contains(p))) {
                leave.Stop();if(!open){open=true;Invalidate();}
            } else if(open && !leave.Enabled) leave.Start();
        }
        protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics,ClientSize,page,open); }
        private static void Label(Graphics g,string t,float x,float y,float w,float h,float fs,Color c,bool bold=false,int align=0)
        { OverlayArt.Text(g,t,x,y,w,h,fs,c,bold,align); }
        private void Draw(Graphics g,Size frame,int mode,bool expanded)
        {
            var saved=g.Save();
            OverlayArt.Setup(g);
            g.Clear(Color.FromArgb(12,19,31));
            Label(g,"潮汐  /  浮窗预览",22,0,145,54,16,White,true);
            for(int i=0;i<3;i++){
                if(i==mode) OverlayArt.Box(g,169+100*i,10,96,34,9,Color.FromArgb(28,68,76),Color.FromArgb(46,110,113));
                Label(g,modes[i],168+i*100,0,100,54,14,i==mode?Mint:Gray,i==mode,1);
            }
            Label(g,"模拟画面   ·   ESC 关闭",frame.Width-260,0,234,54,13,Gray,false,2);
            g.TranslateTransform(0,54);
            Size size=new Size(frame.Width,frame.Height-54);
            int w=size.Width,h=size.Height;
            g.SetClip(new Rectangle(0,0,w,h),CombineMode.Intersect);
            bool waiting=mode==0 && !lobbyConfirmed;
            string showHero=waiting?null:hero;
            float s=LabelLayout.PanelScale(size,art.PanelHeight(showHero,opt,mode==0));
            float rs=Math.Max(w/(float)scene.Width,h/(float)scene.Height);
            g.DrawImage(scene,(w-scene.Width*rs)*.5f,(h-scene.Height*rs)*.5f,scene.Width*rs,scene.Height*rs);
            using(var dark=new LinearGradientBrush(new Rectangle(0,0,w,h),Color.FromArgb(123,5,13,25),Color.FromArgb(212,6,14,25),90f))
                g.FillRectangle(dark,0,0,w,h);
            if(mode==0){
                int room=expanded && lobbyConfirmed?w-(int)(OverlayArt.Width*s)-24:w;
                float gap=Math.Min((room-30)/10f,h*.126f);
                int edge=(int)(gap*.77f);
                int origin=(int)((room-gap*bench.Length)/2);
                Label(g,"可用英雄",0,h*.16f,room,44,24,White,true,1);
                for(int i=0;i<bench.Length;i++){
                    string id=bench[i];
                    var slot=new Rectangle((int)(origin+gap*i+(gap-edge)/2), (int)(h*.30f),edge,edge);
                    art.Icon(g,"heroes",id,slot.X,slot.Y,edge);
                    using(var badge=art.Bench(id,false,Math.Min(1.45f,gap/86f)))
                        g.DrawImageUnscaled(badge,LabelLayout.AtSlot(slot,size,badge.Size,false));
                    Label(g,art.Data.Hero(id)["name"].ToString(),slot.X-gap*.13f,slot.Bottom+gap*.42f,edge+gap*.26f,28,13,Gray,false,1);
                }
                Label(g,lobbyConfirmed?"已确认 · "+art.Data.Hero(hero)["name"]:"备战席胜率",0,h*.66f,room,44,25,White,true,1);
                Label(g,lobbyConfirmed?"悬停右上角头像查看出装和加点":"悬停右上角「潮」字，点击「重新识别」模拟选中英雄",0,h*.66f+53,room,30,14,Gray,false,1);
            }
            if(mode==1){
                int tw=Math.Max(420,w-(int)(OverlayArt.Width*s)-70);
                art.Icon(g,"heroes",hero,tw/2-43,h*.29f,86,true);
                Label(g,art.Data.Hero(hero)["name"].ToString(),0,h*.29f+96,tw,42,26,White,true,1);
                Label(g,"将鼠标移到右上角头像，展开局内小窗",0,h*.29f+155,tw,28,16,White,false,1);
                Label(g,opt.cards?"点击「重新识别」预览选牌标注  ·  移开鼠标自动收起":"鼠标移开自动收起",0,h*.29f+191,tw,24,13,Gray,false,1);
            }
            if(mode==2) {
                var anchors=CardReader.Anchors(size,3);
                int width=(int)(h*.285f);
                Label(g,"海克斯选择",0,h*.056f,w,37,23,White,true,1);
                for(int i=0;i<cards.Length;i++){
                    string id=cards[i];
                    int cx=anchors[i].X;
                    var x=cx-width/2;
                    OverlayArt.Box(g,x,h*.19f,width,h*.5f,15,Color.FromArgb(225,13,26,42),Color.FromArgb(150,143,179,192));
                    float icon=h*.088f;
                    art.Icon(g,"augments",id,cx-icon/2,h*.31f,icon);
                    Label(g,art.Data.Aug(id),x+4,h*.41f,width-8,h*.081f,Math.Min(17,h*.023f),White,true,1);
                    var detail=(Dictionary<string,object>)art.Data.Augments[id];
                    string rarity=detail["rarity"].ToString();
                    Label(g,rarity=="prismatic"?"棱彩":rarity=="gold"?"金色":"银色",x,h*.54f,width,25,14,Gold,false,1);
                    using(var tag=art.Badge(hero,id,opt,s)) g.DrawImageUnscaled(tag,LabelLayout.AtCard(anchors[i],size,tag.Size));
                    if(id==OverlayData.Destiny)
                        using(var hint=art.DestinyHint(hero,LabelLayout.HintScale(size)))
                            g.DrawImageUnscaled(hint,LabelLayout.AtDestiny(anchors[i],size,hint.Size));
                }
                float footer=cards.Contains(OverlayData.Destiny)?h*.88f:h*.76f;
                Label(g,art.Data.Hero(hero)["name"]+"  ·  "+(opt.stage==0?"综合胜率":"第 "+opt.stage+" 轮"),0,footer,w,34,18,White,true,1);
                Label(g,"可在主窗口选择三张候选符文，再回来查看标注效果",0,footer+33,w,22,13,Gray,false,1);
            }
            string message=feedback.Enabled?(mode==0?"已确认英雄":"预览 · "+cards.Length+" 张卡牌"):null;
            using(var tile=expanded?art.Panel(showHero,opt,s,mode==0,message):art.Dock(showHero,s,message))
                g.DrawImageUnscaled(tile,expanded?LabelLayout.PanelAt(size,s,tile.Width):LabelLayout.DockAt(size,s,tile.Width));
            if(expanded && LabelLayout.ActionFor(mode==0,waiting,opt)!=RescanAction.None)
                using(var button=OverlayArt.RescanTile(s))g.DrawImageUnscaled(button,LabelLayout.RescanAt(size,s,waiting).Location);
            g.Restore(saved);
        }
        internal void Export(string directory)
        {
            for(int i=0;i<3;i++) using(var image=new Bitmap(1280,774)) using(var g=Graphics.FromImage(image)){
                Draw(g,image.Size,i,i==1);
                image.Save(Path.Combine(directory,new[]{"bench","panel","cards"}[i]+".png"),ImageFormat.Png);
            }
            // Export a populated panel only for the isolated, offline smoke profile.
            string[] original=opt.held;
            bool selected=lobbyConfirmed;
            try {
                foreach(bool known in new[]{false,true})using(var image=new Bitmap(1280,774))using(var g=Graphics.FromImage(image)){
                    lobbyConfirmed=known;
                    Draw(g,image.Size,0,true);
                    image.Save(Path.Combine(directory,known?"lobby-selected.png":"lobby-waiting.png"),ImageFormat.Png);
                }
                opt.held=new[]{OverlayData.Destiny}.Concat(art.Data.Popular(hero,0)).Distinct().Take(4).ToArray();
                using(var image=new Bitmap(1280,774))using(var g=Graphics.FromImage(image)){
                    Draw(g,image.Size,1,true);
                    image.Save(Path.Combine(directory,"panel-held.png"),ImageFormat.Png);
                }
            } finally {opt.held=original;lobbyConfirmed=selected;}
        }
    }
}
