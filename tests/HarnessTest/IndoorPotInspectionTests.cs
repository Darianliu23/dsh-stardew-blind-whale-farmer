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

        // ── 姜岛野生姜识别、分类、提示与攻略 ──
        var isGinger = tObserver?.GetMethod("IsGingerCrop", flags, null, new[] { typeof(bool), typeof(string) }, null);
        Check(isGinger != null, "Observer.IsGingerCrop(bool, string) 存在");
        if (isGinger != null)
        {
            Check((bool)isGinger.Invoke(null, new object[] { true, "2" }), "forageCrop=true 且 which=2 识别为野生姜");
            Check(!(bool)isGinger.Invoke(null, new object[] { true, "1" }), "大葱（which=1）不算野生姜");
            Check(!(bool)isGinger.Invoke(null, new object[] { false, "2" }), "普通作物不算野生姜");
            Check(!(bool)isGinger.Invoke(null, new object[] { true, null }), "which 为空不算野生姜");
        }

        var classifyDirt = tObserver?.GetMethod("ClassifyHoeDirt", flags);
        Check(classifyDirt != null, "Observer.ClassifyHoeDirt 存在");
        if (classifyDirt != null)
        {
            var ginger = ((char ch, string name, string hint))classifyDirt.Invoke(null, new object[] { true, true, "姜", false, true, false, false });
            Check(ginger.ch == '?' && ginger.name == "野生姜" && ginger.hint.Contains("use_tool tool=hoe") && !ginger.name.Contains("?"),
                $"野生姜分类为 '?'/野生姜并提示用锄头挖：{ginger}");

            var onion = ((char ch, string name, string hint))classifyDirt.Invoke(null, new object[] { true, false, "大葱", false, false, true, false });
            Check(onion.ch == '!' && onion.name == "大葱(可收获)", $"大葱分类正确显示名字而非问号：{onion}");

            var emptyDry = ((char ch, string name, string hint))classifyDirt.Invoke(null, new object[] { false, false, null, false, false, false, false });
            Check(emptyDry.ch == '=' && emptyDry.name == "空耕地(干)", "空耕地(干)分类不变");

            var deadCrop = ((char ch, string name, string hint))classifyDirt.Invoke(null, new object[] { true, false, "防风草", true, false, false, false });
            Check(deadCrop.ch == 'd' && deadCrop.name == "枯死的防风草", "枯死作物分类不变");
        }

        var formatGinger = tObserver?.GetMethod("FormatWildGingerLine", flags);
        Check(formatGinger != null, "Observer.FormatWildGingerLine 存在");
        if (formatGinger != null)
        {
            Check(formatGinger.Invoke(null, new object[] { new List<Point>(), new Point(0, 0) }) == null, "无野生姜不输出行");
            string line = (string)formatGinger.Invoke(null, new object[] { new List<Point> { new Point(40, 50), new Point(12, 52) }, new Point(10, 50) });
            Check(line != null && line.Contains("野生姜 2 处") && line.Contains("use_tool tool=hoe") && line.IndexOf("(12,52)", StringComparison.Ordinal) < line.IndexOf("(40,50)", StringComparison.Ordinal),
                "作物段野生姜按距离排序并提示用锄头挖：" + line);
        }

        var tActions = asm.GetType("BlindWhaleFarmer.GameActions");
        var orderGingerHint = tActions?.GetMethod("OrderGingerHint", flags);
        Check(orderGingerHint != null, "GameActions.OrderGingerHint 存在");
        if (orderGingerHint != null)
        {
            string h1 = (string)orderGingerHint.Invoke(null, new object[] { new[] { "item_ginger" } });
            string h2 = (string)orderGingerHint.Invoke(null, new object[] { new[] { "id_(o)829" } });
            string h3 = (string)orderGingerHint.Invoke(null, new object[] { new[] { "id_o_829" } });
            string h4 = (string)orderGingerHint.Invoke(null, new object[] { new[] { "ginger_item" } });
            string hOther = (string)orderGingerHint.Invoke(null, new object[] { new[] { "item_pineapple" } });
            Check(h1 != null && h1.Contains("IslandWest") && h1.Contains("IslandNorth") && h1.Contains("use_tool tool=hoe"),
                "item_ginger 特别订单补充姜岛挖姜提示：" + h1);
            Check(h2 != null && h2.Contains("use_tool tool=hoe"), "id_(o)829 特别订单补充姜岛挖姜提示");
            Check(h3 != null && h3.Contains("use_tool tool=hoe"), "id_o_829 特别订单补充姜岛挖姜提示");
            Check(h4 != null && h4.Contains("use_tool tool=hoe"), "ginger_item 特别订单补充姜岛挖姜提示");
            Check(hOther == null, "非姜特别订单不误加姜提示");
        }

        string legend = (string)tObserver?.GetField("Legend", flags)?.GetValue(null);
        Check(legend != null && legend.Contains("?远古斑点/野生姜(用锄头挖)"), "文字地图图例包含野生姜：" + legend);

        var mapInfoSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo2().FullName, "BlindWhaleFarmer", "MapInfo.cs"));
        var islandGuide = System.IO.File.ReadAllText(System.IO.Path.Combine(repo2().FullName, "BlindWhaleFarmer", "guide", "姜岛.md"));
        Check(obsSrc.Contains("ClassifyHoeDirt(") && obsSrc.Contains("CropDisplayName(hd.crop)")
            && obsSrc.Contains("FormatWildGingerLine(wildGinger, pt)") && obsSrc.Contains("!IsGingerCrop(nhd.crop)")
            && mapInfoSrc.Contains("Observer.IsGingerCrop(hd.crop)")
            && harvestSrc.Contains("Observer.IsGingerCrop(gingerDirt.crop)")
            && harvestSrc.Contains("Observer.IsGingerCrop(gingerInteractDirt.crop)"),
            "Observer / MapInfo / GameActions(Interact & WhyNothingHappened) 均已接入野生姜识别与锄头挖取提示");
        Check(islandGuide.Contains("野生姜") && islandGuide.Contains("IslandWest") && islandGuide.Contains("IslandNorth") && islandGuide.Contains("use_tool tool=hoe"),
            "姜岛攻略已补充用锄头挖取野生姜的说明");
    }
}
