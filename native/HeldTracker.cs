using System;
using System.Linq;

namespace Tide
{
    // "visible" has already passed the card reader's two-frame stability check.
    // Closing the offer arms a short check of the HUD. It never proves a pick.
    internal sealed class HeldTracker
    {
        private static readonly string[] Empty=new string[0];
        private string[] offered=Empty, pending=Empty;
        private string prior;
        private long next, deadline;
        private int attempts;
        internal bool Pending { get { return pending.Length>0; } }

        internal void Clear()
        {
            offered=pending=Empty;
            prior=null;
            next=deadline=0;
            attempts=0;
        }
        internal void Observe(string[] visible,int misses,long now,string[] held)
        {
            held=held??Empty;
            if(held.Length>=6){Clear();return;}
            if(misses==0){
                Clear();
                if(visible==null || visible.Length<3 || visible.Length>4)return;
                var ids=visible.Where(id=>!String.IsNullOrEmpty(id)).ToArray();
                if(ids.Length>=2 && ids.Distinct().Count()==ids.Length && !ids.Any(held.Contains))
                    offered=ids;
                return;
            }
            if(held.Any(id=>offered.Contains(id) || pending.Contains(id))){Clear();return;}
            if(misses!=2 || offered.Length==0)return;
            pending=offered;offered=Empty;
            next=now+200;deadline=now+8500;
        }
        internal string[] Due(long now)
        {
            if(now>deadline && pending.Length>0)Clear();
            return pending.Length>0 && now>=next ? (string[])pending.Clone() : Empty;
        }
        internal string Verify(string id,long now)
        {
            if(Due(now).Length==0)return null;
            if(!pending.Contains(id))id=null;
            if(id!=null && prior==id){Clear();return id;}
            if(++attempts>=4){Clear();return null;}
            prior=id;
            next=now+(id!=null?300:attempts==1?650:1350);
            return null;
        }
    }
}
