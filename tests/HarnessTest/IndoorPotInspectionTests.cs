using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;

partial class Program
{
    static void TestIndoorPotInspection(Assembly asm)
    {
        var flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        var tMapInfo = asm.GetType("BlindWhaleFarmer.MapInfo");
        var describeBush = tMapInfo?.GetMethod("DescribeBush", flags);
        Check(describeBush != null, "MapInfo.DescribeBush 存在");
        if (describeBush != null)
        {
            string ready = (string)describeBush.Invoke(null, new object[] { 3, 25, true });
            Check(ready.Contains("茶树") && ready.Contains("可收获茶叶"), "茶树可收获描述：" + ready);
            string growing = (string)describeBush.Invoke(null, new object[] { 3, 5, false });
            Check(growing.Contains("茶树") && growing.Contains("15 天"), "茶苗成长中显示剩余成熟天数：" + growing);
            string mature = (string)describeBush.Invoke(null, new object[] { 3, 20, false });
            Check(mature.Contains("茶树") && mature.Contains("已成熟") && mature.Contains("22-28"), "成熟茶树提示产茶叶时间：" + mature);
            string other = (string)describeBush.Invoke(null, new object[] { 1, 0, false });
            Check(other == "灌木", "非茶树灌木描述为灌木：" + other);
        }

        var describePot = tMapInfo?.GetMethod("DescribeIndoorPotContent", flags);
        Check(describePot != null, "MapInfo.DescribeIndoorPotContent 存在");
        if (describePot != null)
        {
            string withTea = (string)describePot.Invoke(null, new object[] { "茶树（成长中，还差约 15 天成熟，不需浇水）", null, "空耕地（干）" });
            Check(withTea.StartsWith("花盆：茶树") && !withTea.Contains("空耕地"), "花盆种茶苗时优先展示茶树而非空耕地：" + withTea);
            string withHeld = (string)describePot.Invoke(null, new object[] { null, "水晶果", "空耕地（干）" });
            Check(withHeld == "花盆：水晶果（可收获）", "花盆有采集物 heldObject 时展示可收获：" + withHeld);
            string withCrop = (string)describePot.Invoke(null, new object[] { null, null, "杨桃（约 5 天后熟，已浇水）" });
            Check(withCrop == "花盆：杨桃（约 5 天后熟，已浇水）", "花盆种普通作物时展示作物详情：" + withCrop);
            string empty = (string)describePot.Invoke(null, new object[] { null, null, null });
            Check(empty == "花盆：空", "无内容花盆描述为空：" + empty);
        }

        var tObserver = asm.GetType("BlindWhaleFarmer.Observer");
        var classifyPot = tObserver?.GetMethod("ClassifyIndoorPot", flags);
        Check(classifyPot != null, "Observer.ClassifyIndoorPot 存在");
        if (classifyPot != null)
        {
            var teaReady = ((char ch, string name, string hint))classifyPot.Invoke(null, new object[] { (int?)3, 25, true, null, false, null, false, false, false, false });
            Check(teaReady.ch == '!' && teaReady.name == "花盆：茶树(可收获)" && teaReady.hint == "interact", "附近物体识别花盆可收获茶树");

            var teaGrowing = ((char ch, string name, string hint))classifyPot.Invoke(null, new object[] { (int?)3, 4, false, null, false, null, false, false, false, false });
            Check(teaGrowing.ch == 'c' && teaGrowing.name == "花盆：茶树(成长中)", "附近物体识别花盆成长中茶树");

            var teaMature = ((char ch, string name, string hint))classifyPot.Invoke(null, new object[] { (int?)3, 20, false, null, false, null, false, false, false, false });
            Check(teaMature.ch == 'c' && teaMature.name == "花盆：茶树(已成熟)", "附近物体识别花盆已成熟茶树");

            var held = ((char ch, string name, string hint))classifyPot.Invoke(null, new object[] { (int?)null, 0, false, "雪山药", false, null, false, false, false, false });
            Check(held.ch == '!' && held.name == "花盆：雪山药(可收获)", "附近物体识别花盆采集物");

            var cropWater = ((char ch, string name, string hint))classifyPot.Invoke(null, new object[] { (int?)null, 0, false, null, true, "草莓", false, false, true, false });
            Check(cropWater.ch == 'v' && cropWater.name == "花盆：草莓(需浇水)" && cropWater.hint == "水壶", "附近物体识别花盆需浇水作物");

            var cropReady = ((char ch, string name, string hint))classifyPot.Invoke(null, new object[] { (int?)null, 0, false, null, true, "杨桃", false, true, false, true });
            Check(cropReady.ch == '!' && cropReady.name == "花盆：杨桃(可收获)", "附近物体识别花盆可收获作物");

            var emptyPot = ((char ch, string name, string hint))classifyPot.Invoke(null, new object[] { (int?)null, 0, false, null, false, null, false, false, false, false });
            Check(emptyPot.ch == 'X' && emptyPot.name == "花盆(空)", "附近物体识别空花盆");
        }

        var formatTea = tObserver?.GetMethod("FormatIndoorPotTeaBushes", flags);
        Check(formatTea != null, "Observer.FormatIndoorPotTeaBushes 存在");
        if (formatTea != null)
        {
            var list = new List<(Point Tile, int Age, bool Ready)>
            {
                (new Point(3, 5), 25, true),
                (new Point(4, 5), 22, false),
                (new Point(5, 5), 5, false),
                (new Point(6, 5), 10, false),
            };
            string summary = (string)formatTea.Invoke(null, new object[] { list, new Point(3, 5) });
            Check(summary != null
                && summary.Contains("花盆茶树 4 株")
                && summary.Contains("1 株可收获茶叶")
                && summary.Contains("1 株已成熟")
                && summary.Contains("2 株成长中")
                && summary.Contains("10~15 天"),
                "作物段汇总花盆茶树各状态与坐标：" + summary);
        }
        var formatTeaAny = tObserver?.GetMethod("FormatTeaBushes", flags);
        Check(formatTeaAny != null, "Observer.FormatTeaBushes 存在");
        if (formatTeaAny != null)
        {
            var ground = new List<(Point Tile, int Age, bool Ready)> { (new Point(10, 12), 30, true), (new Point(11, 12), 8, false) };
            string g = (string)formatTeaAny.Invoke(null, new object[] { "茶树", ground, new Point(10, 12) });
            Check(g != null && g.StartsWith("茶树 2 株") && g.Contains("harvest_crops") && g.Contains("12 天"), "作物段列出地里的茶树：" + g);
        }
        var obsSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo2().FullName, "BlindWhaleFarmer", "Observer.cs"));
        var harvestSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo2().FullName, "BlindWhaleFarmer", "GameActions.cs"));
        Check(obsSrc.Contains("loc.largeTerrainFeatures.OfType<Bush>().Where(b => b.size.Value == Bush.greenTeaBush)")
            && obsSrc.Contains("foreach (var (_, teaBush) in GroundTeaBushes(loc))") && obsSrc.Contains("foreach (var (teaTile, teaBush) in GroundTeaBushes(loc))")
            && harvestSrc.Contains("var teaTiles = ReadyTeaBushes(loc)") && harvestSrc.Contains("bush.shake(new Vector2(p.X, p.Y), doEvenIfStillShaking: true)"),
            "地里种的茶树（largeTerrainFeatures）算进作物统计和作物段；harvest_crops 摘地里和花盆里的茶叶");
    }
}
