using System;
using System.Collections.Generic;
using System.Reflection;

partial class Program
{
    static void TestAiHostCoop(Assembly asm, Type tActions)
    {
        var flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        var tModEntry = asm.GetType("BlindWhaleFarmer.ModEntry");
        var canFreeze = tModEntry?.GetMethod("CanFreezeTimeWhenThinking", flags);
        Check(canFreeze != null, "ModEntry.CanFreezeTimeWhenThinking 存在");
        if (canFreeze != null)
        {
            Check((bool)canFreeze.Invoke(null, new object[] { false, true, false }), "单人模式允许思考冻结时间");
            Check((bool)canFreeze.Invoke(null, new object[] { true, true, false }), "AI 当联机主机且无其他玩家在线时允许思考冻结时间");
            Check(!(bool)canFreeze.Invoke(null, new object[] { true, true, true }), "AI 当联机主机但有其他玩家在线时不冻结时间");
            Check(!(bool)canFreeze.Invoke(null, new object[] { true, false, false }), "农场工人客机不冻结时间");
        }

        var canPause = tModEntry?.GetMethod("CanIdlePause", flags);
        Check(canPause != null, "ModEntry.CanIdlePause 存在");
        if (canPause != null)
        {
            Check((bool)canPause.Invoke(null, new object[] { false, true, false }), "单人模式允许闲置暂停");
            Check((bool)canPause.Invoke(null, new object[] { true, true, false }), "AI 当联机主机且无其他玩家在线时允许闲置暂停");
            Check(!(bool)canPause.Invoke(null, new object[] { true, true, true }), "有其他玩家在线时不闲置暂停");
            Check(!(bool)canPause.Invoke(null, new object[] { true, false, false }), "农场工人客机不闲置暂停");
            Check(!(bool)canPause.Invoke(null, new object[] { false, true, true }), "其他玩家已上线时，即便联机标志尚未同步也不暂停");
        }

        // 普通 HTTP 先回复，之后客户端没再轮询。超时那帧动作仍忙，等它真正结束才暂停一次。
        var nextPause = tModEntry.GetMethod("NextMcpIdlePause", flags);
        bool armed = false;
        bool Pause(bool playing, bool busy, bool eligible = true)
        {
            var state = ((bool armed, bool pause))nextPause.Invoke(null, new object[] { armed, playing, eligible, busy });
            armed = state.armed;
            return state.pause;
        }
        Check(!Pause(true, true) && !Pause(false, true) && !Pause(false, true) && Pause(false, false) && !Pause(false, false),
            "MCP 超时跨过长动作，忙时不暂停，完成后仅暂停一次");
        Check(!Pause(false, true) && !Pause(false, false), "没收到 MCP 请求时，普通动作结束不自动暂停");
        Check(!Pause(true, true) && !Pause(false, true) && !Pause(true, false) && Pause(false, false),
            "等待暂停时客户端恢复活动，等下一次闲置再暂停");
        Check(!Pause(true, true) && !Pause(false, true) && !Pause(false, true, eligible: false) && !Pause(false, false),
            "接管、换档或其他玩家加入后，旧的待暂停请求作废");

        var diffPlayers = tActions.GetMethod("DiffOnlinePlayers", flags);
        Check(diffPlayers != null, "GameActions.DiffOnlinePlayers 存在");
        if (diffPlayers != null)
        {
            var prev = new Dictionary<long, string> { [101] = "小明" };
            var now = new Dictionary<long, string> { [101] = "小明", [202] = "小红" };
            var (joined, left) = ((List<string>, List<string>))diffPlayers.Invoke(null, new object[] { prev, now });
            Check(joined.Count == 1 && joined[0] == "小红" && left.Count == 0, "检测到新玩家加入：小红");

            var (joined2, left2) = ((List<string>, List<string>))diffPlayers.Invoke(null, new object[] { now, prev });
            Check(joined2.Count == 0 && left2.Count == 1 && left2[0] == "小红", "检测到玩家退出：小红");

            var (joined3, left3) = ((List<string>, List<string>))diffPlayers.Invoke(null, new object[] { prev, prev });
            Check(joined3.Count == 0 && left3.Count == 0, "在线名单未变时不误报");
        }

        var tMcp = asm.GetType("BlindWhaleFarmer.McpServer");
        var countCabins = tMcp?.GetMethod("CountCabinsInSaveXml", flags);
        Check(countCabins != null, "McpServer.CountCabinsInSaveXml 存在");
        if (countCabins != null)
        {
            Check((int)countCabins.Invoke(null, new object[] { "<SaveGame><buildings><Building><buildingType>Greenhouse</buildingType></Building></buildings></SaveGame>" }) == 0, "无小屋存档返回 0");
            Check((int)countCabins.Invoke(null, new object[] { "<Building><buildingType>Cabin</buildingType></Building><Building><buildingType>Cabin</buildingType></Building>" }) == 2, "有 2 间小屋存档返回 2");
        }

        var restRefusal = tActions.GetMethod("RestRefusal", flags);
        if (restRefusal != null)
        {
            string soloHost = (string)restRefusal.Invoke(null, new object[] { false, 1200, 50f, 270, 100, 100 });
            Check(soloHost != null && soloHost.Contains("单人躺床不回体力"), "AI 当主机且无人在线时 rest 走单人拒绝提示");
            string withPeer = (string)restRefusal.Invoke(null, new object[] { true, 1200, 50f, 270, 100, 100 });
            Check(withPeer == null, "有其他玩家在线时允许 rest 躺床回体力");
        }
    }
}
