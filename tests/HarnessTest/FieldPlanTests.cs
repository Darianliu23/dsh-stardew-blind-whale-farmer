using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Xna.Framework;

partial class Program
{
    static void TestPrepareField(Type actions, JsonArray schema)
    {
        var fn = schema.Single(s => (string)s["function"]["name"] == "prepare_field")["function"];
        Check(new[] { "mode", "plan_id", "near", "count", "x1", "y1", "x2", "y2", "seed", "fertilizer", "sprinkler", "scarecrow", "path" }
            .All(k => fn["parameters"]["properties"][k] != null), "整田工具声明区域、设备、施肥、留路和续跑参数");
        Check(fn["parameters"]["properties"]["mode"]["enum"] is JsonArray modes
            && modes.Select(m => (string)m).ToHashSet().SetEquals(new[] { "preview", "execute", "resume", "cancel" }),
            "开田 mode 可以按编号取消待办");

        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        object Call(string name, params object[] args) => actions.GetMethod(name, flags).Invoke(null, args);
        object Prop(object value, string name) => value.GetType().GetProperty(name).GetValue(value);
        List<Point> Tiles(object value, string name) => (List<Point>)Prop(value, name);
        List<Point> Square(int r) => (from y in Enumerable.Range(-r, 2 * r + 1)
                                      from x in Enumerable.Range(-r, 2 * r + 1)
                                      select new Point(x, y)).ToList();
        var cross = new List<Point> { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };
        var area = new Rectangle(0, 0, 12, 12);
        var walk = (from x in Enumerable.Range(-1, 14) from y in Enumerable.Range(-1, 14) select new Point(x, y)).ToHashSet();
        var usable = walk.Where(p => area.Contains(p)).ToHashSet();
        var entry = new Point(0, -1);
        var existing = new HashSet<Point>();
        var guards = new Dictionary<Point, int>();
        object Layout(List<Point> offsets, int radius, bool raised, int count) =>
            Call("LayoutField", area, usable, walk, offsets, existing, guards, radius, raised, raised, entry, count, usable, new List<Point>(), 0);
        bool Protect(Point c, int radius, Point p) => (bool)Call("CrowProtects", c, radius, p);

        foreach (var offsets in new[] { cross, Square(1), Square(2), Square(3) })
        {
            var plan = Layout(offsets, 0, false, 48);
            var plants = Tiles(plan, "Plants");
            var heads = Tiles(plan, "Sprinklers");
            var wetted = new HashSet<Point>();
            bool disjoint = true;
            foreach (var head in heads)
            {
                var footprint = offsets.Select(d => head + d).ToList();
                disjoint &= !wetted.Overlaps(footprint) && !heads.Any(p => p != head && footprint.Contains(p));
                wetted.UnionWith(footprint);
            }
            Check(plants.Count == 48 && disjoint && plants.All(wetted.Contains) && !plants.Intersect(heads).Any(),
                $"覆盖模板 {offsets.Count} 格：够目标、逐格去重、设备格不种（含扩大配件）");
            Check(plants.SequenceEqual(Tiles(Layout(offsets, 0, false, 48), "Plants")), "同一组输入重算布局一致");
        }

        var mixed = Call("LayoutField", area, usable, walk, Square(1), existing, guards, 0, false, false, entry,
            40, usable, Square(2), 1);
        var mixedWater = new HashSet<Point>();
        bool mixedDisjoint = true;
        foreach (var p in Tiles(mixed, "Sprinklers"))
        {
            var template = Tiles(mixed, "BoostedSites").Contains(p) ? Square(2) : Square(1);
            var cover = template.Select(d => p + d).ToList();
            mixedDisjoint &= !mixedWater.Overlaps(cover);
            mixedWater.UnionWith(cover);
        }
        Check(Tiles(mixed, "BoostedSites").Count == 1 && Tiles(mixed, "Sprinklers").Count > 1 && mixedDisjoint
            && Tiles(mixed, "Plants").All(mixedWater.Contains), "只有一只加压喷头时，其他预留位按同级无配件覆盖");
        Check(!Protect(Point.Zero, 5, new Point(3, 4)) && Protect(Point.Zero, 5, new Point(3, 3)), "稻草人半径边界严格小于");
        existing.UnionWith(Square(2).Select(d => new Point(6, 6) + d));
        usable.Remove(new Point(6, 6));
        var borrowed = Layout(Square(1), 0, false, 16);
        Check(Tiles(borrowed, "Sprinklers").Count == 0 && Tiles(borrowed, "Plants").All(existing.Contains), "可以只种已有喷头浇到的空格");
        var extended = Layout(Square(1), 0, false, 40);
        Check(Tiles(extended, "Sprinklers").All(h => !existing.Overlaps(Square(1).Select(d => h + d))), "扩田避让原有加压喷头的完整覆盖");
        guards[new Point(6, 6)] = 17;
        Check(Tiles(Layout(cross, 9, true, 24), "Crows").Count == 0, "已有大半径稻草人时不重复占地");
        guards.Clear();
        existing.Clear();

        foreach (bool raised in new[] { false, true })
        {
            foreach (var offsets in new[] { new List<Point>(), cross, Square(2) })
            {
                var plan = Layout(offsets, 4, raised, 40);
                var plants = Tiles(plan, "Plants");
                var devices = Tiles(plan, "Sprinklers").Concat(Tiles(plan, "Crows")).ToHashSet();
                var paths = Tiles(plan, "Paths").ToHashSet();
                var blocked = devices.ToHashSet();
                if (raised)
                    blocked.UnionWith(plants);
                var permanent = paths.ToHashSet();
                if (!raised)
                    permanent.UnionWith(plants);
                var reached = (Dictionary<Point, Point>)Call("FieldRoutes", entry, permanent, blocked);
                Check(plants.Count > 0 && plants.Concat(devices).All(t => cross.Any(d => reached.ContainsKey(t + d)))
                    && reached.Count == permanent.Count && !paths.Overlaps(devices) && !paths.Overlaps(plants),
                    $"从入口可到每个作物/设备的相邻站位，棚架={raised}，模板={offsets.Count}");
                Check(plants.All(p => Tiles(plan, "Crows").Any(c => Protect(c, 4, p))), "补放稻草人后所有种植格均受保护");
            }
        }

        // 墙两侧都是可锄地，入口在左侧。连通性失败的右侧不能被算进结果。
        walk.RemoveWhere(p => p.X == 4);
        usable.IntersectWith(walk);
        var divided = Layout(new List<Point>(), 0, false, 70);
        Check(Tiles(divided, "Plants").Count > 0 && Tiles(divided, "Plants").All(p => p.X < 4), "不规划隔墙够不到的地");
        var empty = LayoutFieldWithBlockedEntry();
        Check(Tiles(empty, "Plants").Count == 0, "入口被封不生成种植格");
        object LayoutFieldWithBlockedEntry()
        {
            walk.Remove(entry);
            return Layout(cross, 0, true, 20);
        }

        var bookType = actions.GetNestedType("FieldBook", BindingFlags.NonPublic);
        var jobType = actions.GetNestedType("FieldJob", BindingFlags.NonPublic);
        object book = Activator.CreateInstance(bookType);
        divided.GetType().GetProperty("Id").SetValue(divided, 1);
        var added = Call("RegisterField", book, divided);
        Check(((IList)Prop(book, "Plans")).Count == 0 && ((IList)Prop(added, "Plans")).Count == 1
            && (int)Prop(added, "NextId") == 2, "新增待办保留旧快照并推进编号");
        var jobs = (IList)Prop(divided, "Jobs");
        // 任务要落在图里的格子上（种植格、喷头位、稻草人位），图外的任务对账时会被过滤。
        var spot = Tiles(divided, "Plants")[0];
        var site = new Point(4, 5);
        var guard = new Point(4, 6);
        Tiles(divided, "Sprinklers").Add(site);
        Tiles(divided, "Crows").Add(guard);
        foreach (var (tile, task) in new[] { (spot, "clear"), (spot, "hoe"), (site, "sprinkler"), (guard, "crow"), (spot, "seed") })
            jobs.Add(Activator.CreateInstance(jobType, new object[] { tile, task, null }));
        var finished = new HashSet<string> { "clear", "hoe", "sprinkler" };
        Func<object, bool> done = j => finished.Contains((string)Prop(j, "Task"));
        Func<Point, bool> bare = p => false;
        var pending = (IList)Call("RemainingFieldWork", divided, done, bare);
        Check(jobs.Count == 5 && pending.Count == 2 && pending.Cast<object>().All(j => !done(j)), "实地完成的任务划掉，缺稻草人和种子的格子保留");
        divided.GetType().GetProperty("Jobs").SetValue(divided, pending);
        Check(((IList)Call("RemainingFieldWork", divided, done, bare)).Count == 2, "多次对账不重复扣减");
        Func<Point, bool> dried = p => true;
        Func<object, bool> unfinished = j => false;
        Func<object, bool> headPlaced = j => (string)Prop(j, "Task") == "sprinkler";
        var rebuilt = ((IList)Call("RemainingFieldWork", divided, headPlaced, dried)).Cast<object>().ToList();
        Check((string)Prop(rebuilt.First(), "Task") == "hoe" && rebuilt.Count == 3, "种子待办遇到退耕先补锄，按阶段顺序继续");
        divided.GetType().GetProperty("BeforeWork").SetValue(divided, jobs);
        divided.GetType().GetProperty("WorkDay").SetValue(divided, 12);
        var removed = Call("FinishField", added, 1);
        var reload = (IList)Prop(Call("RestoredFields", removed, 12), "Plans");
        Check(reload.Count == 1 && ((IList)Prop(reload[0], "Jobs")).Count == 5 && ((IList)Prop(divided, "Jobs")).Count == 2,
            "未过夜退出后恢复当日施工前清单，保持原快照供再次读档");
        Check(((IList)Prop(Call("RestoredFields", removed, 13), "Plans")).Count == 0, "过夜存档后不恢复已完工的田");
        Check(((IList)Prop(removed, "Plans")).Count == 0 && (int)Prop(removed, "NextId") == 2
            && ((IList)Prop(added, "Plans")).Count == 1, "完工移除待办，编号不回收");

        // ── 稻草人地点判断（仅农场户外需要）──
        Check((bool)Call("NeedsScarecrowLocation", true, true), "农场户外需要稻草人");
        Check(!(bool)Call("NeedsScarecrowLocation", false, false), "温室等室内地点不用稻草人");
        Check(!(bool)Call("NeedsScarecrowLocation", false, true), "姜岛等非农场户外地点不用稻草人");
        Check(!(bool)Call("NeedsScarecrowLocation", true, false), "非户外地点不用稻草人");

        // ── 预览季末成熟度警告 ──
        var offSeason = (string)Call("FormatPreviewRipenessWarning", false, false, 0, 10);
        Check(offSeason.Contains("当前季节不适合播种"), "非当季提示不适合播种：" + offSeason);
        var wontRipen = (string)Call("FormatPreviewRipenessWarning", true, true, 6, 3);
        Check(wontRipen.Contains("警告") && wontRipen.Contains("6 天") && wontRipen.Contains("3 天") && wontRipen.Contains("长不熟"),
            "季末长不熟给明确警告：" + wontRipen);
        Check((string)Call("FormatPreviewRipenessWarning", true, false, 4, 10) == "", "能长熟不给警告");

        // ── 预览物资盘点行 ──
        Check(Call("FormatPreviewSupplies", "防风草种子", 0, 0, 0, "优质洒水器", 0, 0, 0, 0, 0, 0) == null,
            "不需要任何物资时不输出物资行");
        var supFull = (string)Call("FormatPreviewSupplies", "防风草种子", 20, 12, 5, "优质洒水器", 3, 1, 2, 1, 0, 0);
        Check(supFull != null
            && supFull.Contains("防风草种子需 20（身上 12/箱子 5，缺 3）")
            && supFull.Contains("优质洒水器需 3（身上 1/箱子 2，够用）")
            && supFull.Contains("稻草人需 1（身上 0/箱子 0，缺 1）"),
            "物资盘点正确列出种子/洒水器/稻草人身上、箱子与缺口：" + supFull);
        var supNoCrow = (string)Call("FormatPreviewSupplies", "防风草种子", 8, 8, 0, "优质洒水器", 1, 1, 0, 0, 0, 0);
        Check(supNoCrow != null && !supNoCrow.Contains("稻草人") && supNoCrow.Contains("防风草种子需 8（身上 8/箱子 0，够用）"),
            "不需要稻草人时物资盘点不列稻草人：" + supNoCrow);

        // ── get_state 洒水器覆盖荒地/空耕地提示阈值（>=5 格才提示）与冬天户外仅统计杂物 ──
        Check((bool)Call("IsSprinklerWinterClutterOnly", true, false, false, true), "冬天户外农场仅统计杂物");
        Check(!(bool)Call("IsSprinklerWinterClutterOnly", true, false, false, false), "非冬天户外农场正常统计荒地和空耕地");
        Check(!(bool)Call("IsSprinklerWinterClutterOnly", false, true, true, true), "冬天温室不限杂物");
        Check(!(bool)Call("IsSprinklerWinterClutterOnly", true, false, true, true), "冬天姜岛（无视季节）不限杂物");

        Check(Call("FormatSprinklerCoverageHint", 0, 10, 10, false, null) == null, "无洒水器不提示");
        Check(Call("FormatSprinklerCoverageHint", 2, 0, 0, false, null) == null, "荒地+空耕地为 0 格不提示");
        var covOne = (string)Call("FormatSprinklerCoverageHint", 1, 1, 0, false, "60,18,60,18");
        Check(covOne != null && covOne.Contains("1 格荒地/杂物") && covOne.Contains("till_area 60,18,60,18"),
            "非冬天有 1 格荒地就提示：" + covOne);
        var covOneEmpty = (string)Call("FormatSprinklerCoverageHint", 1, 0, 1, false, null);
        Check(covOneEmpty != null && covOneEmpty.Contains("1 格空耕地") && covOneEmpty.Contains("plant_seeds"),
            "非冬天有 1 格空耕地就提示：" + covOneEmpty);
        var covBoth = (string)Call("FormatSprinklerCoverageHint", 2, 3, 2, false, "60,18,65,22");
        Check(covBoth != null && covBoth.Contains("2 台洒水器") && covBoth.Contains("3 格荒地/杂物")
            && covBoth.Contains("till_area 60,18,65,22")
            && covBoth.Contains("2 格空耕地") && covBoth.Contains("till_area / plant_seeds"),
            "荒地+空耕地达 5 格给出汇总提示：" + covBoth);
        var covBare = (string)Call("FormatSprinklerCoverageHint", 1, 5, 0, false, "60,18,62,20");
        Check(covBare != null && covBare.Contains("5 格荒地/杂物") && covBare.Contains("till_area 60,18,62,20") && !covBare.Contains("空耕地"),
            "仅有荒地/杂物达阈值提示 till_area：" + covBare);
        var covEmpty = (string)Call("FormatSprinklerCoverageHint", 3, 0, 6, false, null);
        Check(covEmpty != null && covEmpty.Contains("6 格空耕地") && covEmpty.Contains("plant_seeds") && !covEmpty.Contains("荒地"),
            "仅有空耕地达阈值提示 plant_seeds：" + covEmpty);
        Check(Call("FormatSprinklerCoverageHint", 2, 4, 10, true, null) == null, "冬天户外杂物不足 5 格不提示（忽略空耕地）");
        var covWinter = (string)Call("FormatSprinklerCoverageHint", 2, 5, 0, true, "60,18,62,20");
        Check(covWinter != null && covWinter.Contains("2 台洒水器") && covWinter.Contains("5 格杂物")
            && covWinter.Contains("clear_area") && !covWinter.Contains("荒地") && !covWinter.Contains("空耕地") && !covWinter.Contains("plant_seeds"),
            "冬天户外杂物达 5 格只提示清杂物：" + covWinter);

        // ── 播种时洒水器范围里没空耕地、但有荒地或长了杂草的格子 ──
        Check(Call("FormatSprinklerGapNote", 0, 0, "1,1,1,1") == null, "洒水器范围里都锄好了不提示");
        var gapWeeds = (string)Call("FormatSprinklerGapNote", 1, 3, "65,22,67,24");
        Check(gapWeeds.Contains("4 格没锄") && gapWeeds.Contains("3 格长了杂草") && gapWeeds.Contains("till_area 65,22,67,24") && gapWeeds.Contains("先清干净"),
            "长了杂草时提示 till_area 会先清再锄：" + gapWeeds);
        var gapBare = (string)Call("FormatSprinklerGapNote", 2, 0, "65,22,66,22");
        Check(gapBare.Contains("2 格没锄") && !gapBare.Contains("杂草") && !gapBare.Contains("清干净"), "只有荒地时不提杂草：" + gapBare);

        // ── 肥料分类与说明（核对 SDV 1.6 HoeDirt ID）──
        foreach (string id in new[] { "465", "(O)465", "466", "(O)466", "918", "(O)918" })
        {
            Check((bool)Call("IsKnownSoilFertilizer", id) && (string)Call("FertilizerKind", id) == "speed"
                && ((string)Call("FertilizerEffectNote", id)).Contains("加速类"),
                $"加速类肥料 {id} 识别与说明正确");
        }
        foreach (string id in new[] { "368", "(O)368", "369", "(O)369", "919", "(O)919" })
        {
            Check((bool)Call("IsKnownSoilFertilizer", id) && (string)Call("FertilizerKind", id) == "quality"
                && ((string)Call("FertilizerEffectNote", id)).Contains("品质类"),
                $"品质类肥料 {id} 识别与说明正确");
        }
        foreach (string id in new[] { "370", "(O)370", "371", "(O)371", "920", "(O)920" })
        {
            Check((bool)Call("IsKnownSoilFertilizer", id) && (string)Call("FertilizerKind", id) == "water"
                && ((string)Call("FertilizerEffectNote", id)).Contains("保水类"),
                $"保水类肥料 {id} 识别与说明正确");
        }
        Check(!(bool)Call("IsKnownSoilFertilizer", "805") && (string)Call("FertilizerKind", "805") == "other",
            "树肥 805 不归入土壤肥料");

        // ── 1.6 施肥规则提示（已施/可补施/已发芽）──
        Check(Call("FormatFertilizerRuleHint", 0, 0, 0) == null, "无受限格不输出施肥规则提示");
        var ruleHint = (string)Call("FormatFertilizerRuleHint", 3, 2, 4);
        Check(ruleHint != null && ruleHint.Contains("4 格已施过肥") && ruleHint.Contains("不能覆盖")
            && ruleHint.Contains("3 格已种作物尚未施肥且按规则可补施") && ruleHint.Contains("2 格已种作物已发芽"),
            "1.6 施肥规则提示区分已有肥料、可补施与已发芽：" + ruleHint);

        // ── 预览物资盘点含肥料 ──
        var supFert = (string)Call("FormatPreviewSuppliesWithFertilizer",
            "防风草种子", 12, 12, 0,
            "生长激素", 10, 4, 2,
            "优质洒水器", 1, 1, 0,
            0, 0, 0);
        Check(supFert != null && supFert.Contains("生长激素需 10（身上 4/箱子 2，缺 4）")
            && supFert.Contains("防风草种子需 12（身上 12/箱子 0，够用）"),
            "预览物资盘点包含肥料数量与缺口：" + supFert);

        // ── 开田施肥结果报告 ──
        var repFull = (string)Call("FormatFieldFertilizeReport", "生长激素", "465", 10, 2, 0);
        Check(repFull != null && repFull.Contains("施肥 10 格") && repFull.Contains("生长激素")
            && repFull.Contains("加速类") && repFull.Contains("跳过已有肥料 2 格") && !repFull.Contains("缺"),
            "开田施肥全部完成报告正确：" + repFull);
        var repShort = (string)Call("FormatFieldFertilizeReport", "生长激素", "465", 5, 0, 7);
        Check(repShort != null && repShort.Contains("施肥 5 格") && repShort.Contains("加速类")
            && repShort.Contains("还缺 7 份"),
            "开田肥料不足部分施工报告正确：" + repShort);

        // ── RemainingFieldWork 施肥阶段顺序（锄地后、播种前）与退耕补锄 ──
        var fertPlan = Layout(new List<Point>(), 0, false, 4);
        var fertJobs = (IList)Prop(fertPlan, "Jobs");
        var pt = new Point(2, 2);
        var fertHead = new Point(3, 3);
        Tiles(fertPlan, "Plants").Add(pt);
        Tiles(fertPlan, "Sprinklers").Add(fertHead);
        foreach (string t in new[] { "seed", "sprinkler", "fertilize", "hoe", "clear" })
            fertJobs.Add(Activator.CreateInstance(jobType, new object[] { t == "sprinkler" ? fertHead : pt, t, null }));
        var ordered = ((IList)Call("RemainingFieldWork", fertPlan, unfinished, bare)).Cast<object>()
            .Select(j => (string)Prop(j, "Task")).ToList();
        Check(ordered.SequenceEqual(new[] { "clear", "hoe", "fertilize", "sprinkler", "seed" }),
            "开田任务顺序为 clear -> hoe -> fertilize -> sprinkler -> seed：" + string.Join("->", ordered));
        var bareFertPlan = Layout(new List<Point>(), 0, false, 4);
        Tiles(bareFertPlan, "Plants").Add(pt);
        ((IList)Prop(bareFertPlan, "Jobs")).Add(Activator.CreateInstance(jobType, new object[] { pt, "fertilize", null }));
        var bareRebuilt = ((IList)Call("RemainingFieldWork", bareFertPlan, unfinished, dried)).Cast<object>()
            .Select(j => (string)Prop(j, "Task")).ToList();
        Check(bareRebuilt.SequenceEqual(new[] { "hoe", "fertilize" }),
            "仅有施肥待办且格子退耕时自动补锄并排在施肥前：" + string.Join("->", bareRebuilt));

        // ── 旧版 FieldBook JSON 向后兼容（无 Fertilizer 字段、无 fertilize 任务）──
        string legacyJson = "{\"NextId\":3,\"Plans\":[{\"Id\":2,\"Location\":\"Farm\",\"Seed\":\"472\",\"Sprinkler\":\"quality\",\"CrowRadius\":9,\"Raised\":false,\"Jobs\":[{\"Tile\":{\"X\":5,\"Y\":6},\"Task\":\"seed\",\"Expected\":null}]}],\"FinishedToday\":[]}";
        var legacyBook = System.Text.Json.JsonSerializer.Deserialize(legacyJson, bookType);
        var legacyPlans = (IList)Prop(legacyBook, "Plans");
        Check(legacyPlans.Count == 1 && Prop(legacyPlans[0], "Fertilizer") == null
            && (string)Prop(legacyPlans[0], "Seed") == "472"
            && ((IList)Prop(legacyPlans[0], "Jobs")).Count == 1,
            "旧版 FieldBook JSON 无 Fertilizer 字段可正常反序列化");

        TestFieldPrune(actions, jobType, bookType, Call, Prop, Square);
    }

