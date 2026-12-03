using System;
using BadgeAnimation = TrayAttention.BadgeAnimation;
using Foreground = TaskbarAttention.ForegroundMatch;
using Frame = TrayAttention.IconFrame;

internal static class TrayAttentionTests
{
    private static void Check(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException(name);
    }

    private static bool Click(int icon, int message, uint now, uint? last)
    {
        return TrayAttention.IsOpenClick(new IntPtr(icon), new IntPtr(message), now, last);
    }

    private static void CheckBadge(BadgeAnimation badge, int mask, Frame frame, string name)
    {
        Check(badge.Mask == mask && badge.Frame == frame, name);
    }

    private static void CheckBurstAndRetrigger()
    {
        BadgeAnimation badge = new BadgeAnimation(true);
        CheckBadge(badge, 0, Frame.Idle, "startup is idle");
        badge.Update(0, Foreground.Other, 1);
        CheckBadge(badge, 1, Frame.Bright, "background request starts bright even at tick zero");
        badge.Update(499, Foreground.Other, 2);
        CheckBadge(badge, 3, Frame.Bright, "summary merges before the first boundary");
        badge.Update(500, Foreground.Other);
        CheckBadge(badge, 3, Frame.Dim, "500ms boundary dims with the merged badge");
        badge.Update(999, Foreground.Other, 3);
        CheckBadge(badge, 3, Frame.Dim, "duplicate burst request doesn't restart the phase");
        badge.Update(1000, Foreground.Other);
        CheckBadge(badge, 3, Frame.Bright, "1000ms boundary brightens");
        badge.Update(5999, Foreground.Other, 4);
        CheckBadge(badge, 7, Frame.Dim, "late burst merges and doesn't extend the cycle");
        badge.Update(6000, Foreground.Other);
        CheckBadge(badge, 7, Frame.Bright, "cycle expires to a steady bright badge at six seconds");
        badge.Update(6500, Foreground.Other);
        CheckBadge(badge, 7, Frame.Bright, "ticks never retrigger an expired cycle");
        badge.Update(6501, Foreground.Other, 4);
        CheckBadge(badge, 7, Frame.Bright, "same summary can start another cycle after expiry");
        badge.Update(7001, Foreground.Other);
        CheckBadge(badge, 7, Frame.Dim, "retrigger runs from the new start");
        badge.Update(12501, Foreground.Other, 1);
        CheckBadge(badge, 7, Frame.Bright, "request at the expiry boundary starts another cycle without a prior tick");
        badge.Update(13001, Foreground.Other);
        CheckBadge(badge, 7, Frame.Dim, "the boundary retrigger has its own phase");
    }

    private static void CheckUnknownAndReset()
    {
        BadgeAnimation badge = new BadgeAnimation(true);
        badge.Update(10, Foreground.Unknown, 4);
        CheckBadge(badge, 0, Frame.Idle, "unknown foreground can't start a badge");
        badge.Update(20, Foreground.Other, 1);
        badge.Update(520, Foreground.Other);
        CheckBadge(badge, 1, Frame.Dim, "setup reaches dim");
        badge.Update(1020, Foreground.Unknown, 2);
        CheckBadge(badge, 1, Frame.Dim, "unknown foreground freezes the frame and ignores requests");
        badge.Update(2020, Foreground.Other);
        CheckBadge(badge, 1, Frame.Bright, "validated background catches up to elapsed phase");
        badge.Update(2520, Foreground.Other);
        badge.Update(6020, Foreground.Unknown);
        CheckBadge(badge, 1, Frame.Dim, "expiry during unknown foreground preserves the last frame");
        badge.Update(7020, Foreground.Other);
        CheckBadge(badge, 1, Frame.Bright, "validated background after expiry resumes steady bright");
        badge.Update(7021, Foreground.Other, 2);
        badge.Update(7521, Foreground.Other);
        badge.Update(7522, Foreground.Target, 4);
        CheckBadge(badge, 0, Frame.Idle, "validated foreground clears the badge and ignores its request");
        badge.Update(7523, Foreground.Other);
        CheckBadge(badge, 0, Frame.Idle, "leaving foreground doesn't restore an old badge");
        badge.Update(7524, Foreground.Other, 2);
        CheckBadge(badge, 2, Frame.Bright, "first request after foreground starts a fresh cycle");
        badge.Update(8024, Foreground.Other);
        badge.Reset();
        CheckBadge(badge, 0, Frame.Idle, "exit or unload reset clears a dim badge");
        badge.Update(8025, Foreground.Other, 4);
        CheckBadge(badge, 4, Frame.Bright, "first request after reset starts bright with a fresh summary");
    }

    private static void CheckStaticAndWrap()
    {
        BadgeAnimation steady = new BadgeAnimation(false);
        steady.Update(100, Foreground.Other, 1);
        CheckBadge(steady, 1, Frame.Bright, "static request shows the red badge");
        steady.Update(600, Foreground.Other, 2);
        CheckBadge(steady, 3, Frame.Bright, "static mode merges without dimming");
        steady.Update(6600, Foreground.Other, 4);
        CheckBadge(steady, 7, Frame.Bright, "static mode doesn't blink after six seconds either");
        steady.Update(6601, Foreground.Target);
        CheckBadge(steady, 0, Frame.Idle, "static mode also clears in foreground");

        BadgeAnimation wrapping = new BadgeAnimation(true);
        const uint start = uint.MaxValue - 250;
        wrapping.Update(start, Foreground.Other, 1);
        wrapping.Update(unchecked(start + 499), Foreground.Other);
        CheckBadge(wrapping, 1, Frame.Bright, "phase remains bright across uint wrap until 500ms");
        wrapping.Update(unchecked(start + 500), Foreground.Other);
        CheckBadge(wrapping, 1, Frame.Dim, "phase changes at 500ms across uint wrap");
        wrapping.Update(unchecked(start + 5999), Foreground.Other);
        CheckBadge(wrapping, 1, Frame.Dim, "final dim frame survives wrap");
        wrapping.Update(unchecked(start + 6000), Foreground.Other);
        CheckBadge(wrapping, 1, Frame.Bright, "expiry works across uint wrap");
    }

    private static int Main()
    {
        CheckBurstAndRetrigger();
        CheckUnknownAndReset();
        CheckStaticAndWrap();
        Console.WriteLine("32 tray badge/frame checks passed");

        const int leftUp = 0x0202;
        Check(Click(1, leftUp, 0, null), "single left release opens the correct icon");
        Check(!Click(2, leftUp, 0, null), "different icon is ignored");
        Check(!Click(1, 0x0200, 0, null), "mouse move is ignored");
        Check(!Click(1, 0x0201, 0, null), "left button down is ignored");
        Check(!Click(1, 0x0203, 0, null), "double-click event is ignored");
        Check(!Click(1, 0x0205, 0, null), "right button release is ignored");
        Check(!Click(1, leftUp, 749, 0), "second release during cooldown is ignored");
        Check(Click(1, leftUp, 750, 0), "click after cooldown opens again");
        Check(!Click(1, leftUp, 5, uint.MaxValue - 2), "cooldown works across tick wrap");
        Check(Click(1, leftUp, 750, uint.MaxValue - 2), "click after tick wrap and cooldown opens again");
        Console.WriteLine("10 tray click checks passed");
        return 0;
    }
}
