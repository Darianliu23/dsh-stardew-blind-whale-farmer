using System;
using System.Reflection;
using Microsoft.Xna.Framework;

partial class Program
{
    static void TestMineDwarfPathfinding(Assembly asm, Type tActions)
    {
        var flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        var isBoulder = tActions.GetMethod("IsMineDwarfBoulder", flags, null, new[] { typeof(bool), typeof(bool), typeof(string), typeof(string) }, null);
        Check(isBoulder != null, "GameActions.IsMineDwarfBoulder 存在");
        if (isBoulder != null)
        {
            Check((bool)isBoulder.Invoke(null, new object[] { true, true, "78", "Boulder" }), "Mine 里的 (BC)78 Boulder 被识别为矮人巨石");
            Check((bool)isBoulder.Invoke(null, new object[] { true, true, "999", "Dwarf Boulder" }), "Mine 里名称含 Boulder 的 bigCraftable 被识别");
            Check(!(bool)isBoulder.Invoke(null, new object[] { true, false, "78", "Cave Carrot" }), "普通洞穴萝卜 (O)78 不是矮人巨石");
            Check(!(bool)isBoulder.Invoke(null, new object[] { false, true, "78", "Boulder" }), "非 Mine 入口地图里的物体不算矿洞矮人巨石");
            Check(!(bool)isBoulder.Invoke(null, new object[] { true, true, "12", "Keg" }), "矿洞入口里的普通机器（如小桶）不是矮人巨石");
        }

        var canBreak = tActions.GetMethod("CanBreakMineDwarfBoulder", flags);
        Check(canBreak != null, "GameActions.CanBreakMineDwarfBoulder 存在");
        if (canBreak != null)
        {
            Check(!(bool)canBreak.Invoke(null, new object[] { -1 }), "无镐子敲不动矿洞矮人巨石");
            Check(!(bool)canBreak.Invoke(null, new object[] { 0 }), "普通镐子敲不动矿洞矮人巨石");
            Check(!(bool)canBreak.Invoke(null, new object[] { 1 }), "铜镐敲不动矿洞矮人巨石");
            Check((bool)canBreak.Invoke(null, new object[] { 2 }), "钢镐可敲开矿洞矮人巨石");
            Check((bool)canBreak.Invoke(null, new object[] { 3 }), "金镐可敲开矿洞矮人巨石");
            Check((bool)canBreak.Invoke(null, new object[] { 4 }), "铱镐可敲开矿洞矮人巨石");
        }

        var boulderReason = tActions.GetMethod("MineDwarfBoulderBlockedReason", flags);
        Check(boulderReason != null, "GameActions.MineDwarfBoulderBlockedReason 存在");
        if (boulderReason != null)
        {
            var pt = new Point(27, 8);
            string rSteel = (string)boulderReason.Invoke(null, new object[] { pt, 2, false });
            Check(rSteel.Contains("(27,8)") && rSteel.Contains("use_tool tool=pickaxe"), "有钢镐时提示可用镐子敲开巨石");
            string rBomb = (string)boulderReason.Invoke(null, new object[] { pt, 1, true });
            Check(rBomb.Contains("use_bomb x=26 y=8"), "无钢镐但有炸弹时提示对 (26,8) 使用炸弹");
            string rCopper = (string)boulderReason.Invoke(null, new object[] { pt, 1, false });
            Check(rCopper.Contains("铜镐") && rCopper.Contains("钢镐") && rCopper.Contains("炸弹"), "铜镐且无炸弹时明确提示升级钢镐或带炸弹");
            string rNone = (string)boulderReason.Invoke(null, new object[] { pt, -1, false });
            Check(rNone.Contains("没有镐子"), "无镐子且无炸弹时提示背包里没有镐子");
        }

        var tExits = asm.GetType("BlindWhaleFarmer.Exits");
        var mineBlocked = tExits?.GetMethod("MineBlockedReason", flags);
        Check(mineBlocked != null, "Exits.MineBlockedReason 存在");
        if (mineBlocked != null)
        {
            string blocked = (string)mineBlocked.Invoke(null, new object[] { "Mine", true });
            Check(blocked != null && blocked.Contains("山体滑坡") && blocked.Contains("第 5 天"), "春 5 日前滑坡未清开时给出矿洞未解锁提示");
            Check(mineBlocked.Invoke(null, new object[] { "Mine", false }) == null, "滑坡清开后不再拦截 Mine");
            Check(mineBlocked.Invoke(null, new object[] { "Mountain", true }) == null, "非 Mine 目标不触发 MineBlockedReason");
        }

        var areaMatch = tExits?.GetMethod("IsTargetAreaMatch", flags);
        Check(areaMatch != null, "Exits.IsTargetAreaMatch 存在");
        if (areaMatch != null)
        {
            Check((bool)areaMatch.Invoke(null, new object[] { 1, 1 }), "目标区域一致时放行");
            Check(!(bool)areaMatch.Invoke(null, new object[] { 2, 1 }), "落点区域与目标格所在区域不一致时拦截（如采石场矿洞口 vs 矮人主矿洞口）");
            Check((bool)areaMatch.Invoke(null, new object[] { 0, 1 }), "落点未分块(0)时放行");
            Check((bool)areaMatch.Invoke(null, new object[] { 2, 0 }), "未指定目标区域(0)时放行");
        }
    }
}