    // 过期计划：续跑先按现场剔掉对不上的部分；取消只划掉待办。
    static void TestFieldPrune(Type actions, Type jobType, Type bookType, Func<string, object[], object> call,
        Func<object, string, object> prop, Func<int, List<Point>> square)
    {
        var planType = actions.GetNestedType("FieldPlan", BindingFlags.NonPublic);
        var tallyType = actions.GetNestedType("FieldPruneTally", BindingFlags.NonPublic);
        void Set(object o, string name, object value) => o.GetType().GetProperty(name).SetValue(o, value);
        List<Point> Tiles(object o, string name) => (List<Point>)prop(o, name);
        object Job(Point p, string task, string expected = null) => Activator.CreateInstance(jobType, new object[] { p, task, expected });
        IList JobList(IEnumerable<object> items)
        {
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(jobType));
            foreach (var item in items)
                list.Add(item);
            return list;
        }
        int Count(object tally, string name) => (int)prop(tally, name);
        // 两只 8 格喷头 A(1,1)、B(4,1)，各浇 3x3 去掉中心，共 16 个种植格，每格锄地+播种。
        var ring = square(1).Where(d => d != Point.Zero).ToList();
        var a = new Point(1, 1);
        var b = new Point(4, 1);
        List<Point> Cover(Point s) => ring.Select(d => s + d).ToList();
        object Plan(string seed = "472", bool soilDone = false)
        {
            var plan = Activator.CreateInstance(planType);
            Set(plan, "Id", 7);
            Set(plan, "Location", "Farm");
            Set(plan, "Seed", seed);
            Set(plan, "Sprinkler", "quality");
            Set(plan, "Template", ring);
            Set(plan, "Plants", Cover(a).Concat(Cover(b)).ToList());
            Set(plan, "Sprinklers", new List<Point> { a, b });
            var all = new List<object>();
            if (!soilDone)
                all.AddRange(Tiles(plan, "Plants").Select(p => Job(p, "hoe")));
            all.AddRange(new[] { a, b }.Select(p => Job(p, "sprinkler")));
            if (!soilDone)
                all.AddRange(Tiles(plan, "Plants").Select(p => Job(p, "seed")));
            Set(plan, "Jobs", JobList(all));
            return plan;
        }
        // occupant 和 FieldOccupant 一样：null 空着或只是杂物，"crop" 别人的作物，"thing" 挡路的东西。
        (IList left, object tally) Prune(object plan, Func<Point, string> occupant, IEnumerable<Point> water, List<(Point, int)> crows = null)
        {
            var tally = Activator.CreateInstance(tallyType);
            var left = (IList)call("PruneField", new object[] { plan, prop(plan, "Jobs"), occupant, water.ToHashSet(),
                crows ?? new List<(Point, int)>(), (Func<Point, bool>)(p => false), tally });
            return (left, tally);
        }
        Func<Point, string> Free = p => null;
        Func<Point, string> Only(Func<Point, bool> where, string kind) => p => where(p) ? kind : null;
        bool Quiet(object tally) => new[] { "Claimed", "Sprinklers", "Crows", "Lost" }.All(n => Count(tally, n) == 0);
        IEnumerable<(Point tile, string task, string expected)> Rows(IList jobs) =>
            jobs.Cast<object>().Select(j => ((Point)prop(j, "Tile"), (string)prop(j, "Task"), (string)prop(j, "Expected")));

