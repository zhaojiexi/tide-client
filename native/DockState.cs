using System;
using System.Drawing;

namespace Tide
{
    // Driven by the existing foreground-window tick and completed card scans.
    // Only the visible button can be clicked. The surrounding area is passive.
    internal sealed class DockState
    {
        private long pinnedUntil, revealUntil, leaveAt;
        private bool showingOffer, seenNames;
        internal bool Expanded { get; private set; }

        internal void BeginGame(long now)
        {
            ResetInteraction();
            showingOffer=seenNames=false;
            // Loading, joining late or playing without card recognition must
            // not keep the icon pinned for the entire match.
            pinnedUntil=now+300000;
        }

        internal void ResetInteraction()
        {
            Expanded=false;
            revealUntil=leaveAt=0;
        }

        internal void ObserveOffer(long now,bool detected,bool named)
        {
            // An unreadable card row still needs a visible rescan button.
            // Only a named offer ends the initial pin.
            bool present=named || detected;
            if(named)seenNames=true;
            if(showingOffer && !present && seenNames)pinnedUntil=Math.Min(pinnedUntil,now+500);
            showingOffer=present;
        }

        internal bool Visible(long now,bool lobby,OverlayOptions options,bool feedback)
        {
            return options.panel && (lobby || Expanded || feedback || options.pinDock ||
                now<pinnedUntil || now<revealUntil || (options.cards && showingOffer));
        }

        internal void Toggle(long now)
        {
            Expanded=!Expanded;
            leaveAt=0;
            revealUntil=now+LabelLayout.RevealMs;
        }

        internal void Move(long now,bool lobby,bool click,Point mouse,Rectangle icon,Rectangle body,float scale)
        {
            if(!lobby && LabelLayout.NearDock(icon,scale,mouse))
                revealUntil=now+LabelLayout.RevealMs;
            bool overIcon=icon.Contains(mouse);
            if(!Expanded && overIcon && (lobby || !click))Expanded=true;
            if(!Expanded)return;
            if(overIcon || body.Contains(mouse))leaveAt=0;
            else if(leaveAt==0)leaveAt=now+(lobby?1000:LabelLayout.GameLeaveMs);
            else if(now>=leaveAt){Expanded=false;leaveAt=0;}
        }
    }
}
