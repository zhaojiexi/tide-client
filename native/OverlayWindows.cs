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

    // Only the explicit controls accept clicks. Hover and rescan keep game focus.
    internal sealed class OverlayButton : PassiveLabel
    {
        internal OverlayButton()
        {
            SetStyle(ControlStyles.Selectable,false);
            Cursor=Cursors.Hand;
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
        internal const int RevealMs=1500, GameLeaveMs=2000;
        internal static Rectangle DockBounds(Size size,float scale,bool left)
        {
            int side=(int)Math.Ceiling(50*scale);
            return new Rectangle(Corner(size,scale,left),new Size(side,side));
        }
        internal static bool NearDock(Rectangle dock,float scale,Point mouse)
        {
            int margin=(int)Math.Ceiling(24*scale);
            return Rectangle.Inflate(dock,margin,margin).Contains(mouse);
        }
        internal static int DetailOffset(float scale) { return (int)Math.Ceiling(54*scale); }
        internal static float Scale(Size size) {
            return Math.Min((size.Height*.91f)/OverlayArt.Height,Math.Max(.94f,Math.Min(1.8f,size.Height/940f)));
        }
        internal static Point Corner(Size size,float scale,bool left)
        {
            return PanelAt(size,scale,(int)Math.Ceiling(50*scale),left);
        }
        // Anchor the dock, inward-facing feedback and expanded panel to the same edge.
        internal static Point PanelAt(Size size,float scale,int width,bool left)
        {
            int gap=(int)(9*scale);
            return new Point(left?gap:size.Width-width-gap,Math.Max(22,(int)(size.Height*.075)));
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
        internal static Rectangle PanelBounds(Size size,float scale,bool waiting,int panelHeight,bool left)
        {
            int width=(int)Math.Ceiling((waiting?OverlayArt.WaitingWidth:OverlayArt.Width)*scale);
            int height=(int)Math.Ceiling(panelHeight*scale);
            return new Rectangle(PanelAt(size,scale,width,left),new Size(width,height));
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
        internal static Rectangle RescanAt(Size size,float scale,bool waiting,bool lobby,bool left)
        {
            if(lobby)return MainAt(size,scale,waiting,left);
            return ButtonAt(size,scale,waiting,waiting?14:(OverlayArt.Width-OverlayArt.ToolWidth)/2,left);
        }
        internal static Rectangle MainAt(Size size,float scale,bool waiting,bool left)
        {
            int width=waiting?OverlayArt.WaitingWidth:OverlayArt.Width;
            return ButtonAt(size,scale,waiting,width-14-OverlayArt.ToolWidth,left);
        }
        internal static Rectangle RestoreAt(Size size,float scale,bool waiting,bool left)
        {
            return ButtonAt(size,scale,waiting,14,left);
        }
        internal static Rectangle SearchAt(Size size,float scale,bool waiting,bool left)
        {
            return ControlAt(size,scale,waiting,left,OverlayArt.SearchInset,waiting?52:71,
                OverlayArt.SearchWidth(waiting),OverlayArt.SearchHeight);
        }
        private static Rectangle ButtonAt(Size size,float scale,bool waiting,int x,bool left)
        {
            return ControlAt(size,scale,waiting,left,x,waiting?94:OverlayArt.GameToolsY,
                OverlayArt.ToolWidth,OverlayArt.ToolHeight);
        }
        private static Rectangle ControlAt(Size size,float scale,bool waiting,bool left,int x,int y,int width,int height)
        {
            var p=PanelAt(size,scale,(int)Math.Ceiling((waiting?OverlayArt.WaitingWidth:OverlayArt.Width)*scale),left);
            p.Offset((int)Math.Round(x*scale),(int)Math.Round(y*scale));
            return new Rectangle(p,new Size((int)Math.Ceiling(width*scale),(int)Math.Ceiling(height*scale)));
        }
        internal static Point AtSlot(Rectangle r, Size size, Size tile, bool cards)
        {
            // At small lobby sizes a fixed gap can push a team badge into
            // the next portrait's recognition rectangle.
            int y=r.Bottom+(cards?3:Math.Min(2,size.Height/400));
            if (y+tile.Height>size.Height) y=r.Top-tile.Height-3;
            return new Point(Math.Max(0,Math.Min(size.Width-tile.Width,r.X+(r.Width-tile.Width)/2)),Math.Max(0,y));
        }
        internal static Point AtOfferHeader(Point[] anchors,Size size,Size tile)
        {
            // Use the full row, including unread slots. Keep clear of the icon capture band at 20%.
            int center=(anchors[0].X+anchors[anchors.Length-1].X)/2;
            return new Point(Math.Max(0,Math.Min(size.Width-tile.Width,center-tile.Width/2)),
                Math.Max(0,(int)(size.Height*.18)-tile.Height));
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
        private readonly string sampleHero;
        private string hero;
        private HeroPicker picker;
        private readonly Bitmap scene;
        private int page;
        private bool lobbyConfirmed,dockVisible;
        private readonly DockState dock=new DockState();
        private readonly OverlayOptions demoDock;
        private readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
        private Point pointer;
        private long hintUntil;
        private bool open { get { return dock.Expanded; } }
        private readonly string[] modes={"选人界面","局内小窗","三选一"};
        private readonly string[] team={"86","41","111","54","166"};
        private string[] bench, cards;
        private readonly Timer interaction = new Timer { Interval=100 };
        private readonly Timer feedback = new Timer { Interval=1800 };
        private static readonly Color White=OverlayArt.White,Gray=OverlayArt.Gray,Mint=OverlayArt.Mint,Gold=OverlayArt.Gold;
        internal OverlayPreview(OverlayData data,OverlayOptions config,string mode)
        {
            art=new OverlayArt(data); opt=config.ForPreview();
            // A preview can be opened even when the live panel is switched off.
            demoDock=new OverlayOptions {panel=true,pinDock=config.pinDock};
            sampleHero=data.Hero(config.hero)!=null?config.hero:"157";
            SetPreviewHero(sampleHero,opt.manual);
            scene=new Bitmap(Path.Combine(Program.SiteDirectory,"assets","sky.png"));
            Text="潮汐海斗  ·  浮窗预览"; Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AutoScaleMode=AutoScaleMode.None;
            StartPosition=FormStartPosition.CenterParent; DoubleBuffered=true;
            MinimumSize=new Size(810,540);
            var a=Screen.PrimaryScreen.WorkingArea;
            ClientSize=new Size(Math.Min(a.Width-40,1280),Math.Min(a.Height-80,760));
            BackColor=Color.FromArgb(10,17,29);
            interaction.Tick+=delegate {UpdatePointer(pointer);};
            feedback.Tick+=delegate {feedback.Stop();Invalidate();};
            MouseLeave+=delegate {UpdatePointer(Point.Empty);};
            SelectPage(mode=="lobby"?0:mode=="panel"?1:2);
            ResizeRedraw=true;KeyPreview=true;
        }
        private void SetPreviewHero(string id,bool manual)
        {
            var data=art.Data;
            hero=opt.hero=id;
            opt.manual=manual;
            lobbyConfirmed=true;
            bench=new[]{"157","222","4","99","64","114","22","103","81","67","18"}
                .Where(key=>key!=hero && data.Hero(key)!=null).Take(10).ToArray();
            var available=(Dictionary<string,object>)data.Hero(hero)["augments"];
            var chosen=(opt.candidates??new string[0]).Where(key=>available.ContainsKey(key));
            var popular=data.Popular(hero,opt.stage).ToList();
            var sample=popular.Where((v,i)=>i==0 || i==3 || i==7).ToList();
            if(!chosen.Any() && sample.Count>=2 && data.DestinyItems(hero).Length>0)
                sample[1]=OverlayData.Destiny;
            cards=chosen.Concat(sample).Concat(popular).Distinct().Take(3).ToArray();
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing){
                if(picker!=null)picker.Dispose();
                interaction.Dispose();feedback.Dispose();scene.Dispose();art.Dispose();
            }
            base.Dispose(disposing);
        }
        protected override void OnKeyDown(KeyEventArgs e) { if(e.KeyCode==Keys.Escape)Close();else base.OnKeyDown(e); }
        private bool Waiting { get { return page==0 && !lobbyConfirmed; } }
        private int PreviewHeight { get { return art.PanelHeight(Waiting?null:hero,opt,page==0); } }
        private static float PreviewScale(Size size,int panelHeight,bool lobby)
        {
            float scale=LabelLayout.PanelScale(size,panelHeight);
            // Leave room for the bench when the preview is tall and narrow.
            return lobby?Math.Min(scale,size.Width*.45f/OverlayArt.Width):scale;
        }
        private int DetailY(int mode,float scale)
        {
            return mode!=0 && opt.clickToExpand ? LabelLayout.DetailOffset(scale) : 0;
        }
        private void SelectPage(int next)
        {
            feedback.Stop();
            page=next;
            lobbyConfirmed=opt.manual;
            dock.ResetInteraction();
            // Demonstrate the position once, then simulate play after the first offer.
            hintUntil=clock.ElapsedMilliseconds+LabelLayout.RevealMs;
            UpdatePointer(Point.Empty);
            Invalidate();
        }
        private void UpdatePointer(Point at)
        {
            if(picker!=null)return;
            pointer=at;
            var size=new Size(ClientSize.Width,ClientSize.Height-54);
            bool lobby=page==0;
            float scale=PreviewScale(size,PreviewHeight,lobby);
            var icon=LabelLayout.DockBounds(size,scale,opt.dockLeft);
            var body=LabelLayout.PanelBounds(size,scale,Waiting,PreviewHeight,opt.dockLeft);
            body.Offset(0,DetailY(page,scale));
            var p=new Point(at.X,at.Y-54);
            bool wasOpen=open, wasVisible=dockVisible;
            long now=clock.ElapsedMilliseconds;
            dock.Move(now,lobby,opt.clickToExpand,p,icon,body,scale);
            dockVisible=dock.Visible(now,lobby,demoDock,page==2 || now<hintUntil);
            interaction.Enabled=open || (page==1 && dockVisible && !opt.pinDock);
            bool toggle=!lobby && opt.clickToExpand && icon.Contains(p);
            Cursor=toggle || OverRescan(at) || OverMain(at) || OverPickerControl(at,false) ||
                OverPickerControl(at,true)?Cursors.Hand:Cursors.Default;
            if(wasOpen!=open || wasVisible!=dockVisible)Invalidate();
        }
        private bool OverMain(Point at)
        {
            if(!open || page==0)return false;
            Size area=new Size(ClientSize.Width,ClientSize.Height-54);
            float scale=PreviewScale(area,PreviewHeight,false);
            return LabelLayout.MainAt(area,scale,false,opt.dockLeft).Contains(at.X,at.Y-54-DetailY(page,scale));
        }
        private bool OverRescan(Point at)
        {
            if(!open || LabelLayout.ActionFor(page==0,Waiting,opt)==RescanAction.None)return false;
            Size area=new Size(ClientSize.Width,ClientSize.Height-54);
            float scale=PreviewScale(area,PreviewHeight,page==0);
            return LabelLayout.RescanAt(area,scale,Waiting,page==0,opt.dockLeft).Contains(at.X,at.Y-54-DetailY(page,scale));
        }
        private Rectangle PickerControl(bool restore,out float scale)
        {
            var area=new Size(ClientSize.Width,ClientSize.Height-54);
            scale=PreviewScale(area,PreviewHeight,page==0);
            var rect=restore?LabelLayout.RestoreAt(area,scale,Waiting,opt.dockLeft):
                LabelLayout.SearchAt(area,scale,Waiting,opt.dockLeft);
            rect.Offset(0,54+DetailY(page,scale));
            return rect;
        }
        private bool OverPickerControl(Point at,bool restore)
        {
            float scale;
            return open && (!restore || opt.manual) && PickerControl(restore,out scale).Contains(at);
        }
        private void OpenPicker()
        {
            if(picker!=null)return;
            float scale;
            var anchor=RectangleToScreen(PickerControl(false,out scale));
            var form=new HeroPicker(art,anchor,scale,Waiting?null:hero);
            picker=form;
            interaction.Stop();
            feedback.Stop();
            form.FormClosed+=delegate {
                picker=null;
                if(IsDisposed || Disposing)return;
                if(art.Data.Hero(form.SelectedHero)!=null)SetPreviewHero(form.SelectedHero,true);
                UpdatePointer(PointToClient(Cursor.Position));
                Invalidate();
            };
            form.Show(this);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if(e.Button!=MouseButtons.Left){base.OnMouseDown(e);return;}
            if (e.Y<52 && e.X>=168 && e.X<468) {
                SelectPage((e.X-168)/100);
            } else if(OverPickerControl(e.Location,false)) {
                OpenPicker();
            } else if(OverPickerControl(e.Location,true)) {
                SetPreviewHero(sampleHero,false);
                Invalidate();
            } else if(OverMain(e.Location)) {
                Close();
                return;
            } else if(OverRescan(e.Location)) {
                if(page==0)lobbyConfirmed=true;
                else SelectPage(2);
                feedback.Stop();feedback.Start();Invalidate();
            } else if(page!=0 && opt.clickToExpand && dockVisible) {
                var area=new Size(ClientSize.Width,ClientSize.Height-54);
                var icon=LabelLayout.DockBounds(area,PreviewScale(area,PreviewHeight,false),opt.dockLeft);
                if(icon.Contains(e.X,e.Y-54)){
                    dock.Toggle(clock.ElapsedMilliseconds);
                    UpdatePointer(e.Location);
                    Invalidate();
                }
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            UpdatePointer(e.Location);
        }
        protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics,ClientSize,page,open); }
        private static void Label(Graphics g,string t,float x,float y,float w,float h,float fs,Color c,bool bold=false,int align=0)
        { OverlayArt.Text(g,t,x,y,w,h,fs,c,bold,align); }
        private void DrawTeam(Graphics g,Size size,int right)
        {
            int player=Array.IndexOf(team,hero);
            if(player<0)player=3;
            var first=LobbyReader.TeamSlot(size,0);
            Label(g,"我方英雄",first.X,first.Top*.35f,right-first.X,32,16,Gray,true);
            for(int i=0;i<team.Length;i++){
                bool self=lobbyConfirmed && i==player;
                string id=self?hero:team[i];
                var info=art.Data.Hero(id);
                if(info==null)continue;
                var face=LobbyReader.TeamSlot(size,i);
                int side=Math.Min(face.Width,face.Height);
                int x=face.Right+9, cy=face.Top+face.Height/2;
                art.Icon(g,"heroes",id,face.Left+(face.Width-side)/2,cy-side/2,side,true);
                using(var badge=art.TeamBadge(id,size))
                    g.DrawImageUnscaled(badge,LabelLayout.AtSlot(face,size,badge.Size,false));
                bool subtitle=side>=44 && right-x>=90;
                Label(g,info["name"].ToString(),x,cy-(subtitle?23:12),right-x,24,side>=44?16:13,self?Gold:White,true);
                if(subtitle)Label(g,info["title"].ToString(),x,cy+1,right-x,22,12,Gray);
            }
        }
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
            int panelHeight=art.PanelHeight(showHero,opt,mode==0);
            float s=PreviewScale(size,panelHeight,mode==0);
            var panel=LabelLayout.PanelBounds(size,s,waiting,panelHeight,opt.dockLeft);
            string corner=opt.dockLeft?"左上角":"右上角";
            float rs=Math.Max(w/(float)scene.Width,h/(float)scene.Height);
            g.DrawImage(scene,(w-scene.Width*rs)*.5f,(h-scene.Height*rs)*.5f,scene.Width*rs,scene.Height*rs);
            using(var dark=new LinearGradientBrush(new Rectangle(0,0,w,h),Color.FromArgb(123,5,13,25),Color.FromArgb(212,6,14,25),90f))
                g.FillRectangle(dark,0,0,w,h);
            if(mode==0){
                int inset=expanded && opt.dockLeft?panel.Right:0;
                var teamState=g.Save();
                g.TranslateTransform(inset,0);
                DrawTeam(g,size,w/5);
                g.Restore(teamState);
                int left=inset+w/5;
                int right=expanded && !opt.dockLeft?panel.Left:w;
                int room=right-left;
                int columns=room<680?5:10;
                float gap=Math.Min((room-20)/(float)columns,h*(columns==5?.115f:.126f));
                int edge=(int)(gap*.77f);
                int origin=left+(int)((room-gap*Math.Min(columns,bench.Length))/2);
                int top=(int)(h*(columns==5?.22f:.30f));
                Label(g,"备战席",left,top-h*.15f,room,44,24,White,true,1);
                for(int i=0;i<bench.Length;i++){
                    string id=bench[i];
                    var slot=new Rectangle((int)(origin+gap*(i%columns)+(gap-edge)/2),
                        top+(i/columns)*((int)Math.Ceiling(gap*1.22f)+28),edge,edge);
                    art.Icon(g,"heroes",id,slot.X,slot.Y,edge);
                    using(var badge=art.Bench(id,false,Math.Min(1.45f,gap/86f)))
                        g.DrawImageUnscaled(badge,LabelLayout.AtSlot(slot,size,badge.Size,false));
                    Label(g,art.Data.Hero(id)["name"].ToString(),slot.X-gap*.13f,slot.Bottom+gap*.42f,edge+gap*.26f,28,13,Gray,false,1);
                }
                Label(g,lobbyConfirmed?"已确认 · "+art.Data.Hero(hero)["name"]:"队伍和备战席胜率",left,h*.66f,room,44,25,White,true,1);
                string hint=expanded?(lobbyConfirmed?"移开鼠标收起小窗":"搜索英雄或点击「重新识别英雄」"):
                    "悬停"+corner+"的奶糖鹿"+(lobbyConfirmed?"查看出装和加点":"，展开后可搜索英雄");
                Label(g,hint,left,h*.66f+53,room,30,14,Gray,false,1);
            }
            if(mode==1){
                var content=g.Save();
                int tw=Math.Min(opt.dockLeft?w-panel.Right:panel.Left,Math.Max(420,w-panel.Width-70));
                if(opt.dockLeft)g.TranslateTransform(w-tw,0);
                art.Icon(g,"heroes",hero,tw/2-43,h*.29f,86,true);
                Label(g,art.Data.Hero(hero)["name"].ToString(),0,h*.29f+96,tw,42,26,White,true,1);
                string hint=expanded ? (opt.clickToExpand?"再次点击小鹿收起，或移开鼠标 2 秒":"移开鼠标 2 秒后收起小窗")
                    : opt.clickToExpand?"移到"+corner+"，点击小鹿展开小窗":"悬停在"+corner+"的小鹿上展开小窗";
                string sub=expanded && opt.cards?"点击「"+OverlayArt.CardRescanLabel+"」预览选牌标注":
                    opt.pinDock?"小鹿在对局中始终显示":"首轮选牌结束后小鹿会隐藏，鼠标靠近时显示";
                Label(g,hint,0,h*.29f+155,tw,28,16,White,false,1);
                Label(g,sub,0,h*.29f+191,tw,24,13,Gray,false,1);
                g.Restore(content);
            }
            if(mode==2) {
                var anchors=CardReader.Anchors(size,3);
                var best=art.Data.BestCards(hero,cards,opt.stage);
                int width=(int)(h*.285f);
                if(cards.Length>0)
                    using(var header=art.OfferHeader(hero,opt.manual,s))
                        g.DrawImageUnscaled(header,LabelLayout.AtOfferHeader(anchors,size,header.Size));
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
                    using(var tag=art.Badge(hero,id,opt,s,best[i])) g.DrawImageUnscaled(tag,LabelLayout.AtCard(anchors[i],size,tag.Size));
                    if(id==OverlayData.Destiny)
                        using(var hint=art.DestinyHint(hero,LabelLayout.HintScale(size)))
                            g.DrawImageUnscaled(hint,LabelLayout.AtDestiny(anchors[i],size,hint.Size));
                }
                float footer=cards.Contains(OverlayData.Destiny)?h*.88f:h*.76f;
                Label(g,"总榜按当前英雄的全部品质符文胜率排序",0,footer,w,34,16,White,true,1);
                Label(g,"可在主窗口选择三张候选符文，再回来查看标注效果",0,footer+33,w,22,13,Gray,false,1);
            }
            string message=feedback.Enabled?(mode==0?"已确认英雄":"预览 · "+cards.Length+" 张卡牌"):null;
            int dy=DetailY(mode,s);
            if((!expanded || dy!=0) && (mode!=1 || dockVisible || expanded))
                using(var tile=art.Dock(s,opt.dockLeft,expanded?null:message))
                    g.DrawImageUnscaled(tile,LabelLayout.PanelAt(size,s,tile.Width,opt.dockLeft));
            g.TranslateTransform(0,dy);
            if(expanded)
                using(var tile=art.Panel(showHero,opt,s,mode==0,message))
                    g.DrawImageUnscaled(tile,panel.Location);
            if(expanded)
                using(var button=OverlayArt.SearchTile(s,waiting))g.DrawImageUnscaled(button,LabelLayout.SearchAt(size,s,waiting,opt.dockLeft).Location);
            if(expanded && opt.manual)
                using(var button=OverlayArt.RestoreTile(s))g.DrawImageUnscaled(button,LabelLayout.RestoreAt(size,s,waiting,opt.dockLeft).Location);
            var action=LabelLayout.ActionFor(mode==0,waiting,opt);
            if(expanded && action!=RescanAction.None)
                using(var button=OverlayArt.RescanTile(s,action))g.DrawImageUnscaled(button,LabelLayout.RescanAt(size,s,waiting,mode==0,opt.dockLeft).Location);
            if(expanded && mode!=0)
                using(var button=OverlayArt.MainTile(s))g.DrawImageUnscaled(button,LabelLayout.MainAt(size,s,waiting,opt.dockLeft).Location);
            g.Restore(saved);
        }
        internal void Export(string directory)
        {
            for(int i=0;i<3;i++) using(var image=new Bitmap(1280,774)) using(var g=Graphics.FromImage(image)){
                Draw(g,image.Size,i,i==1);
                image.Save(Path.Combine(directory,new[]{"bench","panel","cards"}[i]+".png"),ImageFormat.Png);
            }
            bool selected=lobbyConfirmed;
            try {
                foreach(bool known in new[]{false,true})using(var image=new Bitmap(1280,774))using(var g=Graphics.FromImage(image)){
                    lobbyConfirmed=known;
                    Draw(g,image.Size,0,true);
                    image.Save(Path.Combine(directory,known?"lobby-selected.png":"lobby-waiting.png"),ImageFormat.Png);
                }
            } finally {lobbyConfirmed=selected;}
        }
    }
}