        var fresh = Plan();
        var (freshLeft, freshTally) = Prune(fresh, Free, Enumerable.Empty<Point>());
        Check(freshLeft.Count == 34 && Quiet(freshTally) && Tiles(fresh, "Plants").Count == 16 && Tiles(fresh, "Sprinklers").Count == 2,
            "现场没变的计划续跑时一格不剔");

        var overlap = Plan();
        var (overlapLeft, overlapTally) = Prune(overlap, Free, new[] { new Point(2, 0), new Point(2, 1), new Point(2, 2) });
        Check(overlapLeft.Count == 34 && Quiet(overlapTally), "现场喷头只浇到一部分时照放计划的喷头，不再卡住");

        var covered = Plan();
        var (coveredLeft, coveredTally) = Prune(covered, Free, Cover(b).Append(new Point(7, 1)));
        Check(coveredLeft.Count == 33 && Count(coveredTally, "Sprinklers") == 1 && Count(coveredTally, "Lost") == 0
            && Tiles(covered, "Sprinklers").SequenceEqual(new[] { a }) && Tiles(covered, "Plants").Count == 16,
            "现场喷头已经浇到整片的喷头位不再放，种植格照常种");

        var blocked = Plan();
        var (blockedLeft, blockedTally) = Prune(blocked, Only(p => p == a, "thing"), Enumerable.Empty<Point>());
        Check(blockedLeft.Count == 17 && Count(blockedTally, "Sprinklers") == 1 && Count(blockedTally, "Lost") == 8
            && Tiles(blocked, "Plants").All(p => Cover(b).Contains(p)) && !Tiles(blocked, "Sprinklers").Contains(a),
            "喷头位被占：去掉这个位置，只靠它浇水的 8 格不再开");
        Set(blocked, "Jobs", (IList)prop(Plan(), "Jobs"));
        var reloaded = (IList)call("RemainingFieldWork", new object[] { blocked, (Func<object, bool>)(j => false), (Func<Point, bool>)(p => false) });
        Check(reloaded.Count == 17, "当天重读恢复的旧清单按剔除后的图过滤，不会去放作废的喷头");

