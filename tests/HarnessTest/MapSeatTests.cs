using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;

partial class Program
{
    static void TestMapSeat(Assembly asm, Type tActions)
    {
        var tObs = asm.GetType("BlindWhaleFarmer.Observer");
        Check(tObs != null, "Observer 类型存在");

        var mLabel = tObs.GetMethod("MapSeatLabel", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mPos = tObs.GetMethod("FormatPlayerPositionLine", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mSummary = tActions.GetMethod("FormatMapSeatsSummary", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mFail = tActions.GetMethod("DescribeSeatSitFailure", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(mLabel != null && mPos != null && mSummary != null && mFail != null,
            "MapSeat 纯函数 MapSeatLabel / FormatPlayerPositionLine / FormatMapSeatsSummary / DescribeSeatSitFailure 存在");

        string Label(string t) => (string)mLabel.Invoke(null, new object[] { t });
        Check(Label("chair") == "椅子" && Label("highback_chair") == "椅子" && Label("bathchair") == "椅子" && Label("ccdesk") == "椅子",
            "chair/highback_chair/bathchair/ccdesk 归为椅子");
        Check(Label("stool") == "凳子" && Label("stool_tall") == "凳子",
            "stool* 归为凳子");
        Check(Label("bench") == "长椅" && Label("summitbench") == "长椅" && Label("picnic") == "长椅",
            "bench/picnic 归为长椅");
        Check(Label("swings") == "秋千" && Label("playground") == "游乐设施座位",
            "秋千和游乐设施座位正确命名");
        Check(Label(null) == "椅子" && Label("") == "椅子" && Label("custom 0.5 0 1") == "椅子",
            "空值或自定义座位默认归为椅子");

        string posStand = (string)mPos.Invoke(null, new object[] { new Point(12, 18), 2, false });
        string posSit = (string)mPos.Invoke(null, new object[] { new Point(12, 18), 2, true });
        Check(posStand.StartsWith("你站在 (12,18)"), "站立时位置行保持“你站在”：" + posStand);
        Check(posSit.StartsWith("你正坐在 (12,18)") && posSit.Contains("起身"), "坐下时位置行明确提示正在坐着与起身方式：" + posSit);

        string emptySummary = (string)mSummary.Invoke(null, new object[] { Array.Empty<(string, Point)>() });
        Check(emptySummary == null, "没有地图座位时 FormatMapSeatsSummary 返回 null");

        var saloonSeats = new (string, Point)[]
        {
            ("chair", new Point(10, 18)),
            ("chair", new Point(11, 18)),
            ("stool", new Point(14, 20)),
        };
        string summary = (string)mSummary.Invoke(null, new object[] { saloonSeats });
        Check(summary != null && summary.Contains("地图自带座位") && summary.Contains("椅子 (10,18)、(11,18)") && summary.Contains("凳子 (14,20)"),
            "酒吧椅子和凳子汇总清晰：" + summary);

        string FailReason(bool blocked, bool full, bool horse, bool swim)
            => (string)mFail.Invoke(null, new object[] { blocked, full, horse, swim });
        Check(FailReason(true, false, false, false).Contains("村民挡住"), "被 NPC 挡住提示明确");
        Check(FailReason(false, true, false, false).Contains("坐满"), "座位已满提示明确");
        Check(FailReason(false, false, true, false).Contains("骑马"), "骑马时提示明确");
        Check(FailReason(false, false, false, true).Contains("游泳"), "游泳时提示明确");
        Check(FailReason(false, false, false, false).Contains("太远"), "其他原因（斜角距离过远等）提示明确");
    }
}
