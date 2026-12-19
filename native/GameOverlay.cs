using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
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
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd,StringBuilder text,int length);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd,out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd,ref Point point);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
        private readonly Timer timer=new Timer{Interval=140};
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private readonly List<PassiveLabel> labels=new List<PassiveLabel>();
        private OverlayButton rescanButton, mainButton;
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
        private HeldIconReader heldReader;
        private HeldTooltipReader tooltipReader;
        private readonly HeldTooltipGate tooltipGate=new HeldTooltipGate();
        private readonly HeldTracker heldTracker=new HeldTracker();
        private readonly OfferPress offerPress=new OfferPress();
        private readonly Timer pressTimer=new Timer{Interval=16};
        private readonly RecoveryHistory recovery=new RecoveryHistory();
        private string[] baselineIds;
        private byte[] baselinePixels;
        private string[] slotSample;
        private long nextSlots, slotDeadline;
        internal event Action OpenMain;
        internal event Action<string,string[],int> HeldConfirmed;
        internal event Action<string,string[],int> LastOffer;
        private OverlayOptions opt=new OverlayOptions();
        private bool disposed, scanning, expanded, manual, inLobby, hudConfirmed, lastSession;
        private IntPtr foreground, game;
        private SessionHero sessionHero;
        private string[] restoringHeld;
        // Automatically confirmed IDs can precede the WebView acknowledgement
        // by one or more renders. Don't treat those snapshots as user removals.
        private readonly HashSet<string> unacknowledged=new HashSet<string>();
        private int restoreGame, restoreRevision;
        private bool restoreSent;
        private string current, lastStatus, candidateHero;
        private int epoch, misses, confirmed;
        private string[] visible=new string[0], prior=new string[0];
        private long nextScan, nextHud, lastLobby, exitAt;
        private Rectangle bounds;
        private string benchKey, lastRendered;
        private LobbyResult seated;
        private int kind;
        internal bool InSession { get { return inLobby || game!=IntPtr.Zero; } }
        // A dock is available even when the lobby probe found no portraits.
        // Keep the last champion for the loading-screen handoff, but don't show
        // their build indefinitely if the selection screen disappears.
        private string PanelHero {
            get { return kind==1 && !manual && (!inLobby || clock.ElapsedMilliseconds-lastLobbyHero>5000)?null:current; }
        }

        internal GameOverlay(OverlayData stats,Action<string,string,bool> post)
        {
            data=stats; notify=post; art=new OverlayArt(stats);
            names=data.Augments.Keys.ToDictionary(id=>id,id=>data.Aug(id));
            timer.Tick+=Tick;
            pressTimer.Tick+=SampleCardPress;
        }
        // A statistics refresh must not lose the game handle, manual corrections
        // or the end-of-game notification. Swap readers between capture jobs.
        internal void UpdateData(OverlayData value)
        {
            if(data==value){queuedData=null;return;}
            epoch++;
            if(scanning){queuedData=value;return;}
            var nextArt=new OverlayArt(value);
            if(data.Patch!=value.Patch)recovery.DiscardOffers();
            HideAll();ClearLabels();
            art.Dispose();art=nextArt;data=value;queuedData=null;
            names=data.Augments.Keys.ToDictionary(id=>id,id=>data.Aug(id));
            reader=null;tooltipReader=null;nextScan=nextHud=0;
            if(current!=null && data.Hero(current)==null){
                current=null;hudConfirmed=false;
                restoringHeld=null;
                if(sessionHero!=null)sessionHero.Save(null);
            }
        }
        internal void Configure(OverlayOptions value)
        {
            if(game!=IntPtr.Zero && (value.gameRevision<opt.gameRevision || value.sessionRevision<opt.sessionRevision ||
               (restoringHeld!=null && value.gameRevision<restoreGame)))return;
            bool resend=false;
            if(game==IntPtr.Zero || value.gameRevision!=opt.gameRevision)unacknowledged.Clear();
            else if(unacknowledged.Count>0){
                var incoming=value.held??new string[0];
                unacknowledged.ExceptWith(incoming);
                if(unacknowledged.Count>0){
                    // A second confirmation can race the first acknowledgement.
                    // Rebase only IDs that have never appeared on the page.
                    var retained=opt.held.Where(id=>incoming.Contains(id) || unacknowledged.Contains(id));
                    var merged=retained.Concat(incoming).Distinct().ToArray();
                    value.held=merged.Length<=6 ? merged : incoming;
                    unacknowledged.IntersectWith(value.held);
                    resend=unacknowledged.Count>0 && (value.sessionRevision!=opt.sessionRevision ||
                        (value.enabled && !opt.enabled) || (value.cards && !opt.cards));
                }
            }
            if(opt.gameRevision!=value.gameRevision){
                // A manual reset must also suppress picks still visible on the HUD.
                // The first WebView acknowledgement instead inherits same-game removals.
                string[] blocked=null;
                if(game!=IntPtr.Zero){
                    blocked=restoringHeld!=null && value.gameRevision==restoreGame
                        ? sessionHero.Removed
                        : data.Augments.Keys.Where(recovery.Blocked).Concat(opt.held??new string[0])
                            .Concat(restoringHeld??new string[0]).ToArray();
                }
                recovery.Reset();epoch++;
                if(blocked!=null)recovery.Sync(blocked,value.held);
                // The web UI acknowledges lobby entry by resetting the match.
                // Do not lose the first player sample or a pending user retry.
                if(kind!=1)ClearLabels();
                else {ClearHeldCheck();visible=prior=new string[0];misses=0;}
            } else {
                recovery.Sync(opt.held,value.held);
                if(opt.hero!=value.hero || !value.enabled || !value.cards) recovery.DiscardOffers();
            }
            if(opt.sessionRevision!=value.sessionRevision || opt.hero!=value.hero ||
               !(opt.held??new string[0]).SequenceEqual(value.held??new string[0])){
                ClearHeldCheck();epoch++;
            }
            if(opt.cards!=value.cards){
                epoch++; visible=prior=new string[0]; misses=0; nextScan=0;
                ClearHeldCheck();
                if(heroRemaining==0)CancelRefresh();
            }
            if(opt.panel && !value.panel){CancelRefresh();expanded=false;HideButtons();}
            if(opt.dockLeft!=value.dockLeft){expanded=false;exitAt=0;HideButtons();}
            opt=value;
            bool pin=value.manual && data.Hero(value.hero)!=null;
            if(pin!=manual || (pin && current!=value.hero)){
                epoch++; manual=pin; current=pin?value.hero:null;
                if(!pin && sessionHero!=null)sessionHero.Save(null);
                ClearHeldCheck();
                CancelRefresh();
                candidateHero=null; confirmed=0; hudConfirmed=false; viegoChecks=0; nextHud=nextScan=0;
                Status(pin?"本局已锁定 "+data.Hero(current)["name"]:"等待自动识别英雄");
            }
            SyncSession();
            if(resend && opt.enabled && opt.cards && current!=null && current==opt.hero && HeldConfirmed!=null)
                HeldConfirmed(current,opt.held,opt.sessionRevision);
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
            ClearHeldCheck();
            timer.Stop();timer.Dispose();
            pressTimer.Dispose();
            if(rescanButton!=null)rescanButton.Dispose();
            if(mainButton!=null)mainButton.Dispose();
            foreach(var label in labels) label.Dispose();
            labels.Clear();art.Dispose();
        }
        private void Status(string text,string hero=null,bool reset=false)
        {
            if (disposed || (lastStatus==text && lastSession==InSession && !reset && hero==null)) return;
            lastStatus=text;lastSession=InSession;notify(text,hero,reset);
        }
        private void ClearHeldCheck()
        {
            pressTimer.Stop();offerPress.Clear();
            tooltipGate.Reset();
            heldTracker.Clear();
            baselineIds=null;baselinePixels=null;
            slotSample=null;nextSlots=0;
        }
        private void SampleCardPress(object sender,EventArgs args)
        {
            // Poll only the primary button while the known game owns focus
            // and a complete choice is visible. No input hook or event log.
            if(disposed || !opt.enabled || !opt.cards || game==IntPtr.Zero ||
               foreground!=game || GetForegroundWindow()!=game){
                pressTimer.Stop();offerPress.Clear();return;
            }
            bool down=(GetAsyncKeyState(SystemInformation.MouseButtonsSwapped ? 2 : 1)&0x8000)!=0;
            Point p=down ? Cursor.Position : Point.Empty;
            offerPress.Sample(down,p.X-bounds.X,p.Y-bounds.Y,bounds.Width,bounds.Height,clock.ElapsedMilliseconds);
        }
        private void ClearLabels()
        {
            CancelRefresh();
            recovery.Cancel();
            ClearHeldCheck();
            visible=prior=new string[0];misses=0;seated=null;benchKey=null;lastRendered=null;
            candidateHero=null;confirmed=0;expanded=false;exitAt=0;
        }
        private void HideAll(int from=0)
        {
            for(int i=from;i<labels.Count;i++) if(labels[i].Visible) labels[i].Hide();
            if(from==0){lastRendered=null;HideButtons();}
        }
        private void HideButtons()
        {
            buttonAction=RescanAction.None;
            if(rescanButton!=null && rescanButton.Visible)rescanButton.Hide();
            if(mainButton!=null && mainButton.Visible)mainButton.Hide();
        }
        private void CancelRefresh()
        {
            heroRemaining=refreshRemaining=0; feedbackUntil=0; feedback=null;
        }
        private bool PanelClick(MouseEventArgs args)
        {
            return args.Button==MouseButtons.Left && !disposed && opt.enabled && opt.panel && expanded &&
                foreground!=IntPtr.Zero && GetForegroundWindow()==foreground &&
                (kind==1 || (kind==2 && foreground==game));
        }
        private void RequestMain(object sender,MouseEventArgs args)
        {
            if(kind!=2 || !PanelClick(args) || OpenMain==null)return;
            expanded=false;exitAt=0;
            HideAll();
            OpenMain();
        }
        private void RequestRescan(object sender,MouseEventArgs args)
        {
            if(!PanelClick(args))return;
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
            expanded=false;exitAt=0;lastRendered=null;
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
            // portrait can be corrected without resetting the match or picks.
            if(kind==2 && !manual && current!=Viego){
                viegoChecks=BodyChecks;
                candidateHero=null;confirmed=0;nextHud=0;
            }
            ClearHeldCheck();
            recovery.Suspend(opt.held);
            recovery.Trigger(clock.ElapsedMilliseconds,true);
            prior=visible=new string[0]; misses=0;
            expanded=false; exitAt=0; lastRendered=null;
            refreshRemaining=CardAttempts; feedback="正在识别卡牌"; feedbackUntil=0;
            nextScan=clock.ElapsedMilliseconds+65;
        }
        private void AcceptOffer(string[] cards)
        {
            // A map skill has an independent pool and no ordinary augment ID.
            // Preserve unresolved ordinary rounds but never compare the map
            // icon against an earlier round's before-image.
            if(CardReader.IsPentakill(cards) && !CardReader.IsPentakill(prior)){
                recovery.Suspend(opt.held);
                ClearHeldCheck();
            }
            Track(cards);
            if(refreshRemaining==0)return;
            int count=misses==0?visible.Count(id=>!String.IsNullOrEmpty(id)):0;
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
                epoch++;HideAll();ClearLabels();Program.SmokeLog("Overlay: "+ex.GetType().Name);
                Status("窗口暂时不可用，等待重新识别");
            }
        }
        private void Inspect()
        {
            if(disposed)return;
            if(!scanning && queuedData!=null)UpdateData(queuedData);
            if(game!=IntPtr.Zero && !IsWindow(game)) EndGame();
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
                    if(kind==2)recovery.Suspend(opt.held);
                    epoch++;foreground=IntPtr.Zero;ClearLabels();HideAll();
                }
                timer.Interval=480;
                return;
            }
            timer.Interval=mode==2?125:240;
            if(mode!=kind || foreground!=handle || bounds!=area){
                if(kind==2 && game==handle)recovery.Suspend(opt.held);
                epoch++;HideAll();ClearLabels();nextScan=0;nextHud=0;
                foreground=handle;bounds=area;kind=mode;
                if(mode==2 && game==handle)recovery.Trigger(now,true);
                if(game!=IntPtr.Zero && mode==2 && game!=handle)EndGame();
                if(mode==2 && game==IntPtr.Zero)BeginGame(handle,now,SessionFor(handle));
            }
            Hover(now);
            if(feedbackUntil>0 && now>=feedbackUntil)CancelRefresh();
            PaintLabels();
            if(scanning)return;
            // The left panel covers the team's portraits. Resume reading as
            // soon as it collapses, including when the user requests a rescan.
            if(mode==1 && opt.dockLeft && expanded && heroRemaining==0){
                if(inLobby && now-lastLobbyHero<=5000)lastLobbyHero=now;
                nextScan=0;
                return;
            }
            // The ordinary 480 ms cadence can miss an entire slot hover. Only
            // accelerate the bounded title checks, not a parked mouse or OCR.
            if(now<nextScan){
                if(mode!=2 || !opt.cards || !data.IconsCurrent || current==null || current!=opt.hero ||
                   restoringHeld!=null || refreshRemaining!=0 || heroRemaining!=0 || expanded ||
                   misses<2 || recovery.OfferOpen || (opt.held!=null && opt.held.Length>=6))return;
                var pointer=Cursor.Position;
                pointer.Offset(-area.Left,-area.Top);
                if(!tooltipGate.NeedsSampleSoon(area.Size,pointer))return;
            }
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
            game=handle;sessionHero=session;hudConfirmed=false;
            bool cold=!manual && (!inLobby || now-lastLobby>300000);
            if(cold)current=null;
            inLobby=false;
            if(sessionHero!=null){
                if(current!=null)SaveSession();
                else {
                    string restored=sessionHero.Read();
                    if(data.Hero(restored)!=null){
                        current=restored;
                        restoringHeld=sessionHero.Held.Where(data.Augments.ContainsKey).ToArray();
                        restoreGame=opt.gameRevision+1;
                        restoreRevision=opt.sessionRevision+1;
                        restoreSent=false;
                    }
                }
            }
            // A confirmed lobby choice or a same-game Viego cache is stronger
            // evidence than the portrait displayed during possession.
            candidateHero=null;confirmed=0;
            hudConfirmed=current==Viego;
            viegoChecks=cold && !hudConfirmed ? BodyChecks : 0;
            // A cold start clears unrelated browsing data. Even when the hero
            // already matches, resetSession increments both revisions exactly once.
            Status(current==null?"正在识别本局英雄":("已进入游戏 · "+data.Hero(current)["name"]),current,cold || restoringHeld!=null);
        }
        private void SaveSession()
        {
            if(sessionHero==null || current==null || restoringHeld!=null)return;
            var ids=(opt.held??new string[0]).Where(data.Augments.ContainsKey).Distinct().Take(6).ToArray();
            sessionHero.Save(current,ids,data.Augments.Keys.Where(recovery.Blocked).ToArray());
        }
        private void SyncSession()
        {
            if(sessionHero==null)return;
            if(restoringHeld!=null){
                // A corrected portrait can advance the revision before the first
                // echo for that hero. After sending, respect edits and resets.
                if(!manual && opt.gameRevision==restoreGame && opt.sessionRevision>=restoreRevision &&
                   (!restoreSent || opt.sessionRevision==restoreRevision) &&
                   (opt.held==null || opt.held.Length==0) && restoringHeld.Length!=0){
                    if(!restoreSent && current==opt.hero && opt.enabled && opt.cards && HeldConfirmed!=null){
                        restoreRevision=opt.sessionRevision;
                        restoreSent=true;
                        HeldConfirmed(current,restoringHeld,opt.sessionRevision);
                    }
                    return;
                }
                restoringHeld=null;
            }
            if(current==opt.hero)SaveSession();
        }
        private void EndGame()
        {
            unacknowledged.Clear();
            restoringHeld=null;
            if(sessionHero!=null){sessionHero.Save(null);sessionHero=null;}
            recovery.Reset();
            epoch++;opt.held=new string[0];opt.candidates=new string[0];opt.stage=0;opt.manual=false;
            game=IntPtr.Zero;manual=false;current=null;inLobby=false;hudConfirmed=false;viegoChecks=0;
            ClearLabels();HideAll();Status("本局结束，等待下一局",null,true);
        }
        private void Hover(long now)
        {
            if(!opt.panel || refreshRemaining>0 || heroRemaining>0){expanded=false;return;}
            var mouse=Cursor.Position;mouse.Offset(-bounds.X,-bounds.Y);
            string hero=PanelHero;
            int height=art.PanelHeight(hero,opt,kind==1);
            float s=LabelLayout.PanelScale(bounds.Size,height);
            var hotspot=new Rectangle(LabelLayout.Corner(bounds.Size,s,opt.dockLeft),new Size((int)Math.Ceiling(s*50),(int)Math.Ceiling(s*50)));
            var wide=LabelLayout.PanelBounds(bounds.Size,s,hero==null,height,opt.dockLeft);
            if(hotspot.Contains(mouse) || (expanded && wide.Contains(mouse))){
                if(!expanded && kind==2 && opt.cards && current!=null)recovery.Trigger(now,false);
                expanded=true;exitAt=now+1000;
            }
            else if(now>exitAt)expanded=false;
        }
        // Copy only explicitly selected visible rectangles. Drop partial captures if focus changes.
        internal static Bitmap Crop(IntPtr window,Rectangle area,Rectangle local)
        {
            if(GetForegroundWindow()!=window || !new Rectangle(Point.Empty,area.Size).Contains(local))
                throw new OperationCanceledException();
            Point p=new Point(area.X+local.X,area.Y+local.Y);
            var b=new Bitmap(local.Width,local.Height,PixelFormat.Format32bppArgb);
            try {
                using(var g=Graphics.FromImage(b))g.CopyFromScreen(p,Point.Empty,b.Size,CopyPixelOperation.SourceCopy);
                if(GetForegroundWindow()!=window)throw new OperationCanceledException();
                return b;
            } catch { b.Dispose();throw; }
        }
        private LobbyResult ReadLobby(IntPtr window,Rectangle area,bool checkPlayer,bool forget,bool readTeam)
        {
            if(lobby==null)lobby=new LobbyReader(Program.SiteDirectory);
            if(forget)lobby.ForgetPlayer(true);
            var rects=LobbyReader.Areas(area.Size);
            var crops=new Bitmap[rects.Length];
            try {
                crops[0]=Crop(window,area,rects[0]);crops[2]=Crop(window,area,rects[2]);
                int mask=lobby.Probe(crops[0],crops[2],area.Size);
                if(mask==0 && !checkPlayer)return new LobbyResult();
                if(checkPlayer || (mask&1)!=0 || readTeam)crops[1]=Crop(window,area,rects[1]);
                if((mask&2)!=0 || (readTeam && (mask&1)!=0))crops[3]=Crop(window,area,rects[3]);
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
            string[] held=opt.held??new string[0];
            bool verify=mode==2 && cards && data.IconsCurrent && current!=null && restoringHeld==null && held.Length<6;
            string[] toCheck=verify && !refresh?heldTracker.Due(clock.ElapsedMilliseconds):new string[0];
            string pressed=offerPress.For(toCheck,clock.ElapsedMilliseconds);
            var pending=verify && !heldTracker.Pending ? recovery.Due(clock.ElapsedMilliseconds) : new string[0][];
            int generation=recovery.Generation;
            var recovered=new string[pending.Length];
            Point cursor=Cursor.Position;cursor.Offset(-area.Left,-area.Top);
            bool checkTip=tooltipGate.Due(clock.ElapsedMilliseconds,area.Size,cursor,
                verify && !refresh && !expanded && misses>=2 && !recovery.OfferOpen && current==opt.hero);
            bool checkSlots=verify && !refresh && !checkTip && current==opt.hero && misses>=2 &&
                !heldTracker.Pending && !recovery.OfferOpen && pending.Length==0 && clock.ElapsedMilliseconds>=nextSlots;
            string[] slots=null;
            // Snapshot the immutable references for this job. The UI thread discards
            // results from an old game, manual correction, focus change or rescan.
            string[] beforeIds=baselineIds;
            byte[] before=baselinePixels;
            string[] confirmedSlots=visible;
            try {
                LobbyResult found=null;
                string match=null;
                string tipMatch=null;
                string[] offer=new string[0];
                if(hud){
                    string hudHero=await Task.Run(()=>{
                        if(lobby==null)lobby=new LobbyReader(Program.SiteDirectory);
                        using(var crop=Crop(window,area,LobbyReader.HudArea(area.Size)))return lobby.ReadHud(crop,area.Size);
                    });
                    if(disposed || token!=epoch || !opt.enabled || manual || GetForegroundWindow()!=window)return;
                    // Commit the portrait before card OCR can stall or fail. A new
                    // hero invalidates the held-card snapshot captured for this job.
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
                    if(mode==1){found=ReadLobby(window,area,checkPlayer,forget,readTeam);return;}
                    if(cards){
                        if(reader==null)reader=new CardReader(names);
                        if(firstRefresh || readerEpoch!=token)reader.ForgetOffer();
                        readerEpoch=token;
                        Bitmap earlyHud=null,earlyIcons=null;
                        byte[] reference=null;
                        try {
                            using(var band=Crop(window,area,CardReader.Band(area.Size)))
                                offer=reader.Read(band,area.Size,data.IconsCurrent,confirmedSlots,refresh,alternateLayout,()=>{
                                    // Capture together before OCR, never use the post-pick
                                    // HUD as the reference for a fast choice.
                                    if(verify)earlyHud=Crop(window,area,HeldIconReader.Area(area.Size));
                                    if(data.IconsCurrent)earlyIcons=Crop(window,area,CardReader.IconBand(area.Size));
                                });
                            if(CardReader.IsPentakill(offer))return;
                            if(data.IconsCurrent && reader.NeedsIconCheck){
                                try{
                                    if(earlyIcons==null)earlyIcons=Crop(window,area,CardReader.IconBand(area.Size));
                                    offer=reader.VerifyIcons(earlyIcons,area.Size,offer,Program.SiteDirectory);
                                } catch(OperationCanceledException){throw;}
                                  catch(Exception ex){Program.SmokeLog("Offer icons: "+ex.GetType().Name);}
                            }
                            if(verify && offer.Length>=3 && offer.All(id=>!String.IsNullOrEmpty(id)) &&
                               !offer.Any(held.Contains) && (before==null || beforeIds==null || !beforeIds.SequenceEqual(offer))){
                                try {
                                    // A cache hit can follow a previously unusable reference.
                                    if(earlyHud==null)earlyHud=Crop(window,area,HeldIconReader.Area(area.Size));
                                    reference=HeldIconReader.Baseline(earlyHud,area.Size);
                                } catch(OperationCanceledException){throw;}
                                  catch(Exception ex){Program.SmokeLog("HUD reference: "+ex.GetType().Name);}
                            }
                        } finally {
                            if(earlyIcons!=null)earlyIcons.Dispose();
                            if(earlyHud!=null)earlyHud.Dispose();
                        }
                        if(offer.Length>0 && offer.All(String.IsNullOrEmpty))offer=new string[0];
                        if(checkTip && offer.Length==0){
                            try{
                                if(heldReader==null)heldReader=new HeldIconReader(Program.SiteDirectory);
                                if(tooltipReader==null)tooltipReader=new HeldTooltipReader(names,heldReader);
                                using(var crop=Crop(window,area,HeldTooltipReader.Area(area.Size,cursor)))
                                    tipMatch=tooltipReader.Read(crop,area.Size,cursor);
                            } catch(OperationCanceledException){throw;}
                              catch(Exception ex){Program.SmokeLog("Held title: "+ex.GetType().Name);}
                        }
                        if(verify && offer.Length>0 && (before==null || beforeIds==null || !beforeIds.SequenceEqual(offer)) &&
                           !(before!=null && HeldTracker.Fading(beforeIds,offer))){
                            beforeIds=(string[])offer.Clone();before=reference;
                        }
                        if(((toCheck.Length>0 || checkSlots) && offer.Length==0) || pending.Length>0){
                            try{
                                if(heldReader==null)heldReader=new HeldIconReader(Program.SiteDirectory);
                                using(var crop=Crop(window,area,HeldIconReader.Area(area.Size))){
                                    if(checkSlots && offer.Length==0)slots=heldReader.ReadSlots(crop,area.Size);
                                    if(toCheck.Length>0 && offer.Length==0)
                                        match=before!=null && beforeIds!=null && beforeIds.SequenceEqual(toCheck)
                                            ?heldReader.MatchNew(crop,area.Size,toCheck,held,before,pressed)
                                            :heldReader.Match(crop,area.Size,toCheck);
                                    for(int i=0;i<pending.Length;i++){
                                        var group=pending[i];
                                        if(!offer.Any(group.Contains))
                                            recovered[i]=heldReader.MatchPending(crop,area.Size,group,held);
                                    }
                                }
                            } catch(OperationCanceledException){ throw; }
                              catch(Exception ex){ Program.SmokeLog("Held icons: "+ex.GetType().Name); }
                        }
                    }
                });
                if(disposed || token!=epoch || !opt.enabled || GetForegroundWindow()!=window)return;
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
                        string[] oldSlots=visible;
                        AcceptOffer(offer);
                        if(offer.Length>0){tooltipGate.Reset();slotSample=null;nextSlots=0;}
                        bool skill=CardReader.IsPentakill(offer) || CardReader.IsPentakill(visible);
                        if(!skill && current!=null && misses==0 && !oldSlots.SequenceEqual(visible) && LastOffer!=null)
                            LastOffer(current,visible.Where(id=>!String.IsNullOrEmpty(id)).ToArray(),opt.sessionRevision);
                        if(!skill && verify && current==opt.hero){
                            baselineIds=beforeIds;baselinePixels=before;
                            long now=clock.ElapsedMilliseconds;
                            pressTimer.Enabled=offerPress.Watch(visible,misses,now);
                            heldTracker.Observe(visible,misses,now,opt.held,before!=null?beforeIds:null,
                                reader.NeedsIconCheck ? null : offer);
                            recovery.Observe(visible,misses,opt.held,now);
                            if(toCheck.Length>0 && offer.Length==0){
                                string picked=heldTracker.Verify(match,now);
                                if(picked!=null)RecordHeld(new[]{picked},now);
                                else if(!heldTracker.Pending)recovery.Trigger(now,true);
                            }
                            if(pending.Length>0 && generation==recovery.Generation)
                                RecordHeld(recovery.Verify(pending,recovered,now),now);
                            if(checkTip && offer.Length==0 && misses>=2 && !expanded && !recovery.OfferOpen){
                                Point latest=Cursor.Position;latest.Offset(-area.Left,-area.Top);
                                string picked=tooltipGate.Verify(now,latest,tipMatch);
                                if(picked!=null)RecordHeld(new[]{picked},now);
                            }
                            if(checkSlots && offer.Length==0)ConfirmSlots(slots,now);
                            // During closing only, sample the second missing
                            // frame and the two HUD confirmations as soon as
                            // they are due instead of waiting for idle polling.
                            if(misses==1 && before!=null)nextScan=Math.Min(nextScan,now+120);
                            if(heldTracker.Pending)nextScan=Math.Min(nextScan,heldTracker.NextCheck);
                            if(misses>=2 && !heldTracker.Pending){baselineIds=null;baselinePixels=null;offerPress.Clear();}
                        }else{pressTimer.Stop();offerPress.Clear();}
                    }
                    if(current==null)Status("等待识别英雄，或在主窗口手动切换");
                    else if(reader!=null && !string.IsNullOrEmpty(reader.Status) && reader.Status.Contains("安装"))Status(reader.Status);
                    else Status(data.Hero(current)["name"]+" · "+(CardReader.IsPentakill(visible)?"五杀乐队技能强化":
                        visible.Any(id=>!string.IsNullOrEmpty(id))?"正在标注选牌":"对局中"));
                }
                PaintLabels();
            }
            catch(Exception ex){
                if(disposed || token!=epoch)return;
                if(mode==2 && game==window && ex is OperationCanceledException){
                    recovery.Suspend(opt.held);
                    foreground=IntPtr.Zero;
                }
                ClearLabels();HideAll();nextScan=clock.ElapsedMilliseconds+1800;
                if(!(ex is OperationCanceledException))Status("未读到有效画面，请使用无边框或窗口模式");
                Program.SmokeLog("Reader: "+ex.GetType().Name);
            }
            finally {scanning=false;}
        }
        // A restart or an unreadable offer can leave no candidate history.
        // Require two fresh observations of the same unique glyph in the
        // same slot. Do not infer picks from a slot count or a shared icon.
        private void ConfirmSlots(string[] slots,long now)
        {
            var previous=slotSample;
            slotSample=null;nextSlots=now+8000;
            if(slots==null || slots.Length!=6)return;
            var held=opt.held??new string[0];
            if(!slots.Any(id=>!String.IsNullOrEmpty(id) && data.Augments.ContainsKey(id) &&
                !held.Contains(id) && !recovery.Blocked(id)))return;
            if(previous==null || now>slotDeadline){
                slotSample=(string[])slots.Clone();slotDeadline=now+2200;nextSlots=now+300;
                return;
            }
            RecordHeld(slots.Where((id,i)=>!String.IsNullOrEmpty(id) && previous[i]==id).ToArray(),now);
        }
        private void RecordHeld(string[] found,long now)
        {
            var ids=opt.held??new string[0];
            if(found.Length==0 || ids.Length>=6 || current==null || restoringHeld!=null)return;
            var added=found.Distinct().Where(id=>!CardReader.IsPentakillId(id) && data.Augments.ContainsKey(id) &&
                !ids.Contains(id) && !recovery.Blocked(id)).Take(6-ids.Length).ToArray();
            if(added.Length==0)return;
            tooltipGate.Reset();
            opt.held=recovery.Merge(ids,added);
            recovery.Sync(ids,opt.held);
            slotSample=null;
            SaveSession();
            // Recheck unresolved earlier rounds after the HUD settles.
            if(opt.held.Length<6)recovery.Trigger(now,true);
            lastRendered=null;feedback=added.Length==1?"已拿 · "+data.Aug(added[0]):"已补记 "+added.Length+" 张";feedbackUntil=now+2300;
            if(HeldConfirmed!=null){
                unacknowledged.UnionWith(added);
                HeldConfirmed(current,opt.held,opt.sessionRevision);
            }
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
            ClearHeldCheck();current=hero;lastRendered=null;
            if(kind==2)SaveSession();
            Status("已识别 "+data.Hero(hero)["name"],hero);
            return true;
        }
        private void Track(string[] cards)
        {
            int count=cards==null?0:cards.Count(id=>!string.IsNullOrEmpty(id));
            // A lone title during a reroll can keep an existing label only.
            if(count==1){
                int slot=Array.FindIndex(cards,id=>!string.IsNullOrEmpty(id));
                if(visible.Length!=cards.Length || visible[slot]!=cards[slot])count=0;
            }
            // A disappearing offer may have been minimized, never infer a selection from it.
            if(count==0 || cards.Length<3 || cards.Length>4){
                prior=new string[0];
                if(++misses>=2)visible=new string[0];
                return;
            }
            misses=0;
            var next=new string[cards.Length];
            for(int i=0;i<cards.Length;i++){
                if(string.IsNullOrEmpty(cards[i]))continue;
                if((prior.Length==cards.Length && prior[i]==cards[i]) ||
                   (visible.Length==cards.Length && visible[i]==cards[i])) next[i]=cards[i];
            }
            prior=(string[])cards.Clone();visible=next;
        }
        private void PaintLabels()
        {
            string hero=PanelHero;
            bool waiting=hero==null;
            string key=kind+"|"+hero+"|"+expanded+"|"+benchKey+"|"+feedback+"|"+(misses>0?"hidden":string.Join(",",visible));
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
            if(kind==2 && opt.cards && current!=null && misses==0 && visible.Length>=3){
                var points=CardReader.Anchors(bounds.Size,visible.Length);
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
            s=LabelLayout.PanelScale(bounds.Size,art.PanelHeight(hero,opt,kind==1));
            if(opt.panel) {
                using(var panel=expanded?art.Panel(hero,opt,s,kind==1,feedback):art.Dock(s,opt.dockLeft,feedback))
                    ShowTile(n++,panel,LabelLayout.PanelAt(bounds.Size,s,panel.Width,opt.dockLeft));
            }
            var action=LabelLayout.ActionFor(kind==1,waiting,opt);
            if(opt.panel && expanded && action!=RescanAction.None){
                if(rescanButton==null){
                    rescanButton=new OverlayButton();
                    rescanButton.MouseClick+=RequestRescan;
                }
                buttonAction=action;
                rescanButton.AccessibleName=action==RescanAction.Hero?"重新识别本局英雄":"重新识别当前海克斯卡牌";
                Point location=LabelLayout.RescanAt(bounds.Size,s,waiting,kind==1,opt.dockLeft).Location;
                location.Offset(bounds.Location);
                using(var button=OverlayArt.RescanTile(s))rescanButton.Present(button,location);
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
                location.Offset(bounds.Location);
                using(var button=OverlayArt.MainTile(s))mainButton.Present(button,location);
            } else if(mainButton!=null && mainButton.Visible)mainButton.Hide();
            HideAll(n);lastRendered=key;
        }
    }
}