        var claimed = Plan();
        var corner = new Point(0, 0);
        var (claimedLeft, claimedTally) = Prune(claimed, Only(p => p == corner, "crop"), Enumerable.Empty<Point>());
        Check(claimedLeft.Count == 32 && Count(claimedTally, "Claimed") == 1 && !Tiles(claimed, "Plants").Contains(corner)
            && Tiles(claimed, "Sprinklers").Count == 2, "玩家在待办格上种了别的作物：这格不再动，喷头照放");

        var greenhouse = Plan();
        var full = Tiles(greenhouse, "Plants").ToHashSet();
        var (ghLeft, ghTally) = Prune(greenhouse, Only(full.Contains, "crop"), full);
        Check(ghLeft.Count == 0 && Count(ghTally, "Claimed") == 16 && Count(ghTally, "Sprinklers") == 2,
            "整片都被玩家种满、自己放了喷头：计划什么都不剩，自动结束");

        // 种好的格后来被放了喷头、箱子：从图里去掉，不再在开工检查时卡住；别人改种的作物照样留着算浇水。
        var worked = Plan(soilDone: true);
        var replanted = new Point(2, 0);
        var (workedLeft, workedTally) = Prune(worked, p => p == corner ? "thing" : p == replanted ? "crop" : null, Enumerable.Empty<Point>());
        Check(workedLeft.Count == 2 && Count(workedTally, "Claimed") == 1 && !Tiles(worked, "Plants").Contains(corner)
            && Tiles(worked, "Plants").Contains(replanted) && Tiles(worked, "Sprinklers").Count == 2,
            "做完的格被放了东西才去掉，改种作物的格照样留着、喷头照放");

