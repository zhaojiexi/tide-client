using System;
using System.Linq;

namespace Tide
{
    // UI thread only. A press identifies a candidate, never a pick by itself.
    internal sealed class OfferPress
    {
        private string[] cards;
        private int slot=-1;
        private long pressedAt, closedAt;
        private bool ready;

        internal void Clear()
        {
            cards=null;slot=-1;ready=false;pressedAt=closedAt=0;
        }

        internal bool Watch(string[] visible,int misses,long now,string[] reference=null,string[] checkedOffer=null)
        {
            // Use the same pre-OCR HUD and complete offer as the fast-pick
            // tracker. This also invalidates an old click on the first reroll
            // frame, while the changed badge is waiting for confirmation.
            if(misses==0 && checkedOffer!=null && reference!=null &&
               checkedOffer.SequenceEqual(reference) && checkedOffer.All(id=>!String.IsNullOrEmpty(id)))
                visible=checkedOffer;
            else if(misses==0 && cards!=null && checkedOffer!=null &&
                    (checkedOffer.Length!=cards.Length || Enumerable.Range(0,cards.Length)
                     .Any(i=>!String.IsNullOrEmpty(checkedOffer[i]) && checkedOffer[i]!=cards[i]))){
                Clear();return false;
            }
            if(misses!=0 || HeldTracker.Fading(cards,visible)){
                if(closedAt==0)closedAt=now;
                if(slot<0 || closedAt-pressedAt>1500)Clear();
                return false;
            }
            if(visible==null || visible.Length<3 || visible.Length>4 ||
               visible.Any(String.IsNullOrEmpty) || visible.Distinct().Count()!=visible.Length){
                Clear();return false;
            }
            if(closedAt!=0 || cards==null || !cards.SequenceEqual(visible)){
                Clear();cards=(string[])visible.Clone();
            }
            return true;
        }

        internal void Sample(bool down,int x,int y,int width,int height,long now)
        {
            if(cards==null || closedAt!=0)return;
            if(!down){ready=true;return;}
            if(!ready)return;
            ready=false;slot=-1;
            // Only the interior of a card, well above reroll and hide buttons.
            if(y<height*.20 || y>height*.695)return;
            for(int i=0;i<cards.Length;i++){
                double cx=width*.5+(i-(cards.Length-1)*.5)*height*.342;
                if(Math.Abs(x-cx)>height*.138)continue;
                slot=i;pressedAt=now;
                return;
            }
        }

        internal string For(string[] candidates,long now)
        {
            if(slot<0 || closedAt==0 || now-closedAt>8500 || candidates==null ||
               !cards.SequenceEqual(candidates))return null;
            return cards[slot];
        }
    }

    // "visible" has already passed the card reader's two-frame stability check.
    // Closing the offer arms a short check of the HUD. It never proves a pick.
    internal sealed class HeldTracker
    {
        private static readonly string[] Empty=new string[0];
        private string[] offered=Empty, pending=Empty;
        private bool singleFrame;
        private string prior;
        private int priorSlot;
        private ulong priorInk;
        private long next, deadline, lastFull;
        private int attempts;
        internal bool Pending { get { return pending.Length>0; } }
        internal long NextCheck { get { return next; } }

        internal void Clear()
        {
            offered=pending=Empty;
            prior=null;
            priorSlot=-1;priorInk=0;
            next=deadline=lastFull=0;
            attempts=0;singleFrame=false;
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
        internal void Observe(string[] visible,int misses,long now,string[] held,string[] reference=null,
                              string[] checkedOffer=null)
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
                // The badges need two frames, but a fast pick can close the
                // panel after just one. Retain that complete checked offer
                // only for a delta check against its own pre-OCR HUD.
                if(ids.Length<visible.Length && reference!=null && checkedOffer!=null &&
                   reference.Length==visible.Length && reference.SequenceEqual(checkedOffer) &&
                   reference.Distinct().Count()==reference.Length &&
                   !reference.Any(id=>String.IsNullOrEmpty(id) || held.Contains(id)) &&
                   Enumerable.Range(0,visible.Length).All(i=>String.IsNullOrEmpty(visible[i]) || visible[i]==reference[i])){
                    offered=(string[])reference.Clone();
                    singleFrame=true;
                    lastFull=now;
                    return;
                }
                if(ids.Length>=2 && ids.Distinct().Count()==ids.Length && !ids.Any(held.Contains))
                {
                    offered=ids;
                    if(ids.Length==visible.Length)lastFull=now;
                }
                return;
            }
            if(held.Any(id=>offered.Contains(id) || pending.Contains(id)) ||
               (singleFrame && (reference==null || !reference.SequenceEqual(Pending?pending:offered)))){
                Clear();return;
            }
            if(misses!=2 || offered.Length==0)return;
            pending=offered;offered=Empty;
            next=now+120;deadline=now+8500;
        }
        internal string[] Due(long now)
        {
            if(now>deadline && pending.Length>0)Clear();
            return pending.Length>0 && now>=next ? (string[])pending.Clone() : Empty;
        }
        // A click-assisted reading must repeat in the same HUD cell with
        // the same strokes. Do not combine two different animated patches.
        private static int Bits(ulong value)
        {
            int count=0;
            while(value!=0){value&=value-1;count++;}
            return count;
        }
        internal string Verify(string id,long now,int slot=-1,ulong ink=0)
        {
            if(Due(now).Length==0)return null;
            if(!pending.Contains(id) || slot>=6 || (slot>=0 && ink==0))id=null;
            if(id!=null && prior==id && slot==priorSlot &&
               (slot<0 || Bits(ink&priorInk)*4>=Bits(ink|priorInk)*3)){Clear();return id;}
            // Allow one confirmation if a late HUD animation first matched on scan four.
            if(++attempts>=4 && (attempts>4 || id==null)){Clear();return null;}
            prior=id;priorSlot=slot;priorInk=ink;
            next=now+(id!=null?120:attempts==1?250:1350);
            return null;
        }
    }
}
