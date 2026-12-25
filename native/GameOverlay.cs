using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Tide
{
    internal sealed class GameOverlay : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd,StringBuilder text,int length);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd,out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd,ref Point point);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
        private readonly Timer timer=new Timer{Interval=140};
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private readonly List<PassiveLabel> labels=new List<PassiveLabel>();
        private OverlayButton rescanButton, mainButton, dockButton, searchButton, restoreButton;
        private HeroPicker picker;
        private float searchScale;
        private readonly DockState dock=new DockState();
        private bool ClickDock { get { return kind==2 && opt.clickToExpand; } }
        private const int CardAttempts=4;
        private int refreshRemaining;
        private const int HeroAttempts=4;
        private const string Viego="234";
        // A cold start can catch Viego inside another champion. Count actual
        // foreground samples, not seconds spent loading or tabbed out.
        private const int BodyChecks=10;
        private int viegoChecks;
        private int heroRemaining;
        private long lastLobbyHero;
        private RescanAction buttonAction;
        private long feedbackUntil;
        private string feedback;
        private readonly Action<string,string,bool> notify;
        private OverlayArt art;
        private OverlayData data, queuedData;
        private Dictionary<string,string> names;
        private LobbyReader lobby;
        private CardReader reader;
        private int readerEpoch;
        internal event Action OpenMain;
        private OverlayOptions opt=new OverlayOptions();
        private bool disposed, scanning, manual, inLobby, hudConfirmed, lastSession;
        private IntPtr foreground, game;
        private SessionHero sessionHero;
        private string current, lastStatus, candidateHero;
        private int epoch, misses, confirmed;
        private string[] visible=new string[0], prior=new string[0];
        private Point[] displayAnchors;
        private string[] lastCompleteOffer=new string[0];
        private bool groupPending;
        private long groupDeadline;
        private int freshOfferSlots=-1;
        private bool cardSurface;
        private readonly string diagnosticPath;
        private long nextDiagnostic;
        private long nextScan, nextHud, lastLobby;
        private Rectangle bounds;
        private string benchKey, lastRendered;
        private LobbyResult seated;
        private int kind;
        internal bool InSession { get { return inLobby || game!=IntPtr.Zero; } }
        internal int HeroRevision { get { return opt.heroRevision; } }
        internal string LockedHero { get { return manual?current:null; } }
        // A dock is available even when the lobby probe found no portraits.
        // Keep the last champion for the loading-screen handoff, but don't show
        // their build indefinitely if the selection screen disappears.
        private string PanelHero {
            get { return kind==1 && !manual && (!inLobby || clock.ElapsedMilliseconds-lastLobbyHero>5000)?null:current; }
        }

        internal GameOverlay(OverlayData stats,Action<string,string,bool> post)
        {
            if(!String.IsNullOrEmpty(Program.AppHome) &&
               File.Exists(Path.Combine(Program.AppHome,"overlay-debug.txt")))
                diagnosticPath=Path.Combine(Program.AppHome,"overlay-debug.log");
            data=stats; notify=post; art=new OverlayArt(stats);
            names=data.Augments.Keys.ToDictionary(id=>id,id=>data.Aug(id));
            timer.Tick+=Tick;
        }
        // A statistics refresh must not lose the game handle, manual corrections
        // or the end-of-game notification. Swap readers between capture jobs.
        internal void UpdateData(OverlayData value)
        {
            if(data==value){queuedData=null;return;}
            epoch++;
            if(scanning || picker!=null){queuedData=value;return;}
            var nextArt=new OverlayArt(value);
            HideAll();ClearLabels();
            art.Dispose();art=nextArt;data=value;queuedData=null;
            names=data.Augments.Keys.ToDictionary(id=>id,id=>data.Aug(id));
            reader=null;nextScan=nextHud=0;
            if(current!=null && data.Hero(current)==null){
                current=null;hudConfirmed=false;
                if(sessionHero!=null)sessionHero.Save(null);
            }
        }
        internal void Configure(OverlayOptions value)
        {
            // A WebView message queued before a native selection must not undo it.
            if(value.heroRevision<HeroRevision){
                value.heroRevision=HeroRevision;
                value.manual=manual;
                value.hero=opt.hero;
            }
            if(game!=IntPtr.Zero && (value.gameRevision<opt.gameRevision || value.sessionRevision<opt.sessionRevision))return;
            if(opt.gameRevision!=value.gameRevision){
                epoch++;
                // The web UI acknowledges lobby entry by resetting the match.
                // Do not lose the first player sample or a pending user retry.
                if(kind!=1)ClearLabels();
                else ClearOffer();
            } else if(opt.sessionRevision!=value.sessionRevision || opt.hero!=value.hero)epoch++;
            if(opt.cards!=value.cards){
                epoch++; ClearOffer(); nextScan=0;
                if(!value.cards)dock.ObserveOffer(clock.ElapsedMilliseconds,false,false);
                if(heroRemaining==0)CancelRefresh();
            }
            if(opt.panel && !value.panel)CancelRefresh();
            if(!value.enabled || !value.panel || value.dockLeft!=opt.dockLeft ||
               value.clickToExpand!=opt.clickToExpand || value.manual!=manual ||
               (manual && value.hero!=current))DismissPicker();
            if(opt.panel!=value.panel || opt.dockLeft!=value.dockLeft || opt.clickToExpand!=value.clickToExpand){
                dock.ResetInteraction();HideButtons();
            }
            opt=value;
            bool pin=value.manual && data.Hero(value.hero)!=null;
            if(pin!=manual || (pin && current!=value.hero)){
                ChangeHeroMode(pin?value.hero:null);
                Status(pin?"本局已锁定 "+data.Hero(current)["name"]:"等待自动识别英雄");
            }
            if(current==opt.hero)SaveSession();
            lastRendered=null;
            if (value.enabled && (value.panel || value.bench || value.cards)) {
                if (!timer.Enabled || timer.Interval==1000) { timer.Interval=140;timer.Start(); Status("等待英雄联盟窗口进入前台"); }
            } else {
                timer.Stop(); epoch++; HideAll(); ClearLabels();foreground=IntPtr.Zero;
                // If disabled mid-game, only watch the known window for the game end.
                if(game!=IntPtr.Zero){timer.Interval=1000;timer.Start();}
                Status(value.enabled?"请先开启一项标注":"实战识别已关闭");
            }
        }
        public void Dispose()
        {
            disposed=true;epoch++;
            timer.Stop();timer.Dispose();
            DismissPicker();
            if(searchButton!=null)searchButton.Dispose();
            if(restoreButton!=null)restoreButton.Dispose();
            if(rescanButton!=null)rescanButton.Dispose();
            if(mainButton!=null)mainButton.Dispose();
            if(dockButton!=null)dockButton.Dispose();
            foreach(var label in labels) label.Dispose();
            labels.Clear();art.Dispose();
        }
        private void Status(string text,string hero=null,bool reset=false)
        {
            if (disposed || (lastStatus==text && lastSession==InSession && !reset && hero==null)) return;
            lastStatus=text;lastSession=InSession;notify(text,hero,reset);
        }
        private void ClearLabels()
        {
            CancelRefresh();
            ClearOffer();
            dock.ObserveOffer(clock.ElapsedMilliseconds,false,false);
            seated=null;benchKey=null;lastRendered=null;
            candidateHero=null;confirmed=0;dock.ResetInteraction();
        }
        private void ClearOffer()
        {
            visible=prior=new string[0];
            lastCompleteOffer=new string[0];
            displayAnchors=null;
            misses=0;
            groupPending=false;
            groupDeadline=0;
        }

        private void HideUnused(int from)
        {
            for(int i=from;i<labels.Count;i++) if(labels[i].Visible) labels[i].Hide();
        }
        private void HideAll()
        {
            HideUnused(0);lastRendered=null;HideButtons();
        }
        private void HideButtons()
        {
            buttonAction=RescanAction.None;
            if(searchButton!=null && searchButton.Visible)searchButton.Hide();
            if(restoreButton!=null && restoreButton.Visible)restoreButton.Hide();
            if(rescanButton!=null && rescanButton.Visible)rescanButton.Hide();
            if(mainButton!=null && mainButton.Visible)mainButton.Hide();
            if(dockButton!=null && dockButton.Visible)dockButton.Hide();
        }
        private void CancelRefresh()
        {
            heroRemaining=refreshRemaining=0; feedbackUntil=0; feedback=null;
        }
        private bool PanelClick(MouseEventArgs args)
        {
            return args.Button==MouseButtons.Left && picker==null && !disposed && opt.enabled && opt.panel &&
                foreground!=IntPtr.Zero && GetForegroundWindow()==foreground &&
                (kind==1 || (kind==2 && foreground==game));
        }
        private void ChangeHeroMode(string hero)
        {
            epoch++;manual=hero!=null;current=hero;
            if(!manual && sessionHero!=null)sessionHero.Save(null);
            CancelRefresh();
            candidateHero=null;confirmed=0;hudConfirmed=false;viegoChecks=0;
            nextHud=nextScan=0;lastRendered=null;
        }
        private void ApplyPanelChoice(string hero)
        {
            if(disposed || (hero==null && !manual) || (hero!=null && data.Hero(hero)==null))return;
            opt.heroRevision++;
            opt.manual=hero!=null;
            if(hero!=null)opt.hero=hero;
            ChangeHeroMode(hero);
            if(manual){
                SaveSession();
                Status("本局已锁定 "+data.Hero(hero)["name"],hero);
            }else{
                // Restore is a portrait rescan even in a game with active card labels.
                lastStatus=null;
                BeginHeroRefresh();
            }
        }
        private void DismissPicker()
        {
            var form=picker;
            picker=null;
            if(form!=null && !form.IsDisposed)form.Close();
        }
        private void RequestSearch(object sender,MouseEventArgs args)
        {
            if(!dock.Expanded || !PanelClick(args) || searchButton==null || !searchButton.Visible)return;
            IntPtr target=foreground;
            try {
                epoch++;
                var form=new HeroPicker(art,searchButton.Bounds,searchScale,PanelHero);
                picker=form;
                form.FormClosed+=delegate {
                    if(picker!=form)return;
                    picker=null;
                    lastRendered=null;nextScan=0;
                    if(disposed || target!=foreground || !IsWindow(target) || IsIconic(target))return;
                    // Return focus only when the picker owns it. Never override Alt+Tab.
                    var active=GetForegroundWindow();
                    if(form.IsHandleCreated && active==form.Handle)SetForegroundWindow(target);
                    if(form.SelectedHero!=null)ApplyPanelChoice(form.SelectedHero);
                };
                form.Show();
            } catch(Exception ex) {
                DismissPicker();
                Program.SmokeLog("Hero search: "+ex.GetType().Name);
                Status("暂时无法搜索，请在主界面切换英雄");
            }
        }
        private void RequestRestore(object sender,MouseEventArgs args)
        {
            if(dock.Expanded && manual && PanelClick(args))ApplyPanelChoice(null);
        }
        private void RequestDock(object sender,MouseEventArgs args)
        {
            if(!ClickDock || !PanelClick(args) || dockButton==null || !dockButton.Visible ||
               !dockButton.ClientRectangle.Contains(args.Location) || refreshRemaining>0 || heroRemaining>0)return;
            dock.Toggle(clock.ElapsedMilliseconds);
            try { PaintLabels(); }
            catch(Exception) { ClearLabels();HideAll();Status("小窗暂时不可用"); }
        }
        private void RequestMain(object sender,MouseEventArgs args)
        {
            if(kind!=2 || !dock.Expanded || !PanelClick(args) || OpenMain==null)return;
            dock.ResetInteraction();
            HideAll();
            OpenMain();
        }
        private void RequestRescan(object sender,MouseEventArgs args)
        {
            if(!dock.Expanded || !PanelClick(args))return;
            var action=LabelLayout.ActionFor(kind==1,PanelHero==null,opt);
            if(action==RescanAction.None || action!=buttonAction)return;
            if(action==RescanAction.Hero)BeginHeroRefresh();
            else BeginRefresh();
            // On the next regular tick the panel will already be out of the title band.
            // This also avoids issuing a second capture while an old scan is completing.
            try { PaintLabels(); }
            catch(Exception) { ClearLabels(); HideAll(); Status("等待重新识别"); }
        }
        private void BeginHeroRefresh()
        {
            epoch++;CancelRefresh();
            // The user may just have traded champions. Do not carry the old
            // choice into the game if the retry fails or loading starts now.
            if(kind==1 && !manual)current=null;
            candidateHero=null;confirmed=0;hudConfirmed=false;
            dock.ResetInteraction();lastRendered=null;
            heroRemaining=HeroAttempts;
            feedback="正在识别英雄";
            nextScan=nextHud=clock.ElapsedMilliseconds+65;
            Status(feedback);
        }
        private void AcceptHeroSample(string id)
        {
            bool matched=ConfirmHero(id);
            if(heroRemaining==0){
                if(matched && feedback=="暂未确认英雄")CancelRefresh();
                return;
            }
            if(--heroRemaining>0 && !matched)return;
            heroRemaining=0;
            feedback=matched?"已确认 · "+data.Hero(current)["name"]:"暂未确认英雄";
            feedbackUntil=clock.ElapsedMilliseconds+2200;
        }
        private void BeginRefresh()
        {
            epoch++;
            // Keep scanning cards immediately. A previously accepted borrowed
            // portrait can be corrected without resetting the match.
            if(kind==2 && !manual && current!=Viego){
                viegoChecks=BodyChecks;
                candidateHero=null;confirmed=0;nextHud=0;
            }
            ClearOffer();
            dock.ResetInteraction();lastRendered=null;
            refreshRemaining=CardAttempts; feedback="正在识别卡牌"; feedbackUntil=0;
            nextScan=clock.ElapsedMilliseconds+65;
        }
        private void AcceptOffer(string[] cards)
        {
            Track(cards);
            int count=misses==0?visible.Count(id=>!String.IsNullOrEmpty(id)):0;
            if(kind==2)dock.ObserveOffer(clock.ElapsedMilliseconds,
                cardSurface && visible.Length>0 && refreshRemaining==0,count>=2);
            if(refreshRemaining==0)return;
            if(--refreshRemaining>0 && count<2)return;
            refreshRemaining=0;
            feedback=count>=2?"已识别 "+count+" 张":"未识别到卡牌";
            feedbackUntil=clock.ElapsedMilliseconds+1800;
        }
        private void ShowTile(int index,Bitmap tile,Point local)
        {
            if(index==labels.Count)labels.Add(new PassiveLabel());
            labels[index].Present(tile,new Point(bounds.Left+local.X,bounds.Top+local.Y));
        }
        internal static int Target(IntPtr window,out Rectangle area)
        {
            area=Rectangle.Empty;
            if(window==IntPtr.Zero || IsIconic(window))return 0;
            var cls=new StringBuilder(96);GetClassName(window,cls,cls.Capacity);
            int type=cls.ToString()=="RCLIENT"?1:cls.ToString()=="RiotWindowClass"?2:0;
            if(type==0)return 0;
            int pid;GetWindowThreadProcessId(window,out pid);
            using(var proc=Process.GetProcessById(pid)){
                string name=proc.ProcessName;
                if(type==1 && !string.Equals(name,"LeagueClientUx",StringComparison.OrdinalIgnoreCase))return 0;
                if(type==2 && !string.Equals(name,"League of Legends",StringComparison.OrdinalIgnoreCase))return 0;
            }
            NativeRect rc;
            var origin=Point.Empty;
            if(!GetClientRect(window,out rc)||!ClientToScreen(window,ref origin))return 0;
            if(rc.Right<720 || rc.Bottom<480 || rc.Right>10000 || rc.Bottom>6000)return 0;
            area=new Rectangle(origin,new Size(rc.Right,rc.Bottom));
            return type;
        }
        private void Tick(object sender,EventArgs args)
        {
            try { Inspect(); }
            catch(Exception ex) {
                epoch++;DismissPicker();HideAll();ClearLabels();Program.SmokeLog("Overlay: "+ex.GetType().Name);
                Status("窗口暂时不可用，等待重新识别");
            }
        }
        private void Inspect()
        {
            if(disposed)return;
            if(game!=IntPtr.Zero && !IsWindow(game)) EndGame();
            // Search is the only focusable overlay. Freeze the panel and screen
            // capture while the user types, including during IME composition.
            if(picker!=null){
                Rectangle ownerArea;
                if(picker.Visible && picker.ContainsFocus && Target(foreground,out ownerArea)==kind && ownerArea==bounds)return;
                DismissPicker();
            }
            if(!scanning && queuedData!=null)UpdateData(queuedData);
            if(!opt.enabled || (!opt.panel && !opt.cards && !opt.bench)){
                if(game==IntPtr.Zero)timer.Stop();
                return;
            }
            long now=clock.ElapsedMilliseconds;
            IntPtr handle=GetForegroundWindow();
            Rectangle area;
            int mode=Target(handle,out area);
            if(mode==1 && game!=IntPtr.Zero)mode=0;
            if (mode==0) {
                if(foreground!=IntPtr.Zero){
                    epoch++;foreground=IntPtr.Zero;ClearLabels();HideAll();
                }
                timer.Interval=480;
                return;
            }
            timer.Interval=mode==2?125:240;
            if(mode!=kind || foreground!=handle || bounds!=area){
                epoch++;HideAll();ClearLabels();nextScan=0;nextHud=0;
                foreground=handle;bounds=area;kind=mode;
                if(game!=IntPtr.Zero && mode==2 && game!=handle)EndGame();
                if(mode==2 && game==IntPtr.Zero)BeginGame(handle,now,SessionFor(handle));
            }
            Hover(now);
            if(feedbackUntil>0 && now>=feedbackUntil)CancelRefresh();
            PaintLabels();
            if(scanning)return;
            // The left panel covers the team's portraits. Resume reading as
            // soon as it collapses, including when the user requests a rescan.
            if(mode==1 && opt.dockLeft && dock.Expanded && heroRemaining==0){
                if(inLobby && now-lastLobbyHero<=5000)lastLobbyHero=now;
                nextScan=0;
                return;
            }
            if(now<nextScan)return;
            // The player may have traded champions in the final seconds of draft.
            bool retry=heroRemaining>0;
            bool hud=mode==2 && ShouldReadHud(now);
            if(mode==2 && !opt.cards && !hud)return;
            if(hud)nextHud=now+(current==null?900:3500);
            nextScan=now+(retry?300:mode==1?(seated!=null && seated.Cards?240:480):(refreshRemaining>0?180:visible.Length>0?240:480));
            Scan(handle,area,mode,hud,epoch,opt.cards && !retry);
        }
        private bool ShouldReadHud(long now)
        {
            return !manual && (heroRemaining>0 || ((!hudConfirmed || viegoChecks>0) && now>=nextHud));
        }
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        private static SessionHero SessionFor(IntPtr window)
        {
            try {
                int pid;
                if(GetWindowThreadProcessId(window,out pid)==0)return null;
                using(var process=Process.GetProcessById(pid))
                    return new SessionHero(Program.AppHome,window,pid,process.StartTime.ToUniversalTime().Ticks);
            } catch(Exception ex) {
                // A restricted or exiting process must not disable HUD detection.
                Program.SmokeLog("Game identity: "+ex.GetType().Name);
                return null;
            }
        }
        private void BeginGame(IntPtr handle,long now,SessionHero session)
        {
            dock.BeginGame(now);
            game=handle;sessionHero=session;hudConfirmed=false;
            bool cold=!manual && (!inLobby || now-lastLobby>300000);
            if(cold)current=null;
            inLobby=false;
            bool restored=false;
            if(sessionHero!=null){
                if(current!=null)SaveSession();
                else {
                    string hero=sessionHero.Read();
                    if(data.Hero(hero)!=null){current=hero;restored=true;}
                }
            }
            // A confirmed lobby choice or a same-game Viego cache is stronger
            // evidence than the portrait displayed during possession.
            candidateHero=null;confirmed=0;
            hudConfirmed=current==Viego;
            viegoChecks=cold && !hudConfirmed ? BodyChecks : 0;
            Status(current==null?"正在识别本局英雄":("已进入游戏 · "+data.Hero(current)["name"]),current,cold || restored);
        }
        private void SaveSession()
        {
            if(sessionHero!=null && current!=null)sessionHero.Save(current);
        }
        private void EndGame()
        {
            DismissPicker();
            if(manual)opt.heroRevision++;
            if(sessionHero!=null){sessionHero.Save(null);sessionHero=null;}
            epoch++;opt.candidates=new string[0];opt.stage=0;opt.manual=false;
            game=IntPtr.Zero;manual=false;current=null;inLobby=false;hudConfirmed=false;viegoChecks=0;
            ClearLabels();HideAll();Status("本局结束，等待下一局",null,true);
        }
        private void Hover(long now)
        {
            if(!opt.panel || refreshRemaining>0 || heroRemaining>0){dock.ResetInteraction();return;}
            // Do not wake a hidden dock from an adjacent monitor or window.
            var mouse=Cursor.Position;
            if(bounds.Contains(mouse))mouse.Offset(-bounds.X,-bounds.Y);
            else mouse=Point.Empty;
            string hero=PanelHero;
            int height=art.PanelHeight(hero,opt,kind==1);
            float s=LabelLayout.PanelScale(bounds.Size,height);
            var hotspot=LabelLayout.DockBounds(bounds.Size,s,opt.dockLeft);
            var wide=LabelLayout.PanelBounds(bounds.Size,s,hero==null,height,opt.dockLeft);
            if(ClickDock)wide.Offset(0,LabelLayout.DetailOffset(s));
            dock.Move(now,kind==1,ClickDock,mouse,hotspot,wide,s);
        }
        // Copy only explicitly selected visible rectangles. Drop partial captures if focus changes.
        internal static Bitmap Crop(IntPtr window,Rectangle area,Rectangle local,Rectangle[] drawn=null)
        {
            if(GetForegroundWindow()!=window || !new Rectangle(Point.Empty,area.Size).Contains(local))
                throw new OperationCanceledException();
            Point p=new Point(area.X+local.X,area.Y+local.Y);
            var b=new Bitmap(local.Width,local.Height,PixelFormat.Format32bppArgb);
            try {
                using(var g=Graphics.FromImage(b))g.CopyFromScreen(p,Point.Empty,b.Size,CopyPixelOperation.SourceCopy);
                if(GetForegroundWindow()!=window)throw new OperationCanceledException();
                ApplyCaptureMask(b,new Rectangle(p,b.Size),drawn);
                return b;
            } catch { b.Dispose();throw; }
        }
        private Rectangle[] VisibleOverlayBounds()
        {
            var drawn=new List<Rectangle>();
            foreach(var label in labels)if(label.Visible)drawn.Add(label.Bounds);
            if(rescanButton!=null && rescanButton.Visible)drawn.Add(rescanButton.Bounds);
            if(mainButton!=null && mainButton.Visible)drawn.Add(mainButton.Bounds);
            if(searchButton!=null && searchButton.Visible)drawn.Add(searchButton.Bounds);
            if(restoreButton!=null && restoreButton.Visible)drawn.Add(restoreButton.Bounds);
            if(dockButton!=null && dockButton.Visible)drawn.Add(dockButton.Bounds);
            return drawn.ToArray();
        }

        internal static void ApplyCaptureMask(Bitmap image,Rectangle crop,Rectangle[] drawn)
        {
            if(drawn==null || drawn.Length==0)return;
            using(var graphics=Graphics.FromImage(image)){
                foreach(Rectangle label in drawn){
                    Rectangle covered=Rectangle.Intersect(label,crop);
                    if(covered.Width<=0 || covered.Height<=0)continue;
                    covered.Offset(-crop.X,-crop.Y);
                    graphics.FillRectangle(Brushes.Black,covered);
                }
            }
        }

        private void WriteDiagnostic(string mode,Size size,long started,int matched,string route,int masked)
        {
            long now=clock.ElapsedMilliseconds;
            if(diagnosticPath==null || now<nextDiagnostic)return;
            nextDiagnostic=now+1000;
            try{
                var file=new FileInfo(diagnosticPath);
                string entry=String.Format(CultureInfo.InvariantCulture,
                    "{0:O} mode={1} size={2}x{3} time={4}ms matched={5} overlays={6} {7}{8}",
                    DateTime.UtcNow,mode,size.Width,size.Height,now-started,matched,masked,route,Environment.NewLine);
                if(file.Exists && file.Length>256*1024)File.WriteAllText(diagnosticPath,entry);
                else File.AppendAllText(diagnosticPath,entry);
            }catch(IOException){}
             catch(UnauthorizedAccessException){}
        }

        private LobbyResult ReadLobby(IntPtr window,Rectangle area,bool checkPlayer,bool forget,bool readTeam,Rectangle[] drawn)
        {
            if(lobby==null)lobby=new LobbyReader(Program.SiteDirectory);
            if(forget)lobby.ForgetPlayer(true);
            var rects=LobbyReader.Areas(area.Size);
            var crops=new Bitmap[rects.Length];
            try {
                crops[0]=Crop(window,area,rects[0],drawn);crops[2]=Crop(window,area,rects[2],drawn);
                int mask=lobby.Probe(crops[0],crops[2],area.Size);
                if(mask==0 && !checkPlayer)return new LobbyResult();
                if(checkPlayer || (mask&1)!=0 || readTeam)crops[1]=Crop(window,area,rects[1],drawn);
                if((mask&2)!=0 || (readTeam && (mask&1)!=0))crops[3]=Crop(window,area,rects[3],drawn);
                return lobby.Read(crops,area.Size,checkPlayer,readTeam);
            } finally {foreach(var image in crops)if(image!=null)image.Dispose();}
        }
        private async void Scan(IntPtr window,Rectangle area,int mode,bool hud,int token,bool cards)
        {
            scanning=true;
            bool refresh=refreshRemaining>0, firstRefresh=refreshRemaining==CardAttempts;
            bool alternateLayout=refresh && refreshRemaining<=CardAttempts/2;
            bool requested=heroRemaining>0, forget=heroRemaining==HeroAttempts;
            bool checkPlayer=requested || (!manual && inLobby && clock.ElapsedMilliseconds-lastLobby<5000);
            bool readTeam=opt.bench;
            string[] confirmedSlots=visible;
            // If an established offer is still on screen, the last attempt
            // must read the current image, not replay a failed OCR cache.
            bool retryVisible=mode==2 && misses==2 && confirmedSlots.Any(id=>!String.IsNullOrEmpty(id));
            Rectangle[] drawn=VisibleOverlayBounds();
            long started=clock.ElapsedMilliseconds;
            try {
                LobbyResult found=null;
                string[] offer=new string[0];
                if(hud){
                    string hudHero=await Task.Run(()=>{
                        if(lobby==null)lobby=new LobbyReader(Program.SiteDirectory);
                        using(var crop=Crop(window,area,LobbyReader.HudArea(area.Size),drawn))return lobby.ReadHud(crop,area.Size);
                    });
                    if(disposed || token!=epoch || !opt.enabled || manual || GetForegroundWindow()!=window)return;
                    // Commit the portrait before card OCR can stall or fail.
                    string previous=current;
                    bool first=candidateHero==null;
                    AcceptHeroSample(hudHero);
                    if(current!=previous){nextScan=0;PaintLabels();return;}
                    if(candidateHero!=null && (!hudConfirmed || (viegoChecks>0 && candidateHero==Viego))){
                        nextHud=clock.ElapsedMilliseconds+240;
                        if(first && current==null){nextScan=nextHud;return;}
                    }
                }
                await Task.Run(()=>{
                    if(mode==1){found=ReadLobby(window,area,checkPlayer,forget,readTeam,drawn);return;}
                    if(cards){
                        if(reader==null)reader=new CardReader(names,calibrationPath:
                            Path.Combine(Program.AppHome,"offer-layouts.txt"),liveVerification:true);
                        if(firstRefresh || retryVisible || readerEpoch!=token)reader.ForgetOffer();
                        readerEpoch=token;
                        Bitmap earlyIcons=null;
                        try {
                            using(var band=Crop(window,area,CardReader.Band(area.Size),drawn))
                                offer=reader.Read(band,area.Size,data.IconsCurrent,confirmedSlots,refresh,alternateLayout,()=>{
                                    // Check the artwork from the same offer as the titles.
                                    if(data.IconsCurrent)earlyIcons=Crop(window,area,CardReader.IconBand(area.Size),drawn);
                                });
                            if(CardReader.IsPentakill(offer))return;
                            if(data.IconsCurrent && reader.NeedsIconCheck){
                                try{
                                    if(earlyIcons==null)earlyIcons=Crop(window,area,CardReader.IconBand(area.Size),drawn);
                                    offer=reader.VerifyIcons(earlyIcons,area.Size,offer,Program.SiteDirectory);
                                } catch(OperationCanceledException){throw;}
                                  catch(Exception ex){Program.SmokeLog("Offer icons: "+ex.GetType().Name);}
                            }
                        } finally {
                            if(earlyIcons!=null)earlyIcons.Dispose();
                        }
                        if(offer.Length>0 && offer.All(String.IsNullOrEmpty))offer=new string[0];
                    }
                });
                Rectangle actual;
                if(disposed || token!=epoch || !opt.enabled || GetForegroundWindow()!=window ||
                   Target(window,out actual)!=mode || actual!=area)return;
                if(mode==1) {
                    if(found==null || !found.Active) {
                        seated=null;benchKey=null;AcceptHeroSample(null);
                        if(inLobby && clock.ElapsedMilliseconds-lastLobby>90000){inLobby=false;if(!manual)current=null;}
                        Status("等待进入选人界面");
                    } else {
                        if(!inLobby) {
                            inLobby=true;
                            if(!manual)current=null;
                            Status("已进入选人界面",null,!manual);
                        }
                        lastLobby=clock.ElapsedMilliseconds;
                        seated=found;
                        if(found.Cards)nextScan=Math.Min(nextScan,lastLobby+240);
                        benchKey=string.Join(",",found.Team)+"/"+string.Join(",",found.Bench)+"/"+string.Join(";",found.Slots.Select(r=>r.ToString()))
                            +"/"+string.Join(",",found.Choices)+"/"+string.Join(";",found.ChoiceSlots.Select(r=>r.ToString()));
                        AcceptHeroSample(found.Hero);
                        string hero=PanelHero;
                        string counts=readTeam ? "队伍 "+found.Team.Count(id=>data.Hero(id)!=null)+"/5 · "+
                            (found.Cards?"选人卡 "+found.Choices.Count(id=>data.Hero(id)!=null)+" 位 · ":"")+
                            "备战席 "+found.Bench.Count(id=>data.Hero(id)!=null)+" 位" : "选人中";
                        Status(counts+(hero!=null?" · "+data.Hero(hero)["name"]:" · 等待确认英雄"));
                    }
                } else {
                    if(cards && opt.cards){
                        freshOfferSlots=reader.FreshSlots;
                        cardSurface=reader.OfferPresent;
                        if(reader.OfferAnchors!=null && reader.OfferAnchors.Length==offer.Length)
                            displayAnchors=reader.OfferAnchors;
                        try{AcceptOffer(offer);}
                        finally{freshOfferSlots=-1;cardSurface=false;}
                    }
                    if(current==null)Status("等待识别英雄，或在主窗口手动切换");
                    else if(reader!=null && !string.IsNullOrEmpty(reader.Status) && reader.Status.Contains("安装"))Status(reader.Status);
                    else Status(data.Hero(current)["name"]+" · "+(groupPending?"正在核对换牌":CardReader.IsPentakill(visible)?"五杀乐队技能强化":
                        visible.Any(id=>!string.IsNullOrEmpty(id))?"正在标注选牌":"对局中"));
                }
                PaintLabels();
                if(diagnosticPath!=null){
                    int matched=mode==1 && found!=null
                        ? found.Bench.Length+found.Choices.Length+found.Team.Count(id=>id!=null)
                        : offer.Count(id=>!String.IsNullOrEmpty(id));
                    string route=mode==1 ? (found!=null && found.Active?"selection":"no selection")
                        : (cards && reader!=null ? reader.Diagnostic+"; shown="+visible.Count(id=>!String.IsNullOrEmpty(id))+
                            "; hero="+(current!=null)+"; stats-missing="+MissingCardStats() : "HUD only");
                    WriteDiagnostic(mode==1?"lobby":"offer",area.Size,started,matched,route,drawn.Length);
                }
            }
            catch(Exception ex){
                if(disposed || token!=epoch)return;
                WriteDiagnostic("capture",area.Size,started,0,ex.GetType().Name,drawn.Length);
                if(mode==2 && game==window && ex is OperationCanceledException){
                    foreground=IntPtr.Zero;
                }
                ClearLabels();HideAll();nextScan=clock.ElapsedMilliseconds+1800;
                if(!(ex is OperationCanceledException))Status("未读到有效画面，请使用无边框或窗口模式");
                Program.SmokeLog("Reader: "+ex.GetType().Name);
            }
            finally {scanning=false;}
        }
        private bool ConfirmHero(string hero)
        {
            if(manual)return false;
            if(kind==2){
                // Never publish or persist a borrowed portrait. Lobby swaps and
                // explicit manual selections still go through their usual paths.
                if(current==Viego){
                    hudConfirmed=true;viegoChecks=0;candidateHero=null;confirmed=0;
                    return hero==Viego;
                }
                if(hudConfirmed){
                    // Once confirmed, extra observations may recover Viego only.
                    // A single frame of his portrait never changes the player.
                    if(viegoChecks==0 || hero!=Viego){
                        if(viegoChecks>0)viegoChecks--;
                        candidateHero=null;confirmed=0;
                        return false;
                    }
                }
            }
            if(data.Hero(hero)==null){confirmed=0;candidateHero=null;return false;}
            if(candidateHero!=hero){candidateHero=hero;confirmed=1;return false;}
            if(++confirmed<2)return false;
            if(kind==2){
                hudConfirmed=true;
                if(hero==Viego)viegoChecks=0;
                else if(current!=hero)viegoChecks=BodyChecks;
            }
            else lastLobbyHero=clock.ElapsedMilliseconds;
            if(current==hero)return true;
            current=hero;lastRendered=null;
            if(kind==2)SaveSession();
            Status("已识别 "+data.Hero(hero)["name"],hero);
            return true;
        }
        private int MissingCardStats()
        {
            if(current==null)return 0;
            int missing=0;
            foreach(string id in visible){
                bool fallback;
                if(!String.IsNullOrEmpty(id) && !CardReader.IsPentakillId(id) &&
                   data.Card(current,id,opt.stage,out fallback)==null)missing++;
            }
            return missing;
        }

        private bool NewlyChanged(string[] cards,string[] reference,int slot)
        {
            string id=cards[slot];
            if(String.IsNullOrEmpty(id) || (freshOfferSlots&(1<<slot))==0)return false;
            // Confirming the previous reroll and changing a different column
            // in this frame is still a sequence of individual rerolls.
            if(prior.Length==cards.Length && prior[slot]==id)return false;
            string old=visible.Length==cards.Length && !String.IsNullOrEmpty(visible[slot])
                ? visible[slot] : reference[slot];
            return !String.IsNullOrEmpty(old) && old!=id;
        }

        private void Track(string[] cards)
        {
            int count=cards==null?0:cards.Count(id=>!String.IsNullOrEmpty(id));
            if(count==1){
                int slot=Array.FindIndex(cards,id=>!String.IsNullOrEmpty(id));
                if(visible.Length!=cards.Length || visible[slot]!=cards[slot])count=0;
            }
            if(count==0 || cards.Length<3 || cards.Length>4){
                prior=new string[0];
                int limit=visible.Any(id=>!String.IsNullOrEmpty(id))?3:2;
                if(!cardSurface || ++misses>=limit){
                    ClearOffer();
                    misses=1;
                }
                else nextScan=0;
                return;
            }

            long now=clock.ElapsedMilliseconds;
            string[] reference=lastCompleteOffer.Length>=3 ? lastCompleteOffer : visible;
            if(!groupPending && reference.Length>=3 && (reference.Length!=cards.Length ||
               Enumerable.Range(0,cards.Length).Count(i=>NewlyChanged(cards,reference,i))>=2)){
                groupPending=true;
                groupDeadline=now+850;
                lastCompleteOffer=new string[0];
                if(visible.Length!=cards.Length)visible=new string[cards.Length];
                if(prior.Length!=cards.Length)prior=new string[0];
            }
            misses=0;
            var next=new string[cards.Length];
            bool waitingForConfirmation=false;
            for(int i=0;i<cards.Length;i++){
                if(string.IsNullOrEmpty(cards[i]))continue;
                bool fresh=(freshOfferSlots&(1<<i))!=0;
                if((fresh && prior.Length==cards.Length && prior[i]==cards[i]) ||
                   (visible.Length==cards.Length && visible[i]==cards[i])) next[i]=cards[i];
                else waitingForConfirmation=true;
            }
            if(groupPending && (next.All(id=>!String.IsNullOrEmpty(id)) || now>=groupDeadline))groupPending=false;
            if(waitingForConfirmation || groupPending)nextScan=0;
            prior=(string[])cards.Clone();
            visible=next;
            if(!groupPending && next.All(id=>!String.IsNullOrEmpty(id)))lastCompleteOffer=next;
        }

        private void PaintLabels()
        {
            string hero=PanelHero;
            bool waiting=hero==null;
            bool expanded=dock.Expanded;
            bool showDock=dock.Visible(clock.ElapsedMilliseconds,kind==1,opt,feedback!=null);
            string offerKey=groupPending ? "changing" : string.Join(",",visible);
            string positionKey=displayAnchors==null ? "" : string.Join(",",displayAnchors.Select(point=>point.X));
            string key=kind+"|"+hero+"|"+expanded+"|"+showDock+"|"+benchKey+"|"+feedback+"|"+offerKey+"|"+positionKey;
            if(lastRendered==key)return;
            int n=0;
            float s=LabelLayout.Scale(bounds.Size);
            if(kind==1 && opt.bench && seated!=null){
                for(int row=0;row<seated.Team.Length;row++){
                    string id=seated.Team[row];
                    if(data.Hero(id)==null)continue;
                    var face=LobbyReader.TeamSlot(bounds.Size,row);
                    using(var badge=art.TeamBadge(id,bounds.Size))
                        ShowTile(n++,badge,LabelLayout.AtSlot(face,bounds.Size,badge.Size,false));
                }
                for(int i=0;i<Math.Min(seated.Slots.Length,seated.Bench.Length);i++){
                    string id=seated.Bench[i];if(data.Hero(id)==null)continue;
                    var slot=seated.Slots[i];
                    using(var badge=art.Bench(id,false,Math.Min(2f,bounds.Width/1920f)))
                        ShowTile(n++,badge,LabelLayout.AtSlot(slot,bounds.Size,badge.Size,false));
                }
                for(int i=0;i<seated.Choices.Length;i++){
                    string id=seated.Choices[i];if(data.Hero(id)==null)continue;
                    using(var badge=art.Bench(id,true,s))
                        ShowTile(n++,badge,LabelLayout.AtSlot(seated.ChoiceSlots[i],bounds.Size,badge.Size,true));
                }
            }
            if(kind==2 && opt.cards && !groupPending && visible.Length>=3 && visible.Any(id=>!String.IsNullOrEmpty(id))){
                var points=displayAnchors!=null && displayAnchors.Length==visible.Length
                    ? displayAnchors : CardReader.Anchors(bounds.Size,visible.Length);
                using(var header=art.OfferHeader(current,manual,s))
                    ShowTile(n++,header,LabelLayout.AtOfferHeader(points,bounds.Size,header.Size));
                if(current!=null){
                    var best=data.BestCards(current,visible,opt.stage);
                    for(int i=0;i<visible.Length;i++){
                        if(string.IsNullOrEmpty(visible[i]))continue;
                        using(var badge=CardReader.IsPentakillId(visible[i]) ?
                            art.PentakillBadge(current,visible[i],s,best[i]) : art.Badge(current,visible[i],opt,s,best[i]))
                            ShowTile(n++,badge,LabelLayout.AtCard(points[i],bounds.Size,badge.Size));
                        if(visible[i]==OverlayData.Destiny)
                            using(var hint=art.DestinyHint(current,LabelLayout.HintScale(bounds.Size)))
                                ShowTile(n++,hint,LabelLayout.AtDestiny(points[i],bounds.Size,hint.Size));
                    }
                }
            }
            s=LabelLayout.PanelScale(bounds.Size,art.PanelHeight(hero,opt,kind==1));
            int offset=ClickDock?LabelLayout.DetailOffset(s):0;
            if(showDock && ClickDock){
                if(dockButton==null){
                    dockButton=new OverlayButton();
                    dockButton.MouseClick+=RequestDock;
                    dockButton.MouseDoubleClick+=RequestDock;
                }
                dockButton.AccessibleName=expanded?"收起出装小窗":"展开出装小窗";
                var icon=LabelLayout.DockBounds(bounds.Size,s,opt.dockLeft);
                var at=icon.Location;
                at.Offset(bounds.Location);
                using(var tile=art.Dock(s,opt.dockLeft))dockButton.Present(tile,at);
                // Keep the wider feedback text click-through.
                if(!expanded && feedback!=null)
                    using(var message=OverlayArt.DockMessage(s,opt.dockLeft,feedback))
                        ShowTile(n++,message,new Point(opt.dockLeft?icon.Right:icon.Left-message.Width,icon.Top));
            }else if(dockButton!=null && dockButton.Visible)dockButton.Hide();
            if(showDock && (expanded || !ClickDock)) {
                using(var panel=expanded?art.Panel(hero,opt,s,kind==1,feedback):art.Dock(s,opt.dockLeft,feedback)){
                    Point at=LabelLayout.PanelAt(bounds.Size,s,panel.Width,opt.dockLeft);
                    at.Offset(0,offset);
                    ShowTile(n++,panel,at);
                }
            }
            var action=LabelLayout.ActionFor(kind==1,waiting,opt);
            if(opt.panel && expanded){
                if(searchButton==null){
                    searchButton=new OverlayButton{AccessibleName="搜索并锁定本局英雄"};
                    searchButton.MouseClick+=RequestSearch;
                }
                searchScale=s;
                Point field=LabelLayout.SearchAt(bounds.Size,s,waiting,opt.dockLeft).Location;
                field.Offset(bounds.Left,bounds.Top+offset);
                using(var tile=OverlayArt.SearchTile(s,waiting))searchButton.Present(tile,field);
            } else if(searchButton!=null && searchButton.Visible)searchButton.Hide();
            if(opt.panel && expanded && manual){
                if(restoreButton==null){
                    restoreButton=new OverlayButton{AccessibleName="恢复自动识别本局英雄"};
                    restoreButton.MouseClick+=RequestRestore;
                }
                Point restore=LabelLayout.RestoreAt(bounds.Size,s,waiting,opt.dockLeft).Location;
                restore.Offset(bounds.Left,bounds.Top+offset);
                using(var tile=OverlayArt.RestoreTile(s))restoreButton.Present(tile,restore);
            } else if(restoreButton!=null && restoreButton.Visible)restoreButton.Hide();
            if(opt.panel && expanded && action!=RescanAction.None){
                if(rescanButton==null){
                    rescanButton=new OverlayButton();
                    rescanButton.MouseClick+=RequestRescan;
                }
                buttonAction=action;
                rescanButton.AccessibleName=action==RescanAction.Hero?"重新识别本局英雄":OverlayArt.CardRescanLabel;
                Point location=LabelLayout.RescanAt(bounds.Size,s,waiting,kind==1,opt.dockLeft).Location;
                location.Offset(bounds.Left,bounds.Top+offset);
                using(var button=OverlayArt.RescanTile(s,action))rescanButton.Present(button,location);
            } else {
                buttonAction=RescanAction.None;
                if(rescanButton!=null && rescanButton.Visible)rescanButton.Hide();
            }
            if(opt.panel && expanded && kind==2){
                if(mainButton==null){
                    mainButton=new OverlayButton{AccessibleName="打开潮汐海斗主界面"};
                    mainButton.MouseClick+=RequestMain;
                }
                Point location=LabelLayout.MainAt(bounds.Size,s,waiting,opt.dockLeft).Location;
                location.Offset(bounds.Left,bounds.Top+offset);
                using(var button=OverlayArt.MainTile(s))mainButton.Present(button,location);
            } else if(mainButton!=null && mainButton.Visible)mainButton.Hide();
            HideUnused(n);lastRendered=key;
        }
    }
}
