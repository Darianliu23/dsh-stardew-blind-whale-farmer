using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;
using StardewValley;

partial class Program
{
    static void TestMountRingBuff(Assembly asm, Type tActions)
    {
        TestPathfinderMountAndPet(asm);
        TestGearCombinedAndManual(tActions);
        TestObserverBuffsAndMcpSize(asm);
    }

    static void TestPathfinderMountAndPet(Assembly asm)
    {
        var tPath = asm.GetType("BlindWhaleFarmer.Pathfinder");
        Check(tPath != null, "Pathfinder 类型存在");

        var mTileBox = tPath.GetMethod("TileBox", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mTilesInter = tPath.GetMethod("TilesIntersectingBoxes", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mFindCore = tPath.GetMethod("FindPathCore", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(mTileBox != null && mTilesInter != null && mFindCore != null, "Pathfinder 纯函数 TileBox/TilesIntersectingBoxes/FindPathCore 存在");

        var footBox = (Rectangle)mTileBox.Invoke(null, new object[] { 5, 5, 32, false });
        var horseBox = (Rectangle)mTileBox.Invoke(null, new object[] { 5, 5, 32, true });
        Check(footBox.Width == 48 && footBox.Right <= 6 * 64, $"步行碰撞箱宽 48 不越格：{footBox}");
        Check(horseBox.Width == 96 && horseBox.Right > 6 * 64, $"骑马碰撞箱宽 96 会探入右侧格 (x+1)：{horseBox}");

        // 停在 (5,5) 的马/宠物（宽 96px）应覆盖 (5,5) 和 (6,5) 两格
        var parkedHorseBox = new Rectangle(5 * 64 + 8, 5 * 64 + 16, 96, 32);
        var occupied = (HashSet<Point>)mTilesInter.Invoke(null, new object[] { new[] { parkedHorseBox }, 20, 20, false, 32 });
        Check(occupied.Contains(new Point(5, 5)) && occupied.Contains(new Point(6, 5)) && !occupied.Contains(new Point(4, 5)),
            $"停着的马 96px 碰撞箱映射到 (5,5) 和 (6,5)：[{string.Join(",", occupied)}]");

        // 1) 空地中间有马/宠物软惩罚：寻路应绕开
        Func<Point, int> openGrid = p => (p.X >= 0 && p.X < 15 && p.Y >= 0 && p.Y < 10) ? 1 : 0;
        var penalties = new Dictionary<Point, int>
        {
            [new Point(5, 5)] = 10,
            [new Point(6, 5)] = 10,
        };
        var detourPath = (List<Point>)mFindCore.Invoke(null, new object[]
        {
            new Point(3, 5), new[] { new Point(8, 5) }, openGrid, penalties, 1000, 4
        });
        Check(detourPath != null && !detourPath.Contains(new Point(5, 5)) && !detourPath.Contains(new Point(6, 5)),
            "空地上寻路绕开停着的马/宠物");

        // 2) 1 格宽窄路被马/宠物完全堵住：不应返回 null 卡死，应允许挤过去
        Func<Point, int> narrowCorridor = p => (p.Y == 5 && p.X >= 3 && p.X <= 8) ? 1 : 0;
        var squeezePath = (List<Point>)mFindCore.Invoke(null, new object[]
        {
            new Point(3, 5), new[] { new Point(8, 5) }, narrowCorridor, penalties, 1000, 4
        });
        Check(squeezePath != null && squeezePath[^1] == new Point(8, 5) && squeezePath.Contains(new Point(5, 5)),
            "窄路被马/宠物堵住时仍能规划挤过去的路径，不会无路可走");

        // 3) 骑马走向“步行可站但骑马碰撞箱压到右侧建筑不可站”的目标格：应先下马走目标格本身，不退到旁边格
        var mShouldDismount = tPath.GetMethod("ShouldDismountForTarget", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mIsPassable = tPath.GetMethod("IsPassable", BindingFlags.Static | BindingFlags.Public,
            null, new[] { typeof(GameLocation), typeof(int), typeof(int), typeof(bool?) }, null);
        Check(mShouldDismount != null && mIsPassable != null,
            "Pathfinder.ShouldDismountForTarget 与 IsPassable(loc,x,y,ridingHorse?) 存在");

        bool ShouldDismount(bool riding, bool onHorse, bool onFoot) =>
            (bool)mShouldDismount.Invoke(null, new object[] { riding, onHorse, onFoot });

        // 模拟紧贴建筑左侧的一格 (58,13)，建筑在 (59,13)
        var rightBuilding = new Rectangle(59 * 64, 13 * 64, 64, 64);
        bool footOk = !((Rectangle)mTileBox.Invoke(null, new object[] { 58, 13, 32, false })).Intersects(rightBuilding);
        bool horseOk = !((Rectangle)mTileBox.Invoke(null, new object[] { 58, 13, 32, true })).Intersects(rightBuilding);
        Check(footOk && !horseOk, "建筑左侧格 (58,13)：步行碰撞箱不碰撞、骑马 96px 碰撞箱碰撞");
        Check(ShouldDismount(true, horseOk, footOk), "骑马去步行可站但骑马不可站的格 → 应先下马");
        Check(!ShouldDismount(true, true, true), "骑马去骑马也可站的格 → 保持骑马不下马");
        Check(!ShouldDismount(true, false, false), "骑马去步行也不可站的障碍格 → 不因目标格本身提前下马");
        Check(!ShouldDismount(false, false, true), "未骑马时 → 不触发下马");
    }

    static void TestGearCombinedAndManual(Type tActions)
    {
        var mCombined = tActions.GetMethod("ComputeCombinedRingScore", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mChoose = tActions.GetMethod("ChooseAutoEquipRingSlot", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mBoots = tActions.GetMethod("ShouldAutoEquipBoots", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mSync = tActions.GetMethod("UpdateManualFlagOnSync", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var tEval = tActions.GetNestedType("RingEval", BindingFlags.NonPublic | BindingFlags.Public);
        var tSlot = tActions.GetNestedType("RingSlotState", BindingFlags.NonPublic | BindingFlags.Public);
        Check(mCombined != null && mChoose != null && mBoots != null && mSync != null && tEval != null && tSlot != null,
            "GameActions 戒指/鞋子纯函数全部存在");

        int CombinedScore(int fallback, params int[] parts) =>
            (int)mCombined.Invoke(null, new object[] { fallback, parts });
        Check(CombinedScore(500, 1000, 750) == 1750, "合成戒指分值按两枚组成戒指累加（1000+750=1750）");
        Check(CombinedScore(500) == 500, "合成戒指无子戒指时退回自身售价 500");

        object Eval(int score, bool combined) => Activator.CreateInstance(tEval, score, combined);
        object Slot(bool has, int score, bool combined, bool manual) => Activator.CreateInstance(tSlot, has, score, combined, manual);
        int Choose(object cand, object left, object right) => (int)mChoose.Invoke(null, new object[] { cand, left, right });

        // 1) 空位优先戴上（含背包里的合成戒指）
        Check(Choose(Eval(1500, true), Slot(false, -1, false, false), Slot(false, -1, false, false)) == 0,
            "左手空位时戴上背包里的合成戒指");
        Check(Choose(Eval(1500, true), Slot(true, 1000, false, false), Slot(false, -1, false, false)) == 1,
            "右手空位时戴上背包里的合成戒指");

        // 2) 背包里有合成戒指，身上是普通戒指：替换分值低的那只
        Check(Choose(Eval(1500, true), Slot(true, 1000, false, false), Slot(true, 500, false, false)) == 1,
            "背包里的合成戒指替换身上分值较低的普通戒指");

        // 3) 身上戴着合成戒指（即便组合分值低），背包里售价更高的普通戒指不能顶掉它
        Check(Choose(Eval(2000, false), Slot(true, 600, true, false), Slot(true, 600, true, false)) == -1,
            "普通戒指不会顶掉身上的合成戒指（即使普通戒指售价更高）");

        // 4) 玩家主动戴上的普通戒指，不会被自动换掉
        Check(Choose(Eval(2000, false), Slot(true, 300, false, true), Slot(true, 300, false, true)) == -1,
            "两只手都是玩家主动戴上的戒指，自动换装不会顶掉");
        Check(Choose(Eval(2000, false), Slot(true, 300, false, true), Slot(true, 800, false, false)) == 1,
            "左手主动戴着低价戒指、右手自动戴着普通戒指：只换右手，不动左手");

        // 5) 背包里更强的合成戒指可以替换自动戴上的较弱合成戒指，但不替换主动戴上的
        Check(Choose(Eval(2000, true), Slot(true, 1200, true, false), Slot(true, 1500, true, false)) == 0,
            "更强的合成戒指可替换自动戴上的较弱合成戒指");
        Check(Choose(Eval(2000, true), Slot(true, 1200, true, true), Slot(true, 1500, true, true)) == -1,
            "主动戴上的合成戒指不会被背包里另一枚合成戒指顶掉");

        // 6) 鞋子同样尊重主动穿戴
        bool Boots(int cand, bool has, int cur, bool manual) => (bool)mBoots.Invoke(null, new object[] { cand, has, cur, manual });
        Check(Boots(5, false, -1, false), "光脚时自动穿鞋");
        Check(Boots(10, true, 5, false), "自动穿的旧鞋可升级成更好的鞋");
        Check(!Boots(10, true, 5, true), "玩家主动穿的鞋子不会被自动换掉");

        // 7) 主动穿戴状态同步转换
        bool Sync(bool wasManual, bool changed, bool isNull) => (bool)mSync.Invoke(null, new object[] { wasManual, changed, isNull });
        Check(Sync(false, true, false), "AutoEquip 之外槽位变成新装备 -> 记为主动穿戴");
        Check(Sync(true, false, false), "未变化时保持主动穿戴标记（跨换天/读档）");
        Check(!Sync(true, true, true), "玩家把装备脱空 -> 清除主动穿戴标记");
    }

    static void TestObserverBuffsAndMcpSize(Assembly asm)
    {
        var tObs = asm.GetType("BlindWhaleFarmer.Observer");
        var tSnap = tObs.GetNestedType("ActiveBuffSnapshot", BindingFlags.NonPublic | BindingFlags.Public);
        var mFmt = tObs.GetMethod("FormatActiveBuffsLine", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mDur = tObs.GetMethod("FormatBuffDuration", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(tSnap != null && mFmt != null && mDur != null, "Observer buff 格式化纯函数存在");

        // 1) 时长格式化（按游戏时间：每 7000ms = 10 游戏分钟，跨过 26:00 显示“到今晚结束”）
        Check((string)mDur.Invoke(null, new object[] { Buff.ENDLESS, 1000, 7000 }) == "持续整天", "ENDLESS(-2) 格式化为持续整天");
        Check((string)mDur.Invoke(null, new object[] { 336000, 610, 7000 }) == "到 14:10", "336000ms @ 06:10 -> 到 14:10（480 游戏分钟）");
        Check((string)mDur.Invoke(null, new object[] { 120000, 610, 7000 }) == "到 09:01", "120000ms @ 06:10 -> 到 09:01（171 游戏分钟）");
        Check((string)mDur.Invoke(null, new object[] { 336000, 2000, 7000 }) == "到今晚结束", "336000ms @ 20:00 跨过 26:00 -> 到今晚结束");

        // 2) 没有 buff 且不疲惫 -> 返回 null（不占字数）
        var emptyList = Array.CreateInstance(tSnap, 0);
        Check(mFmt.Invoke(null, new object[] { emptyList, false, 610, 7000 }) == null, "无 buff 且不疲惫时返回 null（不输出该段）");

        object MakeSnap(string id, string displayName, string displaySource, string source, string desc, int ms,
            float mining = 0f, float speed = 0f, float defense = 0f, float magnetic = 0f)
        {
            return Activator.CreateInstance(tSnap,
                id, displayName, displaySource, source, desc, ms,
                0f, mining, 0f, 0f, 0f, 0f, speed, defense, 0f, 0f, 0f, 0f, magnetic,
                0f, 0f, 0f, 0f, 0f);
        }

        // 3) 矿工特供 + 中毒/反胃 + 减速 + 疲惫（疲惫只写“疲惫”不重复体力行说明）
        var arr = Array.CreateInstance(tSnap, 3);
        arr.SetValue(MakeSnap("food", "食物", "矿工特供", "Miner's Treat", "", 336000, mining: 3f, magnetic: 32f), 0);
        arr.SetValue(MakeSnap(Buff.nauseous, "反胃", null, null, "无法食用任何食物。", 120000), 1);
        arr.SetValue(MakeSnap(Buff.slimed, "减速", null, null, "", 14000, speed: -4f), 2);
        string line = (string)mFmt.Invoke(null, new object[] { arr, true, 610, 7000 });
        Check(line != null
            && line.Contains("不计入技能等级")
            && line.Contains("矿工特供（采矿 +3、磁力 +32，到 14:10）")
            && line.Contains("反胃（无法食用任何食物。，到 09:01）")
            && line.Contains("减速（速度 -4，到 06:30）")
            && line.EndsWith("；疲惫")
            && !line.Contains("筋疲力尽"),
            "buff/debuff 行格式正确：" + line);

        // 4) SectionAliases 支持 buff/buffs/debuff/增益 映射到 基本状态
        var tMcp = asm.GetType("BlindWhaleFarmer.McpServer");
        var fAliases = tMcp.GetField("SectionAliases", BindingFlags.Static | BindingFlags.NonPublic);
        var aliases = (Dictionary<string, string>)fAliases.GetValue(null);
        Check(aliases.TryGetValue("buff", out var b1) && b1 == "基本状态"
            && aliases.TryGetValue("buffs", out var b2) && b2 == "基本状态"
            && aliases.TryGetValue("debuff", out var b3) && b3 == "基本状态"
            && aliases.TryGetValue("增益", out var b4) && b4 == "基本状态",
            "SectionAliases 将 buff/buffs/debuff/增益 映射到 基本状态");

        // 5) MCP instructions 总字节数不超过 32768
        var tAgent = asm.GetType("BlindWhaleFarmer.Agent");
        var tGuide = asm.GetType("BlindWhaleFarmer.Guide");
        string rules = (string)tAgent.GetField("Rules", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
        string guide = (string)tGuide.GetProperty("Text", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
        string mcpNotes = (string)tMcp.GetField("McpNotes", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var mSafe = tMcp.GetMethod("BuildSafeInstructions", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
            null, new[] { typeof(string), typeof(string), typeof(string) }, null);
        var res = mSafe.Invoke(null, new object[] { rules, guide, mcpNotes });
        int origBytes = (int)res.GetType().GetField("Item3").GetValue(res);
        bool truncated = (bool)res.GetType().GetField("Item2").GetValue(res);
        Check(!truncated && origBytes <= 32768, $"MCP instructions 总长未超限：{origBytes} <= 32768 字节");
    }
}
