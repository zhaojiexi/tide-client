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
        private long next, deadline, lastFull;
        private int attempts;
        internal bool Pending { get { return pending.Length>0; } }

        internal void Clear()
        {
            offered=pending=Empty;
            prior=null;
            next=deadline=lastFull=0;
            attempts=0;
        }
        // During the closing animation some titles vanish sooner than others.
        // A single changed slot invalidates the reference immediately.
        internal static bool Fading(string[] reference,string[] slots)
        {
            if(reference==null || slots==null || reference.Length!=slots.Length ||
               slots.Length<3 || slots.Length>4 || reference.Any(String.IsNullOrEmpty))return false;
            int present=0;
            for(int i=0;i<slots.Length;i++){
                if(String.IsNullOrEmpty(slots[i]))continue;
                if(slots[i]!=reference[i])return false;
                present++;
            }
            return present>0 && present<slots.Length;
        }
        internal void Observe(string[] visible,int misses,long now,string[] held,string[] reference=null)
        {
            held=held??Empty;
            if(held.Length>=6){Clear();return;}
            if(misses==0){
                // Retain only a complete offer with a matching before-image.
                // This path must still confirm a *new* icon on the HUD twice.
                if(now-lastFull<=800 && Fading(reference,visible) && offered.SequenceEqual(reference)
                   && !offered.Any(held.Contains))return;
                Clear();
                if(visible==null || visible.Length<3 || visible.Length>4)return;
                var ids=visible.Where(id=>!String.IsNullOrEmpty(id)).ToArray();
                if(ids.Length>=2 && ids.Distinct().Count()==ids.Length && !ids.Any(held.Contains))
                {
                    offered=ids;
                    if(ids.Length==visible.Length)lastFull=now;
                }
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
            // Allow one confirmation if a late HUD animation first matched on scan four.
            if(++attempts>=4 && (attempts>4 || id==null)){Clear();return null;}
            prior=id;
            next=now+(id!=null?300:attempts==1?650:1350);
            return null;
        }
    }
}