        // 走道被放了挡路的东西：这格不再当走道，它的清障也不做了。
        var lane = Plan();
        var lanes = new List<Point> { new(0, 3), new(1, 3), new(2, 3) };
        Set(lane, "Paths", lanes);
        var laneJobs = (IList)prop(lane, "Jobs");
        laneJobs.Insert(0, Job(new Point(1, 3), "clear", "w(O)674"));
        laneJobs.Insert(1, Job(new Point(2, 3), "clear", "o(O)343"));
        var (laneLeft, laneTally) = Prune(lane, Only(p => p == lanes[0] || p == lanes[1], "thing"), Enumerable.Empty<Point>());
        Check(laneLeft.Count == 35 && Tiles(lane, "Paths").SequenceEqual(new[] { lanes[2] }) && Quiet(laneTally)
            && Rows(laneLeft).Count(r => r.task == "clear") == 1, "走道被放了东西：这格不再当走道，只清剩下的走道");

        var tilled = Plan(seed: null, soilDone: true);
        var (tilledLeft, tilledTally) = Prune(tilled, Free, Tiles(tilled, "Plants"));
        Check(tilledLeft.Count == 0 && Count(tilledTally, "Sprinklers") == 2 && Count(tilledTally, "Claimed") == 0,
            "只整地的计划地已种满、现场喷头都浇到：剩下的喷头位作废，计划结束");
        string note = (string)call("FormatFieldPrune", new[] { tilledTally });
        Check(note != null && note.Contains("去掉 2 个喷头位") && !note.Contains("稻草人"), "剔除说明写清去掉了什么：" + note);
        var mixed = Activator.CreateInstance(tallyType);
        Set(mixed, "Claimed", 3);
        Set(mixed, "Sprinklers", 2);
        Set(mixed, "Crows", 1);
        Set(mixed, "Lost", 4);
        string mixedNote = (string)call("FormatFieldPrune", new[] { mixed });
        Check(mixedNote.Contains("3 格已被别的作物、树或物件占着，不再动") && mixedNote.Contains("去掉 2 个喷头位、1 个稻草人位")
            && mixedNote.Contains("4 格浇不到水或没有稻草人保护"), "剔除说明分开列出被占的格、作废设备位和不再开的格：" + mixedNote);
        Check(call("FormatFieldPrune", new[] { Activator.CreateInstance(tallyType) }) == null, "没剔东西不多说");

