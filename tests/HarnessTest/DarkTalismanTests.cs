using System;
using System.Reflection;
using Microsoft.Xna.Framework;

partial class Program
{
    static void TestDarkTalismanQuestLine(Assembly asm, Type tActions)
    {
        var tExits = asm.GetType("BlindWhaleFarmer.Exits");
        var tExitKind = asm.GetType("BlindWhaleFarmer.ExitKind");
        var tObserver = asm.GetType("BlindWhaleFarmer.Observer");

        // 1. 下水道魔法封印：Sewer -> BugLand 出口可用性与拦截提示
        var mBugLandOk = tExits.GetMethod("IsSewerToBugLandUnlocked", BindingFlags.NonPublic | BindingFlags.Static);
        Check(mBugLandOk != null, "Exits.IsSewerToBugLandUnlocked 存在");
        bool BugLandOk(string from, string target, bool unsealed)
            => (bool)mBugLandOk.Invoke(null, new object[] { from, target, unsealed });

        Check(!BugLandOk("Sewer", "BugLand", false), "未拿到 krobusUnseal 时，Sewer→BugLand 出口不可用");
        Check(BugLandOk("Sewer", "BugLand", true), "拿到 krobusUnseal 后，Sewer→BugLand 出口可用");
        Check(BugLandOk("Sewer", "Town", false), "未解封不影响 Sewer→Town 出口");
        Check(BugLandOk("BugLand", "Sewer", false), "未解封不影响 BugLand→Sewer 出口");
        Check(BugLandOk("Town", "Sewer", false), "未解封不影响 Town→Sewer 出口");

        var mBugLandReason = tExits.GetMethod("BugLandBlockedReason", BindingFlags.NonPublic | BindingFlags.Static);
        Check(mBugLandReason != null, "Exits.BugLandBlockedReason 存在");
        string BugLandReason(string target, bool unsealed, bool hasQuest28, bool hasRustyKey)
            => (string)mBugLandReason.Invoke(null, new object[] { target, unsealed, hasQuest28, hasRustyKey });

        string rNoQuest = BugLandReason("BugLand", false, false, true);
        Check(rNoQuest != null && rNoQuest.Contains("科罗布斯") && rNoQuest.Contains("Sewer") && rNoQuest.Contains("再说一次"),
            "未解封去 BugLand 给出找科罗布斯说话的明确提示：" + Shorten(rNoQuest ?? ""));
        string rHasQuest = BugLandReason("BugLand", false, true, true);
        Check(rHasQuest != null && rHasQuest.Contains("科罗布斯") && rHasQuest.Contains("Sewer"),
            "已接任务 28 但未解封去 BugLand 给出解封提示：" + Shorten(rHasQuest ?? ""));
        string rNoKey = BugLandReason("BugLand", false, false, false);
        Check(rNoKey != null && rNoKey.Contains("生锈的钥匙") && rNoKey.Contains("科罗布斯"),
            "无生锈钥匙且未解封去 BugLand 同时提示钥匙与科罗布斯：" + Shorten(rNoKey ?? ""));
        Check(BugLandReason("BugLand", true, false, true) == null, "已解封时 BugLand 不拦截");
        Check(BugLandReason("Sewer", false, false, true) == null, "目标不是 BugLand 时不拦截");

        // 2. 第一次用生锈钥匙开井盖判断
        var mFirstSewer = tActions.GetMethod("IsFirstTimeSewerUnlock", BindingFlags.NonPublic | BindingFlags.Static);
        Check(mFirstSewer != null, "GameActions.IsFirstTimeSewerUnlock 存在");
        object doorKind = Enum.Parse(tExitKind, "Door");
        object warpKind = Enum.Parse(tExitKind, "Warp");
        bool FirstSewer(object kind, string target, bool before, bool after)
            => (bool)mFirstSewer.Invoke(null, new object[] { kind, target, before, after });

        Check(FirstSewer(doorKind, "Sewer", false, true), "门类 Sewer 出口触发前无 OpenedSewer、触发后有 → 判定为第一次开井盖");
        Check(!FirstSewer(doorKind, "Sewer", true, true), "已有 OpenedSewer 时不算第一次开井盖");
        Check(!FirstSewer(doorKind, "Sewer", false, false), "触发后仍无 OpenedSewer（没钥匙）时不算第一次开井盖");
        Check(!FirstSewer(doorKind, "SeedShop", false, true), "其他门类出口不触发第一次开井盖重试");
        Check(!FirstSewer(warpKind, "Sewer", false, true), "非门类出口不触发第一次开井盖重试");

        // 3. 铁路女巫雕像提示条件
        var mStatueHint = tObserver.GetMethod("FormatWitchStatueHint", BindingFlags.NonPublic | BindingFlags.Static);
        Check(mStatueHint != null, "Observer.FormatWitchStatueHint 存在");
        string StatueHint(bool hasTalisman, bool gone, Point? tile)
            => (string)mStatueHint.Invoke(null, new object[] { hasTalisman, gone, tile });

        string hint = StatueHint(true, false, new Point(54, 35));
        Check(hint != null && hint.Contains("Railroad") && hint.Contains("(54,35)") && hint.Contains("interact"),
            "有暗黑护身符且雕像还在且找到坐标时给出提示：" + Shorten(hint ?? ""));
        Check(StatueHint(false, false, new Point(54, 35)) == null, "没有暗黑护身符时不提示女巫雕像");
        Check(StatueHint(true, true, new Point(54, 35)) == null, "雕像已消失时不提示女巫雕像");
        Check(StatueHint(true, false, null) == null, "地图上找不到 tile 287 时不提示女巫雕像");
    }
}
