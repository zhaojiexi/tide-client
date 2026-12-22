using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Tide
{
    // The search box activates only after an explicit click. No global input hooks.
    internal sealed class HeroPicker : Form
    {
        private sealed class SearchBox : TextBox
        {
            private bool composing;
            protected override void WndProc(ref Message m)
            {
                if(m.Msg==0x010D)composing=true; // WM_IME_STARTCOMPOSITION
                base.WndProc(ref m);
                if(m.Msg==0x010E)composing=false; // WM_IME_ENDCOMPOSITION
            }
            protected override bool ProcessCmdKey(ref Message msg,Keys key)
            {
                var owner=Parent as HeroPicker;
                if(!composing && owner!=null && owner.Command(key))return true;
                return base.ProcessCmdKey(ref msg,key);
            }
        }

        private const int Rows=4;
        private static readonly Color Input=Color.FromArgb(10,19,32), Drop=Color.FromArgb(20,33,50),
            Highlight=Color.FromArgb(29,65,74), Edge=Color.FromArgb(69,100,124);
        private readonly OverlayArt art;
        private readonly SearchBox input;
        private readonly Font editFont;
        private readonly float scale;
        private readonly string current;
        private readonly int fieldHeight, rowHeight, listTop;
        private readonly Rectangle cancel;
        private string[] matches;
        private int first,active;
        private bool closing;
        internal string SelectedHero { get; private set; }

        private static string Fold(string value)
        {
            return String.Concat(value.Where(c=>!Char.IsWhiteSpace(c))).ToLowerInvariant();
        }
        private static int Score(Map hero,string id,string term)
        {
            if(term.Length==0 || id==term)return 0;
            object keywords;
            string words=hero["name"]+","+hero["title"]+","+
                (hero.TryGetValue("keywords",out keywords)?keywords:"");
            int score=3;
            foreach(string token in Fold(words).Split(',')){
                if(token==term)return 0;
                if(token.StartsWith(term,StringComparison.Ordinal))score=1;
                // Allow fragments like fh in bjfh, keeping single Latin letters prefix-only.
                else if(score>2 && (term.Length>=2 || term[0]>127) && token.Contains(term))score=2;
            }
            return score;
        }
        internal static string[] Search(OverlayData data,string query)
        {
            string term=Fold(query??"");
            return data.Heroes.Keys.Select(id=>new { id, hero=data.Hero(id) })
                .Select(h=>new { h.id, score=Score(h.hero,h.id,term), pick=OverlayData.Rate(h.hero["pick"]) })
                .Where(h=>h.score<3).OrderBy(h=>h.score).ThenByDescending(h=>h.pick)
                .ThenBy(h=>h.id,StringComparer.Ordinal).Select(h=>h.id).ToArray();
        }

        private int Px(int size) { return (int)Math.Round(size*scale); }
        internal HeroPicker(OverlayArt art,Rectangle searchScreenBounds,float scale,string current)
        {
            this.art=art;this.current=current;this.scale=scale;
            FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;TopMost=true;
            StartPosition=FormStartPosition.Manual;AutoScaleMode=AutoScaleMode.None;
            DoubleBuffered=true;BackColor=Drop;Text="搜索并锁定本局英雄";
            editFont=new Font("Microsoft YaHei UI",Math.Max(10,13*scale),FontStyle.Regular,GraphicsUnit.Pixel);
            input=new SearchBox { BorderStyle=BorderStyle.None,Font=editFont,BackColor=Input,
                ForeColor=OverlayArt.White,MaxLength=48,AccessibleName="搜索英雄、称号或拼音首字母" };
            fieldHeight=Math.Max(input.PreferredHeight+4,searchScreenBounds.Height);
            rowHeight=Px(46);listTop=fieldHeight+Px(32);
            int width=searchScreenBounds.Width;
            cancel=new Rectangle(width-fieldHeight,0,fieldHeight,fieldHeight);
            input.SetBounds(Px(30),(fieldHeight-input.PreferredHeight)/2,cancel.Left-Px(30),input.PreferredHeight);
            Controls.Add(input);
            Location=searchScreenBounds.Location;
            Width=width;
            input.TextChanged+=delegate{Filter();};
            Filter();
            Rectangle work=Screen.FromRectangle(searchScreenBounds).WorkingArea;
            Left=Math.Max(work.Left,Math.Min(Left,work.Right-Width));
            Top=Math.Max(work.Top,Math.Min(Top,work.Bottom-Height));
        }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();input.Focus();
        }
        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if(!closing && Visible && !Disposing)Close();
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            closing=true;
            base.OnFormClosing(e);
            if(e.Cancel)closing=false;
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing && editFont!=null)editFont.Dispose();
            base.Dispose(disposing);
        }
        private void Filter()
        {
            matches=Search(art.Data,input.Text);
            first=0;active=matches.Length>0 && !String.IsNullOrWhiteSpace(input.Text)?0:-1;
            Height=listTop+Math.Min(Rows,Math.Max(1,matches.Length))*rowHeight+Px(5);
            Invalidate();
        }
        private void Choose(int index)
        {
            if(index<0 || index>=matches.Length)return;
            SelectedHero=matches[index];Close();
        }
        private bool Command(Keys key)
        {
            if(key==Keys.Escape){Close();return true;}
            if(key==Keys.Enter){Choose(active);return true;}
            if(key!=Keys.Down && key!=Keys.Up && key!=Keys.PageDown && key!=Keys.PageUp)return false;
            if(matches.Length==0)return true;
            int step=key==Keys.Down?1:key==Keys.Up?-1:key==Keys.PageDown?Rows:-Rows;
            active=active<0 ? (step>0?first:first+Rows-1) : active+step;
            active=Math.Max(0,Math.Min(matches.Length-1,active));
            first=Math.Max(active-Rows+1,Math.Min(first,active));
            Invalidate();return true;
        }
        private int Hit(Point p)
        {
            if(p.Y<listTop || p.Y>=listTop+Rows*rowHeight || !ClientRectangle.Contains(p))return -1;
            int index=first+(p.Y-listTop)/rowHeight;
            return index<matches.Length?index:-1;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hit=Hit(e.Location);
            Cursor=cancel.Contains(e.Location) || hit>=0?Cursors.Hand:Cursors.Default;
            if(hit>=0 && hit!=active){active=hit;Invalidate();}
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if(matches.Length<=Rows || e.Delta==0)return;
            first=Math.Max(0,Math.Min(matches.Length-Rows,first-Math.Sign(e.Delta)*Math.Max(1,Math.Abs(e.Delta)/120)));
            active=Hit(e.Location);Invalidate();
        }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if(e.Button!=MouseButtons.Left)return;
            if(cancel.Contains(e.Location)){Close();return;}
            int index=Hit(e.Location);
            if(index>=0)Choose(index);else input.Focus();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=e.Graphics;
            OverlayArt.Setup(g);g.ScaleTransform(scale,scale);
            float w=ClientSize.Width/scale,h=ClientSize.Height/scale,bar=fieldHeight/scale;
            OverlayArt.Box(g,.5f,.5f,w-1,h-1,6,Drop,Edge);
            OverlayArt.Box(g,.5f,.5f,w-1,bar-1,6,Input,OverlayArt.Mint);
            using(var pen=new Pen(OverlayArt.Gray,1.5f)){
                float y=bar/2,x=w-y;
                g.DrawEllipse(pen,10,y-6,10,10);g.DrawLine(pen,19,y+3,23,y+7);
                g.DrawLine(pen,x-4,y-4,x+4,y+4);g.DrawLine(pen,x-4,y+4,x+4,y-4);
            }
            OverlayArt.Text(g,"选择后锁定本局英雄",9,bar,w-100,31,12,OverlayArt.Gray);
            OverlayArt.Text(g,matches.Length+" 位英雄",w-89,bar,80,31,12,OverlayArt.Gray,false,2);
            if(matches.Length==0)
                OverlayArt.Text(g,"未找到英雄，试试中文名或首字母",4,listTop/scale,w-8,46,13,OverlayArt.Gray,false,1);
            for(int i=first;i<Math.Min(first+Rows,matches.Length);i++){
                float y=(listTop+(i-first)*rowHeight)/scale;
                var hero=art.Data.Hero(matches[i]);
                if(i==active)OverlayArt.Box(g,5,y,w-10,45,5,Highlight,Color.Transparent);
                art.Icon(g,"heroes",matches[i],12,y+7,32,true);
                if(matches[i]==current)
                    using(var pen=new Pen(OverlayArt.Gold,1.2f))g.DrawEllipse(pen,11,y+6,34,34);
                string name=(string)hero["name"],title=(string)hero["title"];
                float room=w-140;
                if(name.Length*14+title.Length*12+15<room){
                    float offset=name.Length*14+9;
                    OverlayArt.Text(g,name,51,y,offset,45,14,OverlayArt.White,true);
                    OverlayArt.Text(g,title,51+offset,y,room-offset,45,12,OverlayArt.Gray);
                }else{
                    OverlayArt.Text(g,name,51,y+2,room,22,14,OverlayArt.White,true);
                    OverlayArt.Text(g,title,51,y+23,room,18,12,OverlayArt.Gray);
                }
                OverlayArt.Text(g,hero["tier"].ToString(),w-87,y,21,45,12,OverlayArt.Gold,true,1);
                OverlayArt.Text(g,OverlayData.Pct(hero["win"]),w-65,y,51,45,13,OverlayArt.Mint,true,2);
            }
            if(matches.Length>Rows){
                float track=Rows*rowHeight/scale,thumb=Math.Max(14,track*Rows/matches.Length);
                float y=listTop/scale+first*(track-thumb)/(matches.Length-Rows);
                OverlayArt.Box(g,w-5,y,3,thumb,1.5f,OverlayArt.Dim,Color.Transparent);
            }
        }
    }
}
