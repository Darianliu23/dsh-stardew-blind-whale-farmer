using System;
using System.Reflection;

partial class Program
{
    static void TestRest(Type tActions, System.Text.Json.Nodes.JsonArray schema)
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Static;
        var refusal = tActions.GetMethod("RestRefusal", flags);
        var plan = tActions.GetMethod("RestPlan", flags);
        var text = tActions.GetMethod("RestResultText", flags);
        var hint = tActions.GetMethod("RestHintText", flags);

        string Refuse(bool mp, int time, float st, int maxSt, int hp, int maxHp) =>
            (string)refusal.Invoke(null, new object[] { mp, time, st, maxSt, hp, maxHp });
        (int target, int minutes, int estimate) Plan(int? stArg, int? minArg, float st, int maxSt, int hp, int maxHp, int time) =>
            ((int, int, int))plan.Invoke(null, new object[] { stArg, minArg, st, maxSt, hp, maxHp, time, 700 });
        string Text(string reason, int t0, int t1, float s0, float s1, int maxS, int h0, int h1, int maxH, bool inBed) =>
            (string)text.Invoke(null, new object[] { reason, t0, t1, s0, s1, maxS, h0, h1, maxH, inBed });
        string Hint(bool mp, float st, int maxSt, int time) => (string)hint.Invoke(null, new object[] { mp, st, maxSt, time });

        // 能不能歇
        string single = Refuse(false, 1400, 10, 270, 100, 100);
        Check(single != null && single.Contains("单人躺床不回体力"), "rest 单人直接拒绝：" + single);
        Check(Refuse(true, 1400, 10, 270, 100, 100) == null, "rest 联机体力低可以歇");
        Check(Refuse(true, 1400, 270, 270, 60, 100) == null, "rest 体力满但生命不满也可以歇");
        string full = Refuse(true, 1400, 270, 270, 100, 100);
        Check(full != null && full.Contains("都是满的"), "rest 体力生命都满不用歇：" + full);
        string late = Refuse(true, 2500, 10, 270, 100, 100);
        Check(late != null && late.Contains("sleep"), "rest 1:00 以后让去 sleep：" + late);
        Check(Refuse(true, 2450, 10, 270, 100, 100) == null, "rest 0:50 还能歇");

        // 要歇多久：每游戏分钟 700ms，0.5 秒 +1 → 每分钟 1.4 点
        var p1 = Plan(null, null, 130, 270, 100, 100, 1400);
        Check(p1.target == 270 && p1.estimate == 100 && p1.minutes == 110, $"rest 默认歇满：target={p1.target} est={p1.estimate} min={p1.minutes}");
        var p2 = Plan(200, null, 130, 270, 100, 100, 1400);
        Check(p2.target == 200 && p2.estimate == 50 && p2.minutes == 60, $"rest 指定体力 200：target={p2.target} est={p2.estimate} min={p2.minutes}");
        var p3 = Plan(500, 30, 130, 270, 100, 100, 1400);
        Check(p3.target == 270 && p3.minutes == 30, $"rest 体力超上限按满值、minutes=30：target={p3.target} min={p3.minutes}");
        var p4 = Plan(50, 5, 130, 270, 100, 100, 1400);
        Check(p4.target == 131 && p4.minutes == 10, $"rest 目标低于当前按当前+1、minutes 至少 10：target={p4.target} min={p4.minutes}");
        var p5 = Plan(null, 999, 0, 270, 100, 100, 1000);
        Check(p5.minutes == 240, $"rest minutes 最多 240：{p5.minutes}");
        var p6 = Plan(null, null, 0, 270, 100, 100, 2400);
        Check(p6.minutes == 60, $"rest 不歇过 1:00（24:00 开始最多 60 分钟）：{p6.minutes}");
        var p7 = Plan(null, null, 270, 270, 40, 100, 1400);
        Check(p7.target == 270 && p7.estimate == 43, $"rest 体力满只缺生命按生命估算：target={p7.target} est={p7.estimate}");
        var p8 = Plan(null, null, -10, 270, 100, 100, 1400);
        Check(p8.target == 270 && p8.estimate == 200, $"rest 筋疲力尽（负体力）也能算：est={p8.estimate}");

        // 返回文字
        string done = Text("体力歇到 200 了，起来了", 1400, 1450, 130.4f, 200f, 270, 60, 100, 100, false);
        Check(done.Contains("歇了 50 分钟") && done.Contains("14:00 → 14:50") && done.Contains("体力 130 → 200/270")
            && done.Contains("生命 60 → 100/100") && done.Contains("现在 14:50") && done.Contains("已经起床"), "rest 结果文字：" + done);
        string chat = Text("有人说话了", 2330, 2440, 10, 120, 270, 100, 100, 100, true);
        Check(chat.Contains("1 小时 10 分") && chat.Contains("00:40(次日)") && chat.Contains("还躺在床上"), "rest 跨 24 点、仍在床上：" + chat);

        // get_state 提示
        Check(Hint(true, 50, 270, 1400)?.Contains("rest") == true, "rest 联机体力低时提示");
        Check(Hint(false, 50, 270, 1400) == null, "rest 单人不提示");
        Check(Hint(true, 200, 270, 1400) == null, "rest 体力不低不提示");
        Check(Hint(true, 50, 270, 2500) == null, "rest 1:00 以后不提示");

        // 工具 schema
        System.Text.Json.Nodes.JsonNode fn = null;
        foreach (var t in schema)
            if (t["function"]["name"].GetValue<string>() == "rest")
                fn = t["function"];
        Check(fn != null && fn["parameters"]["properties"]["stamina"] != null && fn["parameters"]["properties"]["minutes"] != null
            && fn["description"].GetValue<string>().Contains("联机") && fn["description"].GetValue<string>().Contains("say"),
            "rest 工具 schema：stamina/minutes 可选，说明写了只在联机、先 say");

        // 联机 sleep 自动转躺床回体力（22:00 前、别人没睡、体力 < 80%、未传 force）
        var shouldRest = tActions.GetMethod("ShouldRestInsteadOfSleep", flags);
        var defaultTarget = tActions.GetMethod("DefaultSleepRestTarget", flags);
        bool Should(bool mp, bool force, int time, float st, int maxSt, bool otherInBed) =>
            (bool)shouldRest.Invoke(null, new object[] { mp, force, time, st, maxSt, otherInBed });

        Check(Should(true, false, 1500, 30, 270, false), "联机 15:00、别人没睡、体力低 → 自动先躺床回体力");
        Check(Should(true, false, 2150, 200, 270, false), "联机 21:50、体力低于 80%(216) → 自动先躺床回体力");
        Check(!Should(false, false, 1500, 30, 270, false), "单机不受影响，不转 rest");
        Check(!Should(true, true, 1500, 30, 270, false), "传 force=true 直接睡觉，不转 rest");
        Check(!Should(true, false, 2200, 30, 270, false), "22:00 及以后正常睡觉，不转 rest");
        Check(!Should(true, false, 1500, 30, 270, true), "其他玩家已经上床时正常睡觉，不转 rest");
        Check(!Should(true, false, 1500, 220, 270, false), "体力已经 >= 80% 时不转 rest");
        int t80 = (int)defaultTarget.Invoke(null, new object[] { 270 });
        Check(t80 == 216, $"自动转 rest 默认目标体力为 80%（270 -> 216）：{t80}");
    }
}