        // 稻草人：一行 5 格靠计划的稻草人 C(2,1) 保护。
        object CrowPlan()
        {
            var plan = Activator.CreateInstance(planType);
            Set(plan, "Seed", "472");
            Set(plan, "Sprinkler", "none");
            Set(plan, "CrowRadius", 3);
            Set(plan, "Plants", Enumerable.Range(0, 5).Select(x => new Point(x, 0)).ToList());
            Set(plan, "Crows", new List<Point> { new(2, 1) });
            Set(plan, "Jobs", JobList(Tiles(plan, "Plants").Select(p => Job(p, "hoe"))
                .Append(Job(new Point(2, 1), "crow")).Concat(Tiles(plan, "Plants").Select(p => Job(p, "seed")))));
            return plan;
        }
        var guarded = CrowPlan();
        var (guardedLeft, guardedTally) = Prune(guarded, Free, Enumerable.Empty<Point>(), new List<(Point, int)> { (new Point(2, -1), 9) });
        Check(guardedLeft.Count == 10 && Count(guardedTally, "Crows") == 1 && Tiles(guarded, "Crows").Count == 0,
            "现场稻草人已经护住整片：计划的稻草人位不再放");
        var crowTaken = CrowPlan();
        var (crowLeft, crowTally) = Prune(crowTaken, Only(p => p == new Point(2, 1), "thing"), Enumerable.Empty<Point>());
        Check(crowLeft.Count == 0 && Count(crowTally, "Crows") == 1 && Count(crowTally, "Lost") == 5,
            "稻草人位被占、没有别的稻草人：这些格不再开，计划结束");

