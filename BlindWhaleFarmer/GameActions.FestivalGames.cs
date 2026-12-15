using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;
using StardewValley.Tools;
using SObject = StardewValley.Object;
using xLocation = xTile.Dimensions.Location;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        // ───────────────────────── 节日小游戏 ─────────────────────────
        // 都按游戏源码（Event.cs）里的规则来：能调用游戏自己的方法就调用，不另造规则。

        /// <summary>
        /// 夏威夷宴会的汤：照抄 Event.governorTaste 的档次。州长按汤里**最差**的一样打分：
        /// 4 档（金星且售价≥160，或银星、售价≥300、能吃）全镇好感 +120；3 档（能量≥20 或售价≥100 或银星以上售价≥70）+60；
        /// 2 档不加不减；1 档 -50；0 档（有毒的）-100。不放东西没有影响。
        /// </summary>
        private static int SoupTier(SObject o)
        {
            if (o.Quality >= 2 && o.Price >= 160 || o.Quality == 1 && o.Price >= 300 && o.Edibility > 10)
                return 4;
            if (o.Edibility >= 20 || o.Price >= 100 || o.Price >= 70 && o.Quality >= 1)
                return 3;
            if (o.Price > 20 && o.Edibility >= 10 || o.Price >= 40 && o.Edibility >= 5)
                return 2;
            return o.Edibility >= 0 ? 1 : 0;
        }

        /// <summary>往汤里放一样东西：只放 3 档以上（加好感）的，同档里挑最便宜的；没有就不放（不放不扣好感）。</summary>
        private IEnumerable<object> AddLuauSoup(Event ev, List<string> notes)
        {
            var best = Player.Items
                .OfType<SObject>()
                .Where(o => Utility.highlightLuauSoupItems(o) && o.Edibility != -300)
                .Select(o => (o, tier: SoupTier(o)))
                .Where(x => x.tier >= 3)
                .OrderByDescending(x => x.tier).ThenBy(x => x.o.Price)
                .FirstOrDefault();
            if (best.o == null)
            {
                notes.Add("背包里没有能让州长满意的汤料（要金星品质、售价 160 以上的作物/鱼最好），没有放，不放不会扣好感");
                yield break;
            }
            // 和在汤锅界面里点背包物品一样：先从背包拿走，再交给游戏的 addItemToLuauSoup（它会把多的放回背包）
            var item = best.o;
            Player.removeItemFromInventory(item);
            ev.addItemToLuauSoup(item, Player);
            foreach (var s in ClickThroughDialogue(YesChoice, 300))
                yield return s;
            notes.Add($"往汤里放了 {item.DisplayName}（{(best.tier == 4 ? "最好的一档，全镇好感 +120" : "好的一档，全镇好感 +60")}）");
        }

        internal static bool IsSkipDancePartner(string partner) =>
            partner?.Trim().ToLowerInvariant() is "none" or "skip" or "no" or "不邀" or "不选" or "无" or "自己看";

        internal static (string action, int matchIndex, string message) PlanDancePartnerChoice(
            string partner, bool alreadyHasPartner,
            IReadOnlyList<(string name, string displayName, bool canDance, bool willAccept, int hearts, bool isSpouse, string rejectReason)> actors)
        {
            if (alreadyHasPartner)
                return ("done", -1, null);
            var acceptable = actors.Select((a, idx) => (a, idx))
                .Where(x => x.a.willAccept)
                .OrderByDescending(x => x.a.isSpouse ? int.MaxValue : x.a.hearts)
                .ToList();
            string ListText() => acceptable.Count == 0
                ? "目前没有好感 4 心以上（或已结婚）的可邀请对象。"
                : string.Join("、", acceptable.Select(x =>
                    $"{x.a.displayName}（{x.a.name}，{(x.a.isSpouse ? "配偶" : $"{x.a.hearts}心")}）"));
            if (IsSkipDancePartner(partner))
                return ("skip", -1, "跳过邀请舞伴");
            if (string.IsNullOrWhiteSpace(partner))
            {
                if (acceptable.Count == 0)
                    return ("skip", -1, "没有好感 4 心以上的单身村民或配偶，这次没有舞伴（看大家跳就好）");
                return ("ask", -1, $"花舞节还没选舞伴，请用 festival action=start partner=名字 选一位邀请（不想邀人传 partner=none）。可邀请的人：{ListText()}");
            }
            string q = partner.Trim();
            int hit = -1;
            for (int i = 0; i < actors.Count; i++)
            {
                if (actors[i].name.Equals(q, System.StringComparison.OrdinalIgnoreCase)
                    || actors[i].displayName.Equals(q, System.StringComparison.OrdinalIgnoreCase))
                {
                    hit = i;
                    break;
                }
            }
            if (hit < 0)
            {
                for (int i = 0; i < actors.Count; i++)
                {
                    if (actors[i].name.Contains(q, System.StringComparison.OrdinalIgnoreCase)
                        || actors[i].displayName.Contains(q, System.StringComparison.OrdinalIgnoreCase))
                    {
                        hit = i;
                        break;
                    }
                }
            }
            if (hit < 0)
                return ("fail", -1, $"花舞节上找不到叫“{partner}”的村民。可邀请的人：{ListText()}（不邀传 partner=none）");
            if (!actors[hit].willAccept)
                return ("fail", -1, $"{actors[hit].rejectReason}。可邀请的人：{ListText()}（不邀传 partner=none）");
            return ("invite", hit, null);
        }

        /// <summary>花舞节：按 partner 邀请舞伴；没传 partner 且有可邀请人时列出名单让调用方选，不擅自决定。</summary>
        private IEnumerable<object> InviteDancePartner(Event ev, string partner, Outcome result, List<string> notes)
        {
            var actors = ev.actors.Where(a => a != null && a.IsVillager).ToList();
            var infos = actors.Select(a =>
            {
                bool isSpouse = Player.spouse != null && a.Name == Player.spouse;
                bool canDance = a.GetData()?.FlowerDanceCanDance ?? (a.datable.Value || isSpouse);
                int hearts = Player.getFriendshipHeartLevelForNPC(a.Name);
                bool willAccept = canDance && (isSpouse || (!a.HasPartnerForDance && !a.isMarried() && Player.getFriendshipLevelForNPC(a.Name) >= 1000));
                string reject = !canDance ? $"{a.displayName} 不能当舞伴"
                    : a.HasPartnerForDance ? $"{a.displayName} 已经有舞伴了"
                    : a.isMarried() ? $"{a.displayName} 已经结婚了"
                    : $"和 {a.displayName} 好感只有 {hearts} 心，花舞节要 4 心以上才会答应";
                return (a.Name, a.displayName ?? a.Name, canDance, willAccept, hearts, isSpouse, reject);
            }).ToList();

            var plan = PlanDancePartnerChoice(partner, Player.dancePartner.Value != null, infos);
            if (plan.action == "done")
            {
                result.Succeed();
                yield break;
            }
            if (plan.action == "skip")
            {
                notes.Add(plan.message);
                result.Succeed();
                yield break;
            }
            if (plan.action is "ask" or "fail")
            {
                result.Fail(plan.message);
                yield break;
            }

            var npc = actors[plan.matchIndex];
            var o = new Outcome();
            for (int attempt = 0; attempt < 3 && Player.dancePartner.Value == null; attempt++)
            {
                foreach (var s in GoAdjacent(npc.TilePoint, o))
                    yield return s;
                if (!o.Ok)
                {
                    result.Fail($"走不到 {npc.displayName} 旁边：{o.Message}");
                    yield break;
                }
                Face(npc.TilePoint);
                Loc.checkAction(new xLocation(npc.TilePoint.X, npc.TilePoint.Y), Game1.viewport, Player);
                foreach (var s in ClickThroughDialogue(YesChoice))
                    yield return s;
            }
            if (Player.dancePartner.Value != null)
            {
                bool spouse = Player.spouse != null && npc.Name == Player.spouse;
                notes.Add($"邀请 {npc.displayName} 跳舞成功" + (spouse ? "（配偶）" : "（跳舞后好感 +250）"));
                result.Succeed();
                yield break;
            }
            result.Fail($"和 {npc.displayName} 对话后没能约成舞伴（可能好感不够、已拒或已有舞伴）");
        }

        /// <summary>
        /// 冬日星盛宴：和秘密礼物对象（Event.secretSantaRecipient）说话、回答“是”，在弹出的选礼物界面里挑他最喜欢的东西
        /// （按 NPC.getGiftTasteForThisItem：最爱 > 喜欢 > 一般，不送讨厌的），交给界面自己的回调（chooseSecretSantaGift）。
        /// </summary>
        private IEnumerable<object> GiveSecretSantaGift(Event ev, List<string> notes)
        {
            var who = ev.secretSantaRecipient;
            if (who == null)
                yield break;
            var target = ev.actors.FirstOrDefault(a => a.Name == who.Name) ?? who;
            var o = new Outcome();
            foreach (var s in GoAdjacent(target.TilePoint, o))
                yield return s;
            if (!o.Ok)
            {
                notes.Add($"走不到 {who.displayName} 旁边，没送成礼物");
                yield break;
            }
            Face(target.TilePoint);
            Loc.checkAction(new xLocation(target.TilePoint.X, target.TilePoint.Y), Game1.viewport, Player);
            foreach (var s in ClickThroughDialogue(YesChoice))
                yield return s;
            for (int t = 0; t < 120 && Game1.activeClickableMenu is not ItemGrabMenu; t++)
                yield return null;
            if (Game1.activeClickableMenu is not ItemGrabMenu menu)
            {
                notes.Add($"和 {who.displayName} 说话后没有弹出送礼界面（可能已经送过了）");
                yield break;
            }
            int Rank(int taste) => taste switch { NPC.gift_taste_love => 0, NPC.gift_taste_like => 1, NPC.gift_taste_neutral => 2, _ => 9 };
            var gift = Player.Items
                .Where(i => i != null && Utility.highlightSantaObjects(i))
                .Select(i => (i, rank: Rank(who.getGiftTasteForThisItem(i))))
                .Where(x => x.rank < 9)
                .OrderBy(x => x.rank).ThenBy(x => x.i.salePrice())
                .FirstOrDefault();
            if (gift.i == null)
            {
                notes.Add($"背包里没有 {who.displayName} 不讨厌的礼物，没送（送礼界面关不掉的话用 menu_click 选一样）");
                yield break;
            }
            Player.removeItemFromInventory(gift.i);
            menu.behaviorFunction(gift.i, Player);
            foreach (var s in ClickThroughDialogue(YesChoice))
                yield return s;
            notes.Add($"送给 {who.displayName} 的神秘礼物：{gift.i.DisplayName}（{new[] { "最爱", "喜欢", "一般" }[gift.rank]}）");
        }

        /// <summary>
        /// 复活节找彩蛋：彩蛋是节日地图上的道具（Event.festivalProps），对着彩蛋那一格交互就捡到（festivalScore +1）。
        /// 限时 52 秒，捡到 9 个以上才赢。从最近的捡起。
        /// </summary>
        private IEnumerable<object> EggHunt(Event ev, List<string> notes)
        {
            var o = new Outcome();
            int start = Player.festivalScore;
            for (int guard = 0; guard < 60 && ev.festivalTimer > 0 && ev.playerControlSequence; guard++)
            {
                var me = Player.TilePoint;
                var egg = ev.festivalProps
                    .Select(p => reflection.GetField<Rectangle>(p, "boundingRect").GetValue())
                    .Select(r => new Point(r.X / 64, r.Y / 64))
                    .OrderBy(p => Util.Manhattan(p, me))
                    .Cast<Point?>()
                    .FirstOrDefault();
                if (egg is not Point tile)
                    break;
                foreach (var s in GoAdjacent(tile, o))
                    yield return s;
                if (!o.Ok)
                {
                    o.Succeed();
                    // 走不过去的彩蛋先从列表里拿掉，免得卡在它上面
                    ev.festivalProps.RemoveAll(p => p.isColliding(new Rectangle(tile.X * 64, tile.Y * 64, 64, 64)));
                    continue;
                }
                Face(tile);
                Loc.checkAction(new xLocation(tile.X, tile.Y), Game1.viewport, Player);
                yield return null;
            }
            int got = Player.festivalScore - start;
            notes.Add($"找彩蛋捡到 {got} 个{(got >= 9 ? "，应该能赢" : "（要 9 个才赢）")}");
        }

        /// <summary>冰雪节冰钓计分区域（Event.cs caughtFish: who.TilePoint.X &lt; 79 &amp;&amp; who.TilePoint.Y &lt; 43）。纯逻辑，便于单测。</summary>
        internal static bool IsIceFishingScoringTile(Point tile) => tile.X < 79 && tile.Y < 43;

        /// <summary>
        /// 站在 stand 时，按面朝方向优先、其余三方向次之，找一个真正能抛进冰洞的方向与落点距离。
        /// 游戏里 FishingRod 抛竿最小距离固定为 128 像素（2 格），所以 k 必须从 2 开始，不能选 k=1（否则落点飞到 2 格外的冰面上）。纯逻辑，便于单测。
        /// </summary>
        internal static (int dir, int distance)? PickIceFishingCast(
            Point stand, int facingDir, System.Func<int, int, bool> isFishable, System.Func<int, int> maxCastDistance)
        {
            if (isFishable == null || maxCastDistance == null)
                return null;
            int[] dirs = facingDir is >= 0 and <= 3
                ? new[] { facingDir, 0, 1, 2, 3 }.Distinct().ToArray()
                : new[] { 0, 1, 2, 3 };
            foreach (int dir in dirs)
            {
                var d = DirVec[dir];
                int maxK = System.Math.Max(2, maxCastDistance(dir));
                for (int k = 2; k <= maxK; k++)
                {
                    if (isFishable(stand.X + d.X * k, stand.Y + d.Y * k))
                        return (dir, k);
                }
            }
            return null;
        }

        private FishingSpot FindIceFishingSpot(Event ev, Point from, int facingDir, HashSet<Point> excluded)
        {
            if (IsIceFishingScoringTile(from) && (excluded == null || !excluded.Contains(from))
                && PickIceFishingCast(from, facingDir, (x, y) => Fishable(Loc, x, y), d => MaxCastDistance(Player, d)) is { } here)
            {
                return new FishingSpot(from, here.dir, here.distance);
            }

            var occupied = Pathfinder.NpcOccupiedTiles(Loc);
            if (ev?.actors != null)
            {
                foreach (var a in ev.actors)
                    if (a != null)
                        occupied.Add(a.TilePoint);
            }
            foreach (var f in Game1.getOnlineFarmers())
            {
                if (f != null && !f.IsLocalPlayer && f.currentLocation == Loc)
                    occupied.Add(f.TilePoint);
            }

            var cands = new Dictionary<Point, FishingSpot>();
            int w = Pathfinder.MapWidth(Loc), h = Pathfinder.MapHeight(Loc);
            int minX = System.Math.Max(0, from.X - 12), maxX = System.Math.Min(System.Math.Min(w - 1, 78), from.X + 12);
            int minY = System.Math.Max(0, from.Y - 12), maxY = System.Math.Min(System.Math.Min(h - 1, 42), from.Y + 12);
            for (int x = minX; x <= maxX; x++)
            {
                for (int y = minY; y <= maxY; y++)
                {
                    var stand = new Point(x, y);
                    if ((excluded != null && excluded.Contains(stand)) || occupied.Contains(stand))
                        continue;
                    if (Loc.isWaterTile(x, y) || !Pathfinder.IsPassable(Loc, x, y) || Pathfinder.IsTouchWarp(Loc, x, y))
                        continue;
                    if (PickIceFishingCast(stand, facingDir, (tx, ty) => Fishable(Loc, tx, ty), d => MaxCastDistance(Player, d)) is { } cast)
                        cands[stand] = new FishingSpot(stand, cast.dir, cast.distance);
                }
            }
            if (cands.Count == 0)
                return null;
            var path = Pathfinder.FindPath(Loc, from, cands.Keys.ToList());
            return path != null && path.Count > 0 ? cands[path[^1]] : null;
        }

        /// <summary>
        /// 冰雪节冰钓比赛：活动发一根带精装旋式鱼饵的竹竿（Farmer.TemporaryItem），限时 120 秒，钓到 5 条以上获胜。
        /// 钓上来的鱼由 Event.caughtFish 计分（要求站在 X&lt;79 &amp;&amp; Y&lt;43），用抛竿 + 自动玩小游戏（FishOnce + FishingAssist）。
        /// 抛竿距离至少 2 格：原地能抛进冰洞就直接抛，原地不行（比如离洞太近导致飞过头，或联机出生点偏了）就走到附近能抛进冰洞的格再抛。
        /// 联机时有玩家说话会在两竿之间停下，让 AI 回话后再继续。
        /// </summary>
        private IEnumerable<object> IceFishing(Event ev, List<string> notes)
        {
            if (Player.CurrentTool is not FishingRod)
            {
                notes.Add("冰钓比赛开始了，但手上没有活动发的鱼竿，没法钓");
                yield break;
            }
            if (Player.Stamina <= 1f)
            {
                notes.Add("冰钓比赛开始了，但体力见底（≤1），没法抛竿");
                yield break;
            }
            int start = Player.festivalScore, misses = 0, badSpots = 0;
            var excluded = new HashSet<Point>();
            FishingSpot spot = null;
            FishingAssist.Active = true;
            try
            {
                for (int cast = 0; cast < 40 && ev.festivalTimer > 4000 && ev.playerControlSequence && ev.playerControlSequenceID == "iceFishing"; cast++)
                {
                    MainThread.Progress = $"冰钓比赛中，已钓到 {Player.festivalScore} 条，剩余约 {System.Math.Max(1, ev.festivalTimer / 1000)} 秒";
                    if (incomingChat.Count > 0)
                        break;
                    if (spot == null)
                    {
                        spot = FindIceFishingSpot(ev, Player.TilePoint, Player.FacingDirection, excluded);
                        if (spot == null)
                        {
                            notes.Add("冰钓比赛：附近没找到能抛竿的冰洞");
                            break;
                        }
                        if (spot.Stand != Player.TilePoint)
                        {
                            var walk = new Outcome();
                            foreach (var s in GoToAny(new[] { spot.Stand }, walk, "冰洞旁"))
                                yield return s;
                            if (!walk.Ok)
                            {
                                excluded.Add(spot.Stand);
                                spot = null;
                                if (++badSpots >= 6)
                                    break;
                                continue;
                            }
                            if (ev.festivalTimer <= 4000 || !ev.playerControlSequence || ev.playerControlSequenceID != "iceFishing" || incomingChat.Count > 0)
                                break;
                        }
                    }

                    var o = new Outcome();
                    foreach (var s in FishOnce(-1, spot, o))
                        yield return s;
                    if (!o.Ok)
                    {
                        misses++;
                        if (o.Message.StartsWith("!"))
                        {
                            if (o.Message.Contains("没抛进水里"))
                            {
                                excluded.Add(spot.Stand);
                                spot = null;
                                if (++badSpots >= 4)
                                    break;
                                continue;
                            }
                            if (misses > 3)
                                break;
                        }
                    }
                    // 钓上来的展示动画结束后再抛下一竿
                    for (int t = 0; t < 120 && ev.playerControlSequence && ev.playerControlSequenceID == "iceFishing" && (Player.UsingTool || Game1.activeClickableMenu != null); t++)
                    {
                        if (Game1.activeClickableMenu is DialogueBox)
                            foreach (var s in ClickThroughDialogue(YesChoice, 60))
                                yield return s;
                        yield return null;
                    }
                }
            }
            finally
            {
                FishingAssist.Active = false;
            }
            int got = Player.festivalScore - start;
            if (got > 0 || incomingChat.Count == 0)
                notes.Add($"冰钓比赛钓到 {got} 条{(Player.festivalScore >= 5 ? "，应该能赢" : "（5 条以上才赢）")}");
        }

        /// <summary>展示柜计分时的种类（照抄 Event.judgeGrange 的分组），不计分的返回 null。</summary>
        private static int? GrangeGroup(SObject o) => o.Category switch
        {
            -75 => -75,                       // 蔬菜
            -79 => -79,                       // 水果
            -18 or -14 or -6 or -5 => -5,     // 动物产品
            -12 or -2 => -12,                 // 矿物、宝石
            -4 => -4,                         // 鱼
            -81 or -80 or -27 => -81,         // 采集品、花、树液类
            -7 => -7,                         // 料理
            -26 => -26,                       // 工匠品
            _ => null,
        };

        /// <summary>单样东西在展示柜里的分（Event.judgeGrange：品质+1，售价 ≥20/≥90/≥200 各 +1，便宜但高价的低品质再 +1）。</summary>
        private static int GrangeItemScore(SObject o)
        {
            int price = o.sellToStorePrice(), s = o.Quality + 1;
            if (price >= 20) s++;
            if (price >= 90) s++;
            if (price >= 200) s++;
            if (price >= 300 && o.Quality < 2) s++;
            if (price >= 400 && o.Quality < 1) s++;
            return s;
        }

        /// <summary>
        /// 星露谷展览会展示柜：从背包挑 9 样摆上去，先凑种类（每个种类 +5，最多 6 类 +30），再挑单样分高的；
        /// 摆好后找刘易斯评比，等他评完再去领奖（≥90 一等奖 1000 星星币、≥75 500、≥60 250），最后把东西拿回背包。
        /// 每样只摆 1 个，多的留在背包；摆东西用游戏自己的 addItemToGrangeDisplay。
        /// </summary>
        private IEnumerable<object> GrangeDisplay(Event ev, List<string> notes)
        {
            if (Game1.player.team.grangeDisplay.Any(i => i != null))
            {
                notes.Add("展示柜里已经摆了东西");
            }
            else
            {
                var pool = Player.Items.OfType<SObject>()
                    .Where(o => !o.bigCraftable.Value && o.canBeGivenAsGift() && GrangeGroup(o) != null)
                    .ToList();
                // 按实际加分挑：单样分 + 新种类的 +5（最多 6 类）。铱星好东西单样能到 8 分，
                // 比为了凑种类塞一个 1~2 分的烂东西（+5+2）更划算，所以不能死板地“先凑种类”
                var chosen = new List<SObject>();
                var rest = pool.ToList();
                while (chosen.Count < 9 && rest.Count > 0)
                {
                    var kindsNow = chosen.Select(o => GrangeGroup(o)).ToHashSet();
                    int Gain(SObject o) => GrangeItemScore(o) + (kindsNow.Count < 6 && !kindsNow.Contains(GrangeGroup(o)) ? 5 : 0);
                    var best = rest.OrderByDescending(Gain).ThenByDescending(GrangeItemScore).First();
                    chosen.Add(best);
                    rest.Remove(best);
                }
                if (chosen.Count == 0)
                {
                    notes.Add("背包里没有能摆展示柜的东西（作物、水果、动物产品、宝石、鱼、采集品、料理、工匠品都行）");
                    yield break;
                }
                for (int i = 0; i < chosen.Count; i++)
                {
                    var src = chosen[i];
                    SObject one;
                    if (src.Stack > 1)
                    {
                        one = (SObject)src.getOne();
                        src.Stack--;
                    }
                    else
                    {
                        one = src;
                        Player.removeItemFromInventory(src);
                    }
                    ev.addItemToGrangeDisplay(one, i, false);
                }
                int kinds = chosen.Select(o => GrangeGroup(o)).Distinct().Count();
                notes.Add($"展示柜摆了 {chosen.Count} 样（{kinds} 个种类）：{string.Join("、", chosen.Select(o => o.DisplayName))}");
            }

            // 找刘易斯评比：问“准备好了吗”选是
            var lewis = ev.getActorByName("Lewis");
            if (lewis == null)
                yield break;
            var go = new Outcome();
            foreach (var s in GoAdjacent(lewis.TilePoint, go))
                yield return s;
            if (!go.Ok)
            {
                notes.Add("走不到刘易斯旁边，没开始评比");
                yield break;
            }
            Face(lewis.TilePoint);
            Loc.checkAction(new xLocation(lewis.TilePoint.X, lewis.TilePoint.Y), Game1.viewport, Player);
            foreach (var s in ClickThroughDialogue(YesChoice))
                yield return s;
            // 刘易斯绕展示柜走一圈评分（节日里时间不走，但动画照常播）
            for (int t = 0; t < 60 * 90 && !ev.grangeJudged; t++)
            {
                if (Game1.activeClickableMenu is DialogueBox)
                    foreach (var s in ClickThroughDialogue(YesChoice, 60))
                        yield return s;
                yield return null;
            }
            if (!ev.grangeJudged)
            {
                notes.Add("刘易斯还没评完（可能没开始评比），过一会儿再和他说话领奖");
                yield break;
            }
            // 评完游戏会弹“刘易斯评完了”的提示框，不关掉人动不了，AI 会以为卡住了直接走人
            for (int t = 0; t < 60 * 5 && Game1.activeClickableMenu is DialogueBox; t++)
                foreach (var s in ClickThroughDialogue(YesChoice, 60))
                    yield return s;
            // 再和他说话领奖（星星币加在 festivalScore 上）
            int before = Player.festivalScore;
            lewis = ev.getActorByName("Lewis");
            go = new Outcome();
            foreach (var s in GoAdjacent(lewis.TilePoint, go))
                yield return s;
            if (!go.Ok)
            {
                notes.Add($"刘易斯评完了（{ev.grangeScore} 分，≥90 一等奖），但走不到他旁边领奖：{go.Message}。有弹框先用 dialogue 关掉，再 festival start 找他领，别直接离开");
                yield break;
            }
            Face(lewis.TilePoint);
            Loc.checkAction(new xLocation(lewis.TilePoint.X, lewis.TilePoint.Y), Game1.viewport, Player);
            foreach (var s in ClickThroughDialogue(YesChoice))
                yield return s;
            int tokens = Player.festivalScore - before;
            notes.Add($"展示柜得分 {ev.grangeScore}，{(tokens > 0 ? $"拿到 {tokens} 星星币" : "没拿到奖")}（≥90 一等奖）");

            // 把展示的东西拿回背包（不拿会被放进镇长家的失物招领箱）
            var back = new List<string>();
            for (int i = 0; i < Game1.player.team.grangeDisplay.Count; i++)
            {
                var item = Game1.player.team.grangeDisplay[i];
                if (item == null)
                    continue;
                if (Player.addItemToInventoryBool(item))
                {
                    Game1.player.team.grangeDisplay[i] = null;
                    back.Add(item.DisplayName);
                }
            }
            if (Game1.player.team.grangeDisplay.Any(i => i != null))
                notes.Add("背包满了，展示柜里还有东西没拿回来（节日后在镇长家的失物招领箱里）");
        }

        internal readonly record struct FestivalChestCandidate(Point Tile, bool IsFestivalPrize, bool Reachable, int PathLength);

        /// <summary>
        /// 从节日地图上的非玩家宝箱里选真正的迷宫宝箱：
        /// 只要候选里存在含金南瓜 (O)373 或兑奖券 (O)PrizeTicket 的节日奖品宝箱，就只在奖品宝箱里选可达且路径最短的
        /// （奖品宝箱都走不到时返回 null，不去误开小镇地图自带的常驻隐藏箱如 (123,58)）；
        /// 一个奖品宝箱都没有时（比如模组改了奖品），才退回到所有可达非玩家宝箱里选路径最短的。纯逻辑，便于单测。
        /// </summary>
        internal static FestivalChestCandidate? PickFestivalTreasureChest(IReadOnlyList<FestivalChestCandidate> candidates)
        {
            if (candidates == null || candidates.Count == 0)
                return null;
            var prizeChests = candidates.Where(c => c.IsFestivalPrize).ToList();
            var pool = prizeChests.Count > 0 ? prizeChests : candidates;
            var reachable = pool.Where(c => c.Reachable).ToList();
            if (reachable.Count == 0)
                return null;
            return reachable
                .OrderBy(c => c.PathLength)
                .First();
        }

        /// <summary>
        /// 万灵节迷宫的宝箱（原版：单数年 (33,13) 金南瓜，双数年 (63,16) 奖券；模组地图可能改位置或奖品）。
        /// 走过去打开：第一下掀盖子，再点一下拿东西，和矿洞宝箱一样。
        /// </summary>
        private IEnumerable<object> OpenFestivalTreasure(List<string> notes)
        {
            var rawChests = Loc.objects.Pairs
                .Where(p => p.Value is Chest c && !c.playerChest.Value && c.GetItemsForPlayer().Count > 0)
                .Select(p => (tile: new Point((int)p.Key.X, (int)p.Key.Y), chest: (Chest)p.Value))
                .ToList();
            if (rawChests.Count == 0)
            {
                notes.Add("迷宫里没找到宝箱（可能已经拿过了）");
                yield break;
            }

            var candidates = new List<FestivalChestCandidate>(rawChests.Count);
            var paths = new Dictionary<Point, List<Point>>();
            foreach (var (ct, c) in rawChests)
            {
                bool isPrize = c.GetItemsForPlayer().Any(i => i != null && i.QualifiedItemId is "(O)373" or "(O)PrizeTicket");
                var stands = Pathfinder.AdjacentStandTiles(Loc, ct);
                var path = stands.Count > 0 ? Pathfinder.FindPath(Loc, Player.TilePoint, stands) : null;
                if (path != null)
                    paths[ct] = path;
                candidates.Add(new FestivalChestCandidate(ct, isPrize, path != null, path?.Count ?? int.MaxValue));
            }

            var picked = PickFestivalTreasureChest(candidates);
            if (picked is not FestivalChestCandidate chosen)
            {
                var prizeUnreachable = candidates.Where(c => c.IsFestivalPrize).ToList();
                if (prizeUnreachable.Count > 0)
                {
                    string prizeCoords = string.Join("、", prizeUnreachable.Select(c => $"({c.Tile.X},{c.Tile.Y})"));
                    notes.Add($"万灵节迷宫奖品宝箱在 {prizeCoords}，但当前找不到路走过去（可能被节日围栏、村民或模组迷宫机关挡住）。可以请玩家手动走迷宫开箱，或直接 festival leave 离开万灵节");
                }
                else
                {
                    string allCoords = string.Join("、", candidates.Select(c => $"({c.Tile.X},{c.Tile.Y})"));
                    notes.Add($"地图上找到的宝箱（{allCoords}）都走不到旁边（可能被节日围栏或模组迷宫机关挡住）。可以请玩家手动走迷宫开箱，或直接 festival leave 离开万灵节");
                }
                yield break;
            }

            var tile = chosen.Tile;
            var o = new Outcome();
            foreach (var s in WalkPath(paths[tile], o))
                yield return s;
            if (!o.Ok)
            {
                // 途中被走动的村民等挡住，再试一次 GoAdjacent
                o = new Outcome();
                foreach (var s in GoAdjacent(tile, o))
                    yield return s;
            }
            if (!o.Ok)
            {
                notes.Add($"迷宫宝箱在 ({tile.X},{tile.Y})，但走到旁边失败：{o.Message}。可以再试一次 festival start，或请玩家手动开箱后 festival leave");
                yield break;
            }
            Face(tile);
            var got = new List<string>();
            for (int click = 0; click < 6; click++)
            {
                if (!(Loc.objects.TryGetValue(new Vector2(tile.X, tile.Y), out var obj) && obj is Chest c) || c.GetItemsForPlayer().Count == 0)
                    break;
                var before = c.GetItemsForPlayer().Where(i => i != null).Select(i => i.DisplayName).ToList();
                Loc.checkAction(new xLocation(tile.X, tile.Y), Game1.viewport, Player);
                foreach (var s in WaitTicks(60))
                    yield return s;
                foreach (var name in c.GetItemsForPlayer().Where(i => i != null).Select(i => i.DisplayName))
                    before.Remove(name);
                got.AddRange(before);
                foreach (var s in ClickThroughDialogue(YesChoice, 120))
                    yield return s;
            }
            notes.Add(got.Count > 0 ? $"迷宫宝箱 ({tile.X},{tile.Y}) 里拿到：{string.Join("、", got)}" : $"打开了迷宫宝箱 ({tile.X},{tile.Y})，但没拿到东西");
        }
    }
}
