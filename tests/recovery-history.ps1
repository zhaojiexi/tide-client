# Offline state-machine checks. All observations and clock values are synthetic.
$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSScriptRoot
$source = Join-Path $root 'native\RecoveryHistory.cs'
$tracker = Join-Path $root 'native\HeldTracker.cs'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('tide-history-' + [Guid]::NewGuid().ToString('N'))
$out = (New-Item -ItemType Directory -Path $temporary).FullName
$spec = Join-Path $out 'RecoverySpec.cs'
$exe = Join-Path $out 'RecoverySpec.exe'
try {
    @'
using System;
using System.Linq;
using Tide;

internal static class RecoverySpec
{
    static readonly string[] Empty = new string[0];
    static readonly string[] A = {"101","102","103"};
    static readonly string[] B = {"201","202","203","204"};
    static readonly string[] C = {"301","302","303"};
    static int passed;

    static void Check(bool valid, string message)
    {
        if (!valid) throw new Exception(message);
        ++passed;
        Console.WriteLine("PASS " + message);
    }

    static bool Contains(string[][] groups, string[] wanted)
    {
        return groups.Any(group => group.SequenceEqual(wanted));
    }

    sealed class Scenario
    {
        internal readonly RecoveryHistory history = new RecoveryHistory();
        internal long now = 20000;
        internal void Open(string[] cards) { history.Observe(cards,0,Empty,now+=300); }
        internal void Archive(string[] cards)
        {
            Open(cards);
            history.Observe(cards,1,Empty,now+=300);
            history.Observe(Empty,2,Empty,now+=300);
        }
        internal void Trigger() { history.Trigger(now,true); }
        internal string[][] Due() { return history.Due(now); }
        internal string[][] Next()
        {
            long limit = now+4000;
            while (now<=limit) {
                var groups = Due();
                if (groups.Length>0) return groups;
                now+=25;
            }
            throw new Exception("Expected an eligible verification batch");
        }
        internal string[] Probe(params string[] candidates)
        {
            var groups = Next();
            var matches = groups.Select(group=>candidates.FirstOrDefault(id=>group.Contains(id))).ToArray();
            return history.Verify(groups,matches,now);
        }
    }

    static void Eligibility()
    {
        var s=new Scenario();
        s.Trigger();
        Check(s.Due().Length==0,"empty history cannot produce candidates");
        foreach(var invalid in new[]{Empty,new[]{"101"},new[]{"101","102"},new[]{"101",null,"103"},
                                     new[]{"101","102",""},new[]{"101","102","101"},
                                     new[]{"101","102","103","104","105"}}) {
            s.Archive(invalid);
        }
        s.Trigger();
        Check(s.Due().Length==0,"partial, duplicate and wrong-size offers are discarded");
        s=new Scenario();
        s.Open(A);
        s.history.Observe(A,1,Empty,s.now+=300);
        s.Trigger();
        Check(s.Due().Length==0,"a single missed frame cannot archive a choice");
        s.history.Observe(Empty,2,Empty,s.now+=300);
        s.Trigger();
        Check(Contains(s.Next(),A),"a complete three-card offer is archived after disappearance");
        s.now+=5000;
        s.Open(B);
        var due=s.Next();
        Check(due.Length==1&&Contains(due,A),"a distinct new offer starts recovery only for a past group");
        s=new Scenario();
        s.Archive(B);s.Trigger();
        Check(Contains(s.Next(),B),"a complete four-card offer is supported");
        s.Open(new[]{"901","204","902"});s.Trigger();
        Check(s.Due().Length==0,"a reopened or rerolled overlapping offer withdraws the old group");
        s=new Scenario();
        for (int i=1;i<=8;i++) s.Archive(new[]{i+"01",i+"02",i+"03"});
        s.Trigger();
        due=s.Next();
        Check(due.Length==6 && due.SelectMany(g=>g).Distinct().Count()==18,"history is bounded to six distinct groups");
        Check(!Contains(due,A)&&Contains(due,C)&&Contains(due,new[]{"801","802","803"}),"oldest unresolved groups are evicted first");
        s=new Scenario();s.Open(A);s.Open(new[]{"101",null,"103"});
        s.history.Observe(Empty,2,Empty,s.now+=300);s.Trigger();
        Check(s.Due().Length==0,"a partial reroll invalidates the previous complete observation");
        s=new Scenario();s.Open(A);
        s.history.Observe(Empty,2,new[]{"101"},s.now+=300);s.Trigger();
        Check(s.Due().Length==0,"a candidate recorded while closing is not archived");
    }

    static void ClosingFade()
    {
        var split = new[]{"101","","103"};
        var s=new Scenario();
        s.Open(A);s.Open(A);s.Open(split);
        s.history.Suspend(Empty);s.Trigger();
        Check(Contains(s.Next(),A),"a brief same-position fade survives a focus change");
        Check(s.Probe("102").Length==0 && s.Probe("102").SequenceEqual(new[]{"102"}),
              "the faded card still needs two fresh HUD confirmations");
        s=new Scenario();s.Open(B);s.Open(B);
        s.Open(new[]{"201","202","","204"});s.Open(new[]{"201","","","204"});
        s.history.Observe(Empty,1,Empty,s.now+=300);
        s.history.Observe(Empty,2,Empty,s.now+=300);s.Trigger();
        Check(Contains(s.Next(),B),"a short shrinking four-card fade survives the closing debounce");
        s=new Scenario();s.Open(A);s.Open(A);s.Open(new[]{"","102",""});
        s.history.Suspend(Empty);s.Trigger();
        Check(Contains(s.Next(),A),"one remaining title can preserve an already settled offer");
        s=new Scenario();s.Open(A);s.Open(A);s.Open(split);s.Open(split);
        s.history.Suspend(Empty);s.Trigger();
        var due=s.Next();
        Check(!Contains(due,A) && Contains(due,new[]{"101","103"}),"a stable partial reroll retains only confirmed slots");
        foreach (var changed in new[]{new[]{"101","","301"},new[]{"103","","101"},
                                      new[]{"","102","103",""},new[]{"101","102",""}}) {
            s=new Scenario();s.Open(A);s.Open(A);s.Open(split);s.Open(changed);
            s.history.Suspend(Empty);s.Trigger();
            Check(s.Due().Length==0,"changed, moved or reappearing slots invalidate the full offer");
        }
        s=new Scenario();s.Open(A);s.Open(A);
        s.history.Observe(split,0,Empty,s.now+=801);
        s.history.Suspend(Empty);s.Trigger();
        Check(s.Due().Length==0,"a delayed partial has no fading allowance");
        s=new Scenario();s.Open(A);s.Open(A);s.Open(split);
        s.history.Observe(Empty,2,Empty,s.now+=1301);s.Trigger();
        Check(s.Due().Length==0,"a slow close cannot archive a stale fade");
        s=new Scenario();s.Open(A);s.Open(A);s.Open(split);
        s.history.Sync(new[]{"102"},Empty);s.history.Suspend(Empty);s.Trigger();
        Check(s.Due().Length==0,"a removed fading card remains blocked");
    }

    static void Verification()
    {
        var s=new Scenario();
        s.Archive(A);s.Archive(B);s.Trigger();
        Check(s.Probe("101","202").Length==0,"one frame is never enough");
        s.now+=249;
        Check(s.Due().Length==0,"no second probe before 250 ms");
        var found=s.Probe("101","203");
        Check(found.SequenceEqual(new[]{"101"}),"only the group with matching consecutive results commits");
        var due=s.Next();
        Check(!Contains(due,A)&&Contains(due,B),"success removes only the confirmed group");
        Check(s.history.Verify(due,new[]{"203"},s.now).SequenceEqual(new[]{"203"}),"other groups keep independent evidence");
        s.Trigger();
        Check(s.Due().Length==0,"successful groups cannot be replayed");
        s=new Scenario();
        s.Archive(A);s.Trigger();
        var pending=s.Next();
        s.history.Verify(pending,new[]{"102"},s.now);
        Check(s.history.Verify(pending,new[]{"102"},s.now+=249).Length==0,
              "a premature duplicate callback cannot short-circuit the interval");
        Check(s.history.Verify(pending,new[]{"102"},++s.now).SequenceEqual(new[]{"102"}),
              "a valid second observation is accepted at exactly 250 ms");
        s=new Scenario();
        s.Archive(A);s.Trigger();
        Check(s.Probe("102").Length==0&&s.Probe().Length==0&&s.Probe("102").Length==0,
              "an intervening miss breaks consecutiveness");
        s.now+=600;
        Check(s.Due().Length==0,"no fourth attempt within one calibration");
        s.Trigger();
        Check(s.Probe("102").Length==0,"manual retrigger discards stale partial evidence");
        s.now+=4001;
        Check(s.Due().Length==0,"the calibration expires after four seconds");
        s.Trigger();
        for (int i=0;i<2;i++) {
            var batch=s.Next();
            Check(s.history.Verify(batch,new[]{"999"},s.now).Length==0,"out-of-group ID rejected on pass "+(i+1));
        }
        s=new Scenario();
        s.Archive(A);s.Archive(B);s.Trigger();
        s.Probe("103","204");
        found=s.Probe("103","204");
        Check(found.OrderBy(v=>v).SequenceEqual(new[]{"103","204"}),"two missing rounds may be recovered together");
    }

    static void Lifecycle()
    {
        var s=new Scenario();
        s.Archive(A);s.now+=5000;
        long start=s.now;
        s.history.Trigger(start,false);
        Check(Contains(s.Next(),A),"hover starts a calibration");
        s.Probe();s.Probe();s.Probe();
        s.now=start+3999;
        s.history.Trigger(s.now,false);
        Check(s.Due().Length==0,"hover cannot retrigger inside the cooldown");
        s.now=start+4000;
        s.history.Trigger(s.now,false);
        Check(Contains(s.Next(),A),"hover works again at four seconds");
        s.Probe("102");s.history.Cancel();
        Check(s.Due().Length==0,"cancel stops the active pass");
        s.Trigger();
        Check(s.Probe("102").Length==0&&s.Probe("102").SequenceEqual(new[]{"102"}),
              "manual trigger bypasses cooldown and cancel retains only the archive");
        s=new Scenario();s.Open(A);s.history.Cancel();
        s.history.Observe(Empty,2,Empty,s.now+=300);s.Trigger();
        Check(s.Due().Length==0,"cancel discards an unfinished observation");
        s=new Scenario();s.Archive(A);s.Archive(B);s.history.Sync(Empty,new[]{"101"});s.Trigger();
        var due=s.Next();
        Check(!Contains(due,A)&&Contains(due,B),"already held candidates remove their whole group");
        s.history.Sync(new[]{"101","203"},new[]{"101"});
        s.Trigger();
        Check(s.Due().Length==0&&s.history.Blocked("203")&&!s.history.Blocked("101"),
              "manual deletion removes its group and blocks only the deleted ID");
        s.history.Sync(new[]{"101"},new[]{"101","203"});
        Check(!s.history.Blocked("203"),"manual re-add unblocks the ID");
        s.Archive(C);s.Trigger();s.Probe("301");
        s.history.Sync(new[]{"101","203"},new[]{"101"});
        s.history.Reset();s.Trigger();
        Check(s.Due().Length==0&&!s.history.Blocked("203"),"session reset clears history and exclusions");
        s.Archive(C);s.Trigger();
        Check(s.Probe("301").Length==0,"a later game does not inherit prior evidence");
    }

    static void LateResults()
    {
        var s=new Scenario();
        s.Archive(A);s.Trigger();s.Probe("101");
        var old=s.Next();int token=s.history.Generation;
        s.history.Cancel();
        Check(s.history.Generation!=token && s.history.Verify(old,new[]{"101"},s.now).Length==0,
              "cancel invalidates outstanding verification work");
        s.Trigger();token=s.history.Generation;s.Trigger();
        Check(s.history.Generation!=token,"a manual restart gives the worker a new generation");
        s.history.Reset();s.Archive(A);s.Trigger();
        Check(s.history.Verify(old,new[]{"101"},s.now).Length==0 && s.Probe("101").Length==0,
              "a delayed group from the previous game cannot count toward the same IDs");
        s=new Scenario();s.Archive(A);s.Archive(B);s.Trigger();
        s.Probe("101","203");old=s.Next();
        s.history.Sync(new[]{"101"},Empty);
        string[] replies=old.Select(g=>g.Contains("101")?"101":"203").ToArray();
        Check(s.history.Verify(old,replies,s.now).SequenceEqual(new[]{"203"}),
              "late results skip a manually removed group without losing another group");
        s.Archive(A);s.Trigger();
        Check(s.history.Blocked("101")&&s.Due().Length==0,"a deleted pick cannot be recovered by reopening its group");
        s.history.Sync(Empty,new[]{"101"});
        Check(!s.history.Blocked("101"),"explicitly adding that pick again clears the block");
    }

    static void MissedRounds()
    {
        var s=new Scenario();
        var first=new[]{"3078","","3132"};
        var second=new[]{"3262","1018","1149"};
        var third=new[]{"3018","2005","2115"};
        s.Open(first);
        s.Open(first);
        s.history.Suspend(Empty);
        s.history.Cancel();
        s.Trigger();
        Check(Contains(s.Next(),new[]{"3078","3132"}),"two stable visible titles survive focus loss");
        Check(s.Probe("3078").Length==0,"returning to the game is not proof of a pick");
        s.history.Suspend(Empty);
        s.Open(second);
        s.Archive(second);
        var held=new[]{"3262"};
        s.history.Sync(Empty,held);
        s.Archive(third);
        s.Trigger();
        Check(s.Probe("3078","3018").Length==0,"evidence before focus loss must not carry over");
        var verified=s.Probe("3078","3018");
        Check(verified.SequenceEqual(new[]{"3078","3018"}),"verify missed first and third rounds independently");
        var result=s.history.Merge(held,verified);
        Check(result.SequenceEqual(new[]{"3078","3262","3018"}),"late confirmations retain recorded offer order");
        s.history.Sync(result,held);
        Check(s.history.Merge(held,verified).SequenceEqual(held),"manual removals survive recovery");
        s.history.Reset();
        Check(s.history.Merge(held,new[]{"3078"}).SequenceEqual(new[]{"3262","3078"}),"new game has no old order");
        s=new Scenario();
        s.Open(first);s.Open(new[]{"","3078","3132"});s.history.Suspend(Empty);s.Trigger();
        Check(s.Due().Length==0,"partial offer with moving slots does not qualify");
        s.Open(second);s.history.Suspend(Empty);s.Trigger();s.Open(second);
        Check(s.Due().Length==0,"returning to identical open cards cancels the archived offer");
    }

    static void TooltipEligibility()
    {
        var s=new Scenario();
        Check(!s.history.OfferOpen,"late start allows independent tooltip verification");
        s.Open(A);
        Check(s.history.OfferOpen,"open offers cannot verify themselves");
        s.Archive(A);
        Check(!s.history.OfferOpen,"closed offer eligible for tooltip");
        s.Open(B);
        Check(s.history.OfferOpen,"hold verification during next offer");
        s.Archive(B);
        s.history.Sync(new[]{"101"},Empty);
        Check(!s.history.OfferOpen && s.history.Blocked("101"),"manual deletion remains blocked without a pending offer");
        s.Open(B);s.history.Cancel();
        Check(!s.history.OfferOpen && s.history.Blocked("101"),"cancel keeps manual removal");
        s.Archive(C);s.history.Reset();
        Check(!s.history.OfferOpen && !s.history.Blocked("101"),"new game restores tooltip verification");
    }

    static int Main()
    {
        try {
            Eligibility();ClosingFade();Verification();Lifecycle();LateResults();TooltipEligibility();MissedRounds();
            Console.WriteLine("Recovery history checks passed: "+passed);
            return 0;
        } catch(Exception ex) {Console.Error.WriteLine("FAIL "+ex.Message);return 1;}
    }
}
'@ | Set-Content -LiteralPath $spec -Encoding UTF8
    & $compiler /nologo /platform:x64 /optimize+ /codepage:65001 "/out:$exe" $source $tracker $spec
    if ($LASTEXITCODE) { throw "Recovery history test compilation failed ($LASTEXITCODE)." }
    & $exe
    if ($LASTEXITCODE) { throw "Recovery history test failed ($LASTEXITCODE)." }
} finally {
    [IO.File]::Delete($spec)
    [IO.File]::Delete($exe)
    [IO.Directory]::Delete($out, $false)
}