        // 新长的杂物：走道和还欠活的格照建田时的规矩补清障，清完的种植格重新锄；做完的格不管。
        IList Debris(object plan, IList pending, Func<Point, string> surface) =>
            (IList)call("FieldDebrisJobs", new object[] { plan, pending, surface });
        var weedy = Plan();
        Set(weedy, "Paths", new List<Point> { new(0, 3), new(1, 3) });
        var weedyJobs = (IList)prop(weedy, "Jobs");
        var weeded = Rows(Debris(weedy, weedyJobs, p => p == new Point(0, 3) ? "w(O)674" : p == corner ? "o(O)343" : "bare")).ToList();
        Check(weeded.Count == 36 && weeded.Take(2).All(r => r.task == "clear")
            && weeded.Contains((new Point(0, 3), "clear", "w(O)674")) && weeded.Contains((corner, "clear", "o(O)343"))
            && weeded.Count(r => r.tile == corner && r.task == "hoe") == 1, "走道和待办格上新长的杂草石头补进清障，排在最前，不重复锄");
        var unchanged = Debris(weedy, weedyJobs, p => "bare");
        Check(ReferenceEquals(unchanged, weedyJobs), "现场没有新杂物时清单原样不动");

        var reverted = Plan();
        Set(reverted, "Paths", new List<Point> { new(1, 3) });
        var revertedJobs = JobList(Rows((IList)prop(reverted, "Jobs")).Where(r => r.task != "hoe").Select(r => Job(r.tile, r.task))
            .Prepend(Job(new Point(1, 3), "clear", "w(O)674")));
        var refreshed = Rows(Debris(reverted, revertedJobs, p => p == corner ? "w(O)674" : p == new Point(1, 3) ? "o(O)343" : "soil")).ToList();
        Check(refreshed.Count(r => r.tile == new Point(1, 3) && r.task == "clear") == 1 && refreshed.Contains((new Point(1, 3), "clear", "o(O)343"))
            && refreshed.Contains((corner, "clear", "w(O)674")) && refreshed.Contains((corner, "hoe", null))
            && refreshed.FindIndex(r => r.tile == corner && r.task == "hoe") < refreshed.FindIndex(r => r.task == "sprinkler")
            && refreshed.FindIndex(r => r.task == "sprinkler") < refreshed.FindIndex(r => r.task == "seed"),
            "杂物换了样按现在的样子重记清障；耕地退回长了杂草的待播格先清再锄，顺序不乱");

