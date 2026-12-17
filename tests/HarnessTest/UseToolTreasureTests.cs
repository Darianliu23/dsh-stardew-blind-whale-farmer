using System;
using System.Reflection;

partial class Program
{
    static void TestUseToolTreasure(Type tActions)
    {
        var flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        var shouldCollect = tActions.GetMethod("ShouldCollectUseToolDebris", flags);
        Check(shouldCollect != null, "GameActions.ShouldCollectUseToolDebris 存在");
        if (shouldCollect != null)
        {
            Check((bool)shouldCollect.Invoke(null, new object[] { "石头", "空地", false, false, false }), "敲碎石头后需要回收掉落物");
            Check((bool)shouldCollect.Invoke(null, new object[] { null, "耕地", true, true, false }), "空地用锄头挖出掉落物时需要等待并回收");
            Check((bool)shouldCollect.Invoke(null, new object[] { null, "耕地", true, false, true }), "空地用锄头触发秘密纸条藏宝点时需要等待并回收");
            Check((bool)shouldCollect.Invoke(null, new object[] { null, "空地", true, false, true }), "不可耕地格触发秘密纸条藏宝点时仍需要等待并回收");
            Check(!(bool)shouldCollect.Invoke(null, new object[] { null, "耕地", true, false, false }), "普通空地锄地无掉落物不额外等待");
            Check(!(bool)shouldCollect.Invoke(null, new object[] { null, "空地", false, true, false }), "非锄头对空地挥不误触发锄地回收");
        }

        var formatNote = tActions.GetMethod("FormatDigTreasureNote", flags);
        Check(formatNote != null, "GameActions.FormatDigTreasureNote 存在");
        if (formatNote != null)
        {
            string noteOnly = (string)formatNote.Invoke(null, new object[] { "秘密纸条 #17", "诡异玩偶（绿）", 0 });
            Check(noteOnly == "已挖出秘密纸条 #17宝藏（诡异玩偶（绿））", "单秘密纸条挖宝提示：" + noteOnly);

            string noteAndWalnut = (string)formatNote.Invoke(null, new object[] { "日记残页 #10", "鸵鸟蛋+金核桃", 1 });
            Check(noteAndWalnut.Contains("日记残页 #10") && noteAndWalnut.Contains("金色核桃 x1"), "日记残页+金核桃挖宝提示：" + noteAndWalnut);

            string walnutOnly = (string)formatNote.Invoke(null, new object[] { null, null, 1 });
            Check(walnutOnly == "获得金色核桃 x1", "普通埋藏金核桃提示：" + walnutOnly);

            Check(formatNote.Invoke(null, new object[] { null, null, 0 }) == null, "无宝藏无金核桃返回 null");
        }
    }
}
