using System;
using System.Collections.Generic;
using System.Reflection;
using StardewValley.GameData;

partial class Program
{
    static void TestSlayerRewardCollected(Type tActions)
    {
        var m = tActions.GetMethod(
            "HasCollectedSlayerReward",
            BindingFlags.NonPublic | BindingFlags.Static,
            null,
            new[] { typeof(string), typeof(MonsterSlayerQuestData), typeof(Func<string, bool>), typeof(Func<string, bool>) },
            null);
        Check(m != null, "GameActions.HasCollectedSlayerReward 重载存在");

        bool Collected(string id, MonsterSlayerQuestData goal, HashSet<string> received, HashSet<string> pending = null)
        {
            Func<string, bool> hasReceived = k => received.Contains(k);
            Func<string, bool> hasOrWill = k => received.Contains(k) || (pending != null && pending.Contains(k));
            return (bool)m.Invoke(null, new object[] { id, goal, hasReceived, hasOrWill });
        }

        // 1. 原版熔岩精灵 FlameSpirits：无 RewardItemId，只有 RewardFlagAll + RewardDialogueFlag = Gil_Telephone
        var flameSpirits = new MonsterSlayerQuestData
        {
            RewardItemId = null,
            RewardDialogue = "[LocalizedText Strings\\Locations:Gil_Telephone]",
            RewardDialogueFlag = "Gil_Telephone",
            RewardFlagAll = "Gil_Telephone",
        };
        Check(!Collected("FlameSpirits", flameSpirits, new HashSet<string>()),
            "熔岩精灵未领奖（无 Gil_Telephone / Gil_FlameSpirits）→ 未领取");
        Check(Collected("FlameSpirits", flameSpirits, new HashSet<string> { "Gil_Telephone" }),
            "熔岩精灵领取后写入 Gil_Telephone（没有 Gil_FlameSpirits）→ 识别为已领取");
        Check(Collected("FlameSpirits", flameSpirits, new HashSet<string> { "Gil_FlameSpirits" }),
            "1.5 迁移存档只有 Gil_FlameSpirits → 识别为已领取");

        // 2. 普通物品奖励（如史莱姆 Slimes）
        var slimes = new MonsterSlayerQuestData { RewardItemId = "(O)520" };
        Check(!Collected("Slimes", slimes, new HashSet<string>()),
            "物品奖励未写入 Gil_Slimes → 未领取");
        Check(Collected("Slimes", slimes, new HashSet<string> { "Gil_Slimes" }),
            "物品奖励写入 Gil_Slimes → 已领取");

        // 3. 混合奖励（既有物品又有 flag）：未拿走物品（无 Gil_<id>）前仍算未领取
        var hybrid = new MonsterSlayerQuestData { RewardItemId = "(O)520", RewardFlag = "Custom_Flag" };
        Check(!Collected("Hybrid", hybrid, new HashSet<string> { "Custom_Flag" }),
            "有物品奖励但只写了 RewardFlag、未写 Gil_Hybrid → 仍算未领取");

        // 4. 模组自定义非物品奖励（RewardMail 排期到明天）
        var mailGoal = new MonsterSlayerQuestData { RewardItemId = null, RewardMail = "Mod_SlayerMail" };
        Check(!Collected("ModMail", mailGoal, new HashSet<string>()),
            "仅邮件奖励未触发 → 未领取");
        Check(Collected("ModMail", mailGoal, new HashSet<string>(), new HashSet<string> { "Mod_SlayerMail" }),
            "仅邮件奖励已加入 mailForTomorrow → 已领取");
    }
}