        var settled = Plan(soilDone: true);
        Check(Debris(settled, (IList)prop(settled, "Jobs"), p => p == corner ? "w(O)674" : "bare").Count == 2,
            "已经做完的格长了杂草不算计划的活");
        var none = JobList(Enumerable.Empty<object>());
        Check(Debris(weedy, none, p => "w(O)674").Count == 0, "没有剩下的活时不为杂物重新开工");

        // 取消：只划掉待办，编号不回收，当天重读也不回来。
        object book = Activator.CreateInstance(bookType);
        Set(book, "NextId", 9);
        var p7 = Plan();
        Set(p7, "WorkDay", 30);
        Set(p7, "BeforeWork", prop(p7, "Jobs"));
        var p8 = Plan();
        Set(p8, "Id", 8);
        var plans = (IList)prop(book, "Plans");
        plans.Add(p7);
        plans.Add(p8);
        var dropped = call("DropField", new[] { book, (object)7 });
        var left = (IList)prop(dropped, "Plans");
        Check(left.Count == 1 && (int)prop(left[0], "Id") == 8 && (int)prop(dropped, "NextId") == 9
            && ((IList)prop(dropped, "FinishedToday")).Count == 0 && ((IList)prop(book, "Plans")).Count == 2,
            "取消待办只去掉这一份，编号不回收，不进当天完工表");
        var again = (IList)prop(call("RestoredFields", new[] { dropped, (object)30 }), "Plans");
        Check(again.Count == 1 && (int)prop(again[0], "Id") == 8, "取消后当天不存档重读，计划也不会回来");
    }
}
