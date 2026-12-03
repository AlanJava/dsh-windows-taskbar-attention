using System;
using System.Drawing;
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
        CheckBadge(badge, 7, Frame.Dim, "late burst merges without resetting the phase");
        badge.Update(6000, Foreground.Other);
        CheckBadge(badge, 7, Frame.Bright, "six seconds is an ordinary bright frame boundary");
        badge.Update(6500, Foreground.Other);
        CheckBadge(badge, 7, Frame.Dim, "the badge still blinks after six seconds");
        badge.Update(6501, Foreground.Other, 4);
        CheckBadge(badge, 7, Frame.Dim, "a later duplicate still doesn't reset the phase");
        badge.Update(7000, Foreground.Other);
        CheckBadge(badge, 7, Frame.Bright, "phase still changes on the original boundary");
        badge.Update(12501, Foreground.Other, 1);
        CheckBadge(badge, 7, Frame.Dim, "a delayed tick advances to the elapsed phase");
        badge.Update(13001, Foreground.Other);
        CheckBadge(badge, 7, Frame.Bright, "the phase stays aligned after a delayed tick");
        badge.Update(86400500, Foreground.Other);
        CheckBadge(badge, 7, Frame.Dim, "the badge still blinks a day later");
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
        CheckBadge(badge, 1, Frame.Dim, "unknown foreground freezes even past six seconds");
        badge.Update(6520, Foreground.Other);
        CheckBadge(badge, 1, Frame.Dim, "validated background resumes the later dim phase");
        badge.Update(7020, Foreground.Other);
        CheckBadge(badge, 1, Frame.Bright, "validated background keeps alternating");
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
        CheckBadge(wrapping, 1, Frame.Dim, "a later dim frame survives wrap");
        wrapping.Update(unchecked(start + 6000), Foreground.Other);
        CheckBadge(wrapping, 1, Frame.Bright, "a later bright frame survives wrap");
        wrapping.Update(unchecked(start + 6500), Foreground.Other);
        CheckBadge(wrapping, 1, Frame.Dim, "continuous blink survives wrap beyond six seconds");
    }

    private static void CheckPopupLifetime()
    {
        var popup = new TrayAttention.PopupLifetime();
        Check(popup.Mask == 0, "popup starts empty");
        popup.Accept(0, 1);
        popup.Expire(3999);
        Check(popup.Mask == 1, "popup remains visible at 3999 ms");
        popup.Expire(4000);
        Check(popup.Mask == 0, "popup expires exactly at 4000 ms");

        popup.Accept(5000, 1);
        popup.Accept(5999, 2);
        popup.Accept(6000, 2);
        popup.Expire(9999);
        Check(popup.Mask == 3, "duplicate refreshes lifetime while categories merge only once");
        popup.Accept(10000, 4);
        Check(popup.Mask == 4, "arrival at expiry starts a fresh summary");
        popup.Reset();
        Check(popup.Mask == 0, "reset immediately clears the popup");

        const uint start = uint.MaxValue - 250;
        popup.Accept(start, 1);
        popup.Expire(unchecked(start + 3999));
        Check(popup.Mask == 1, "popup stays visible across tick wrap");
        popup.Expire(unchecked(start + 4000));
        Check(popup.Mask == 0, "popup expires across tick wrap");
    }

    private static void CheckPopupLayoutAndSummary()
    {
        Rectangle standard = new Rectangle(0, 0, 1920, 1040);
        Rectangle at100 = new Rectangle(1656, 974, 252, 54);
        Check(TrayAttention.PopupBounds(standard, 96) == at100, "96 DPI uses compact bottom-right bounds");
        Check(TrayAttention.PopupBounds(standard, 0) == at100, "missing DPI uses the 96 DPI bounds");
        Check(TrayAttention.PopupBounds(new Rectangle(-1600, -200, 1600, 900), 144) ==
            new Rectangle(-396, 601, 378, 81), "144 DPI bounds stay on a negative-coordinate monitor");
        Check(TrayAttention.PopupBounds(standard, 192) == new Rectangle(1392, 908, 504, 108),
            "192 DPI doubles the compact card and margin");
        Check(TrayAttention.PopupBounds(new Rectangle(20, 30, 20, 10), 192) ==
            new Rectangle(29, 34, 2, 2), "tiny work area clips without crossing its bounds");
        Check(TrayAttention.PopupBounds(Rectangle.Empty, 96).IsEmpty, "empty work area stays empty");
        Check(TrayAttention.CategoryText(0) == "", "empty mask has no text");
        Check(TrayAttention.CategoryText(1) == "收到审批请求", "approval text is fixed");
        Check(TrayAttention.CategoryText(2) == "收到提问", "question text is fixed");
        Check(TrayAttention.CategoryText(4) == "任务已结束", "completion text is fixed");
        Check(TrayAttention.CategoryText(7) == "收到审批请求、收到提问、任务已结束", "combined categories retain fixed order");
    }

    private static int Main()
    {
        CheckBurstAndRetrigger();
        CheckUnknownAndReset();
        CheckStaticAndWrap();
        Console.WriteLine("35 tray badge/frame checks passed");
        CheckPopupLifetime();
        CheckPopupLayoutAndSummary();
        Console.WriteLine("19 popup lifetime, layout and summary checks passed");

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
