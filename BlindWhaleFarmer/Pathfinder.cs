using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Locations;

namespace BlindWhaleFarmer
{
    /// <summary>基于格子的 A* 寻路（四方向）。</summary>
    internal static class Pathfinder
    {
        public static readonly Point[] Dirs = { new(0, -1), new(1, 0), new(0, 1), new(-1, 0) };
        public static readonly Point[] DiagonalDirs = { new(1, 1), new(1, -1), new(-1, 1), new(-1, -1) };

        public static int MapWidth(GameLocation loc) => loc.Map.Layers[0].LayerWidth;
        public static int MapHeight(GameLocation loc) => loc.Map.Layers[0].LayerHeight;

        private static readonly Rectangle IslandSouthTurtle1 = new(1088, 0, 192, 192);
        private static readonly Rectangle IslandSouthTurtle2 = new(0, 640, 256, 256);
        private static readonly Rectangle IslandNorthBoulder = new(1344, 3008, 128, 64);
        private static readonly Rectangle MountainLandslide = new(3200, 256, 192, 320);
        private static readonly Rectangle MountainRailroadBlock = new(512, 0, 256, 320);
        private static readonly Rectangle DesertMerchantBounds = new(2112, 1280, 836, 280);
        private static readonly FieldInfo BeachOldMarinerField = typeof(Beach).GetField("oldMariner", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo MountainLandslideField = typeof(Mountain).GetField("landslide", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo MountainRailroadBlockedField = typeof(Mountain).GetField("railroadAreaBlocked", BindingFlags.Instance | BindingFlags.NonPublic);

        // 这两个字段不存档：读档时山地图在 stats 读进来之前就建好了，构造时按 DaysPlayed=0 算成“还堵着”，
        // 要等第一次进山（resetLocalState）或过一天（DayUpdate）才改回来（Mountain.cs）。所以再按天数核一遍：
        // 第 5 天起滑坡一定清开、第 31 天起铁路路障一定清开（碎影：第 6 年刚读档从农场去矿洞被说滑坡没清）
        internal static bool IsMountainLandslide(Mountain m) =>
            LandslideStillThere((MountainLandslideField?.GetValue(m) as Netcode.NetBool)?.Value ?? false, Game1.stats.DaysPlayed);

        internal static bool LandslideStillThere(bool field, uint daysPlayed) => field && daysPlayed < 5;

        internal static bool RailroadBlockStillThere(bool field, uint daysPlayed) => field && daysPlayed < 31;

        internal static bool IsMountainRailroadBlocked(Mountain m) =>
            RailroadBlockStillThere((MountainRailroadBlockedField?.GetValue(m) as Netcode.NetBool)?.Value ?? false, Game1.stats.DaysPlayed);

        /// <summary>纯逻辑判定：姜岛南边乌龟是否挡住给定碰撞矩形（对照 IslandSouth.cs:274,276,519-529）。</summary>
        internal static bool IsBlockedByIslandSouthTurtles(Rectangle rect, bool exitsBlocked, bool westernTurtleMoved) =>
            (exitsBlocked && rect.Intersects(IslandSouthTurtle1))
            || (!westernTurtleMoved && rect.Intersects(IslandSouthTurtle2));

        /// <summary>
        /// 6 个地图子类重写的是 6 参数 isCollidingPosition，不会被带 pathfinding 参数的重载调用。
        /// 对照源码逐一检查其专有阻挡矩形（无推 NPC/晃草副作用）：
        /// IslandSouth（乌龟）、IslandNorth（洞口巨石）、Mountain（山体滑坡/铁路路障）、Desert（沙漠商人）、Railroad（行驶列车）、Beach（老水手）。
        /// </summary>
        internal static bool IsBlockedByLocationSpecial(GameLocation loc, Rectangle rect)
        {
            switch (loc)
            {
                case IslandSouth isouth:
                {
                    bool exitsBlocked = !(Game1.MasterPlayer?.hasOrWillReceiveMail("Island_FirstParrot") ?? false);
                    return IsBlockedByIslandSouthTurtles(rect, exitsBlocked, isouth.westernTurtleMoved.Value);
                }
                case IslandNorth inorth:
                    return !inorth.caveOpened.Value && rect.Intersects(IslandNorthBoulder);
                case Mountain mountain:
                    return (IsMountainLandslide(mountain) && rect.Intersects(MountainLandslide))
                        || (IsMountainRailroadBlocked(mountain) && rect.Intersects(MountainRailroadBlock));
                case Desert:
                    return rect.Intersects(DesertMerchantBounds);
                case Railroad railroad:
                    return !Game1.eventUp && railroad.train.Value != null && railroad.train.Value.getBoundingBox().Intersects(rect);
                case Beach beach:
                    return BeachOldMarinerField?.GetValue(beach) is NPC mariner && rect.Intersects(mariner.GetBoundingBox());
                default:
                    return false;
            }
        }

        /// <summary>纯逻辑：计算农夫（步行或骑马）站在 (x, y) 时的碰撞箱。骑马时宽度为马的 96px（占 1.5 格，向右探入 x+1）。</summary>
        internal static Rectangle TileBox(int x, int y, int farmerSpriteHeight, bool ridingHorse)
        {
            if (ridingHorse)
                return new Rectangle(x * 64 + 8, y * 64 + 16, 96, 32);
            int top = farmerSpriteHeight - 32;
            return new Rectangle(x * 64 + 8, y * 64 + top, 48, 32);
        }

        /// <summary>纯逻辑：骑马走向目标格时，若按骑马碰撞箱不可站、但按步行碰撞箱可站，应先下马改步行直达目标格本身。</summary>
        internal static bool ShouldDismountForTarget(bool ridingHorse, bool passableOnHorse, bool passableOnFoot) =>
            ridingHorse && !passableOnHorse && passableOnFoot;

        /// <summary>农夫站在这格时的碰撞箱（和 Farmer.GetBoundingBox 一样，骑马时用马的碰撞箱；可传 ridingHorse 覆盖）。</summary>
        internal static Rectangle FarmerTileBox(int x, int y, bool? ridingHorse = null)
        {
            bool riding = ridingHorse ?? (Game1.player?.isRidingHorse() ?? false);
            int spriteHeight = Game1.player?.Sprite != null ? Game1.player.Sprite.getHeight() : 32;
            return TileBox(x, y, spriteHeight, riding);
        }

        /// <summary>停着的马/宠物在寻路时的额外步数惩罚：有空位时绕开，窄路绕不过去时仍允许挤过去（原版步行可挤过宠物 750ms / 马 1500ms）。</summary>
        internal const int HorsePetPenalty = 10;

        /// <summary>纯逻辑：找出地图上所有与给定碰撞箱相交的格子（马和宠物宽 96px，可能跨两格）。</summary>
        internal static HashSet<Point> TilesIntersectingBoxes(IEnumerable<Rectangle> boxes, int mapWidth, int mapHeight, bool ridingHorse = false, int farmerSpriteHeight = 32)
        {
            var result = new HashSet<Point>();
            if (boxes == null)
                return result;
            foreach (var box in boxes)
            {
                if (box.IsEmpty)
                    continue;
                int minX = Math.Max(0, (box.Left - 104) / 64);
                int maxX = Math.Min(mapWidth - 1, box.Right / 64);
                int minY = Math.Max(0, (box.Top - 64) / 64);
                int maxY = Math.Min(mapHeight - 1, box.Bottom / 64);
                for (int x = minX; x <= maxX; x++)
                {
                    for (int y = minY; y <= maxY; y++)
                    {
                        if (TileBox(x, y, farmerSpriteHeight, ridingHorse).Intersects(box))
                            result.Add(new Point(x, y));
                    }
                }
            }
            return result;
        }

        /// <summary>纯逻辑：从候选站位中排除被 NPC/马/宠物碰撞箱占住的格子。allowFallback 为 true 且全部被占时回退返回原列表。</summary>
        internal static List<Point> FilterUnoccupiedStandTiles(IReadOnlyList<Point> candidates, IReadOnlySet<Point> occupied, bool allowFallback)
        {
            if (candidates == null || candidates.Count == 0)
                return new List<Point>();
            if (occupied == null || occupied.Count == 0)
                return candidates is List<Point> l ? new List<Point>(l) : candidates.ToList();
            var free = new List<Point>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                if (!occupied.Contains(candidates[i]))
                    free.Add(candidates[i]);
            }
            if (free.Count == 0 && allowFallback)
                return candidates is List<Point> l2 ? new List<Point>(l2) : candidates.ToList();
            return free;
        }

        /// <summary>收集当前地图上所有会挡住农夫的 NPC（含马、宠物、钓鱼节参赛者等，不含自己正在骑的马）碰撞箱覆盖的格子。</summary>
        internal static HashSet<Point> NpcOccupiedTiles(GameLocation loc)
        {
            var result = new HashSet<Point>();
            if (loc?.characters == null || loc.characters.Count == 0)
                return result;
            var boxes = new List<Rectangle>();
            var myMount = Game1.player?.mount;
            foreach (var c in loc.characters)
            {
                if (c == null || c.IsInvisible || c.farmerPassesThrough || c == myMount)
                    continue;
                var bb = c.GetBoundingBox();
                if (!bb.IsEmpty)
                    boxes.Add(bb);
            }
            if (boxes.Count == 0)
                return result;
            bool riding = Game1.player?.isRidingHorse() ?? false;
            int spriteHeight = Game1.player?.Sprite != null ? Game1.player.Sprite.getHeight() : 32;
            return TilesIntersectingBoxes(boxes, MapWidth(loc), MapHeight(loc), riding, spriteHeight);
        }

        /// <summary>判断格子上是否有会挡住农夫的 NPC（含马、宠物、钓鱼节 NPC，不含自己正在骑的马）。</summary>
        internal static NPC BlockingNpcAt(GameLocation loc, Point tile)
        {
            if (loc?.characters == null)
                return null;
            var rect = FarmerTileBox(tile.X, tile.Y);
            var myMount = Game1.player?.mount;
            foreach (var c in loc.characters)
            {
                if (c == null || c.IsInvisible || c.farmerPassesThrough || c == myMount)
                    continue;
                if (c.GetBoundingBox().Intersects(rect))
                    return c;
            }
            return null;
        }

        /// <summary>判断格子上是否有停着的马（不含自己正在骑的马）或不可直接穿过的宠物。</summary>
        internal static NPC BlockingHorseOrPetAt(GameLocation loc, Point tile)
        {
            if (loc?.characters == null)
                return null;
            var rect = FarmerTileBox(tile.X, tile.Y);
            var myMount = Game1.player?.mount;
            foreach (var c in loc.characters)
            {
                if (c == null || c.IsInvisible || c.farmerPassesThrough)
                    continue;
                if (c is Horse h && h != myMount && h.GetBoundingBox().Intersects(rect))
                    return h;
                if (c is Pet p && p.GetBoundingBox().Intersects(rect))
                    return p;
            }
            return null;
        }

        /// <summary>纯逻辑：判断碰撞箱是否落在姜岛吊桥（SuspensionBridge）可通行桥面内（对照 GameLocation.cs:2554）。</summary>
        internal static bool IsOnSuspensionBridge(Rectangle rect, IEnumerable<Rectangle> bridgeBounds) =>
            bridgeBounds != null && bridgeBounds.Any(b =>
                !b.IsEmpty && rect.Right >= b.X && rect.Left <= b.Right && rect.Top >= b.Top && rect.Bottom <= b.Bottom);

        /// <summary>
        /// 纯逻辑：骑马状态下原版 Farmer.collideWith(Fence) 会按当前朝向把马尾后侧的围栏放行（还附带调用 mount.squeezeForGate），
        /// 导致任意位于玩家右侧（面朝左）或左侧（面朝右）的实心围栏格在 IsPassable 里被误判成可站格。
        /// 仅在玩家处于骑马状态时提前拦截目标格上不可通行的围栏（栅栏门仍由 GateAt 在 StepPassable/ComputeReachableTiles 中优先放行）。
        /// </summary>
        internal static bool IsSolidFenceWhileMounted(bool playerMounted, bool isFence, bool fencePassable) =>
            playerMounted && isFence && !fencePassable;

        /// <summary>农夫能否站在这一格。用的是农夫站在这格时的碰撞箱（和 Farmer.GetBoundingBox 一样；可传 ridingHorse 覆盖步行/骑马碰撞箱）。</summary>
        public static bool IsPassable(GameLocation loc, int x, int y, bool? ridingHorse = null)
        {
            if (!loc.isTileOnMap(x, y))
                return false;
            var player = Game1.player;
            if ((player?.isRidingHorse() ?? false)
                && loc.objects.TryGetValue(new Vector2(x, y), out var fenceObj)
                && IsSolidFenceWhileMounted(true, fenceObj is Fence, fenceObj is Fence f && f.isPassable()))
                return false;
            // Farmer.GetBoundingBox = (X+8, Y+精灵高-32, 48, 32)，站在格子上时 Position = 格子左上角，碰撞箱是这格的上半截。
            // 以前写成 y*64+32，下边缘正好压到下一行（Bottom/64 = y+1），等于每格都顺带检查下面一格，
            // 海滩木栈道这种下面一排是栏杆的地方就会被误判成走不通。
            var rect = FarmerTileBox(x, y, ridingHorse);
            if (IsBlockedByLocationSpecial(loc, rect))
                return false;
            // 姜岛吊桥：农夫还没踏上桥时 farmer.onBridge=false，原版 isCollidingPosition 会把桥下水面判成碰撞；桥面本身可通行
            if (loc is IslandNorth inorth && inorth.suspensionBridges?.Count > 0
                && IsOnSuspensionBridge(rect, inorth.suspensionBridges.Select(b => b.bridgeBounds)))
                return true;
            if (loc is IslandSecret isec && isec.suspensionBridges?.Count > 0
                && IsOnSuspensionBridge(rect, isec.suspensionBridges.Select(b => b.bridgeBounds)))
                return true;
            // pathfinding + skipCollisionEffects：只做检测，不触发推开 NPC、草晃动等副作用；NPC 不算障碍（会走开）
            // 站在吊桥上时（farmer.bridge != null && farmer.onBridge），GameLocation.isCollidingPosition(2554) 会把与桥横向重叠、
            // 纵向在桥面外的整列格子都判成碰撞，导致寻路被竖向截断。这里只临时清空普通字段 bridge，不动联机同步字段 onBridge。
            var savedBridge = player?.bridge;
            if (savedBridge != null)
                player.bridge = null;
            try
            {
                return !loc.isCollidingPosition(rect, Game1.viewport, true, 0, false, player,
                    pathfinding: true, projectile: false, ignoreCharacterRequirement: false, skipCollisionEffects: true);
            }
            finally
            {
                if (savedBridge != null)
                    player.bridge = savedBridge;
            }
        }

        /// <summary>踩上去就会触发传送的格子（TouchAction Warp / MagicWarp / LoadMap）。寻路时绕开，除非它就是目的地。</summary>
        public static bool IsTouchWarp(GameLocation loc, int x, int y)
        {
            string touch = loc.doesTileHaveProperty(x, y, "TouchAction", "Back");
            return IsTouchWarpAction(touch);
        }

        /// <summary>判断一条 TouchAction 字符串是不是踩上去就传走的动作（Warp / MagicWarp / SVE 的 LoadMap）。</summary>
        internal static bool IsTouchWarpAction(string touch)
        {
            if (string.IsNullOrWhiteSpace(touch))
                return false;
            var verb = touch.TrimStart().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            return verb.Equals("Warp", StringComparison.OrdinalIgnoreCase)
                || verb.Equals("MagicWarp", StringComparison.OrdinalIgnoreCase)
                || verb.Equals("LoadMap", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>按地图总格数给大地图（如 SVE 156x156 / 240x156、IF2R 163x156）放宽探索上限。</summary>
        internal static int MapNodeBudget(GameLocation loc, int minNodes, int cap = 120000)
        {
            if (loc?.Map?.Layers == null || loc.Map.Layers.Count == 0)
                return minNodes;
            long area = (long)MapWidth(loc) * MapHeight(loc);
            int scaled = area > int.MaxValue ? cap : (int)Math.Min(cap, Math.Max(minNodes, area * 2));
            return scaled;
        }

        /// <summary>
        /// 关着的室内门（Buildings 层 Action "Door [主人…]"）。关门时那格有碰撞，开门后才能走。
        /// 返回 Action 拆开后的参数（第 0 个是 "Door"），不是关着的门返回 null。
        /// </summary>
        public static string[] ClosedDoor(GameLocation loc, Point p)
        {
            if (!loc.interiorDoors.TryGetValue(p, out bool isOpen) || isOpen)
                return null;
            string action = loc.doesTileHaveProperty(p.X, p.Y, "Action", "Buildings");
            if (action == null || !action.StartsWith("Door"))
                return null;
            return ArgUtility.SplitBySpace(action);
        }

        /// <summary>室内门（不管开着还是关着）的 Action 参数（第 0 个是 "Door"），不是室内门返回 null。</summary>
        public static string[] InteriorDoor(GameLocation loc, Point p)
        {
            if (!loc.interiorDoors.ContainsKey(p))
                return null;
            string action = loc.doesTileHaveProperty(p.X, p.Y, "Action", "Buildings");
            return action != null && action.StartsWith("Door") ? ArgUtility.SplitBySpace(action) : null;
        }

        /// <summary>和 GameLocation.performAction 的 "Door" 一样：没写主人随便开；写了主人要有 2 心好感或以前开过。</summary>
        public static bool CanOpenDoor(GameLocation loc, string[] door)
        {
            if (door.Length <= 1)
                return true;
            for (int i = 1; i < door.Length; i++)
            {
                if (Game1.player.getFriendshipHeartLevelForNPC(door[i]) >= 2 || Game1.player.mailReceived.Contains("doorUnlock" + door[i]))
                    return true;
                if (door[i] == "Sebastian" && loc.IsGreenRainingHere() && Game1.year == 1)
                    return true;
            }
            return false;
        }

        /// <summary>这一格上的栅栏门（开着关着都算）；没有返回 null。关着的门走到跟前可以点开，所以寻路当它能走。</summary>
        public static Fence GateAt(GameLocation loc, Point p) =>
            loc.objects.TryGetValue(new Vector2(p.X, p.Y), out var o) && o is Fence f && f.isGate.Value && f.health.Value > 1f ? f : null;

        /// <summary>寻路时这一格能不能踩：能开的门算能走；传送格只在它就是目的地时才踩。</summary>
        private static bool StepPassable(GameLocation loc, Point p, HashSet<Point> goalSet, bool throughLockedDoors)
        {
            if (p.X < 0 || p.Y < 0 || p.X >= MapWidth(loc) || p.Y >= MapHeight(loc))
                return false;
            // 自己开不了的门，开着也当锁着：村民刚推开的卧室门（比如晚上德米特里厄斯进卧室）一会儿就自己关上，
            // 好感不够的玩家走到跟前就被拦下
            if (InteriorDoor(loc, p) is { } door)
            {
                if (!CanOpenDoor(loc, door))
                    return throughLockedDoors;
                if (ClosedDoor(loc, p) != null)
                    return true;
            }
            if (GateAt(loc, p) != null)
                return true;
            return (IsPassable(loc, p.X, p.Y) || BlockedOnlyByAnimal(loc, p.X, p.Y)) && (goalSet.Contains(p) || !IsTouchWarp(loc, p.X, p.Y));
        }

        private static bool StepPassableWithWidth(GameLocation loc, Point p, HashSet<Point> goalSet, bool throughLockedDoors, bool? ridingHorse)
        {
            if (ridingHorse == null)
                return StepPassable(loc, p, goalSet, throughLockedDoors);
            if (p.X < 0 || p.Y < 0 || p.X >= MapWidth(loc) || p.Y >= MapHeight(loc))
                return false;
            if (InteriorDoor(loc, p) is { } door)
            {
                if (!CanOpenDoor(loc, door))
                    return throughLockedDoors;
                if (ClosedDoor(loc, p) != null)
                    return true;
            }
            if (GateAt(loc, p) != null)
                return true;
            return (IsPassable(loc, p.X, p.Y, ridingHorse) || BlockedOnlyByAnimal(loc, p.X, p.Y, ridingHorse))
                && (goalSet.Contains(p) || !IsTouchWarp(loc, p.X, p.Y));
        }

        /// <summary>
        /// 找不到路时用：从 start 出发能走到多少格（最多数到 maxNodes），以及其中离 goals 最近的一格。
        /// </summary>
        public static (int Reachable, Point Closest, int Distance) Explore(GameLocation loc, Point start, ICollection<Point> goals, int maxNodes = 20000)
        {
            maxNodes = MapNodeBudget(loc, maxNodes, 60000);
            var goalSet = new HashSet<Point>(goals);
            var seen = new HashSet<Point> { start };
            var queue = new Queue<Point>();
            queue.Enqueue(start);
            Point closest = start;
            int best = int.MaxValue;
            while (queue.Count > 0 && seen.Count < maxNodes)
            {
                var cur = queue.Dequeue();
                foreach (var g in goalSet)
                {
                    int dist = Math.Abs(g.X - cur.X) + Math.Abs(g.Y - cur.Y);
                    if (dist < best)
                    {
                        best = dist;
                        closest = cur;
                    }
                }
                foreach (var d in Dirs)
                {
                    var next = new Point(cur.X + d.X, cur.Y + d.Y);
                    if (!seen.Contains(next) && StepPassable(loc, next, goalSet, false))
                    {
                        seen.Add(next);
                        queue.Enqueue(next);
                    }
                }
            }
            return (seen.Count, closest, best);
        }

        /// <summary>
        /// 火山传送带房间里的尖刺机关（Spiker）打不死，人站到它那条直线上它就冲过来撞人。
        /// 它所在的格子和它来回滑的那条轨道算“危险格”，寻路时多算步数：能绕就绕，非穿不可时横穿过去。没有尖刺返回 null。
        /// </summary>
        private static Dictionary<Point, int> SpikerLanes(GameLocation loc)
        {
            Dictionary<Point, int> lanes = null;
            foreach (var spiker in loc.characters.OfType<StardewValley.Monsters.Spiker>())
            {
                lanes ??= new Dictionary<Point, int>();
                var at = spiker.TilePoint;
                lanes[at] = 30;
                var axis = spiker.targetDirection % 2 == 0 ? new[] { Dirs[0], Dirs[2] } : new[] { Dirs[1], Dirs[3] };
                foreach (var d in axis)
                {
                    var p = at;
                    for (int i = 0; i < 40; i++)
                    {
                        p = new Point(p.X + d.X, p.Y + d.Y);
                        if (!loc.isTileOnMap(p.X, p.Y) || !IsPassable(loc, p.X, p.Y))
                            break;
                        lanes[p] = Math.Max(lanes.GetValueOrDefault(p), i < 2 ? 12 : 6);
                    }
                }
            }
            return lanes;
        }

        /// <summary>
        /// 停着的马（别的玩家的马或下马后留下的马）、宠物，以及站着不动的 NPC（如鳟鱼大赛/鱿鱼节站在岸边的参赛者）所在的格子：
        /// 加软惩罚，有路就绕开，窄路绕不过去时仍允许挤过去。
        /// </summary>
        /// <summary>挡着这一格（农夫站在这格时的碰撞箱）的农场动物。</summary>
        internal static FarmAnimal AnimalAt(GameLocation loc, int x, int y)
        {
            if (loc?.animals == null || loc.animals.Length == 0)
                return null;
            var rect = FarmerTileBox(x, y);
            return loc.animals.Values.FirstOrDefault(a => a != null && a.GetBoundingBox().Intersects(rect));
        }

        /// <summary>
        /// 这一格只是被农场动物挡着，动物不在就能走。游戏里对着动物一直走就能把它顶开（FarmAnimal.farmerPushing 推满 60 帧，
        /// 把动物那块加进 Farmer.TemporaryPassableTiles），所以寻路把它当能走（多算几步，能绕就绕）。
        /// 判断方法和游戏一样：把动物的碰撞箱临时放进 TemporaryPassableTiles 再查一次碰撞，查完换回原来的。
        /// </summary>
        internal static bool BlockedOnlyByAnimal(GameLocation loc, int x, int y, bool? ridingHorse = null)
        {
            if (loc?.animals == null || loc.animals.Length == 0 || Game1.player == null || !loc.isTileOnMap(x, y))
                return false;
            var rect = FarmerTileBox(x, y, ridingHorse);
            var boxes = loc.animals.Values.Where(a => a != null).Select(a => a.GetBoundingBox()).Where(b => b.Intersects(rect)).ToList();
            if (boxes.Count == 0)
                return false;
            var farmer = Game1.player;
            var saved = farmer.TemporaryPassableTiles;
            var temp = new StardewValley.Util.BoundingBoxGroup();
            foreach (var b in boxes)
                temp.Add(b);
            try
            {
                farmer.TemporaryPassableTiles = temp;
                return IsPassable(loc, x, y, ridingHorse);
            }
            finally
            {
                farmer.TemporaryPassableTiles = saved;
            }
        }

        private static void AddAnimalPenalties(GameLocation loc, ref Dictionary<Point, int> penalties)
        {
            if (loc?.animals == null || loc.animals.Length == 0)
                return;
            var boxes = loc.animals.Values.Where(a => a != null).Select(a => a.GetBoundingBox()).Where(b => !b.IsEmpty).ToList();
            AddBoxPenalties(loc, boxes, ref penalties);
        }

        private static void AddBoxPenalties(GameLocation loc, List<Rectangle> boxes, ref Dictionary<Point, int> penalties)
        {
            if (boxes.Count == 0)
                return;
            bool riding = Game1.player?.isRidingHorse() ?? false;
            int spriteHeight = Game1.player?.Sprite != null ? Game1.player.Sprite.getHeight() : 32;
            var blocked = TilesIntersectingBoxes(boxes, MapWidth(loc), MapHeight(loc), riding, spriteHeight);
            if (blocked.Count == 0)
                return;
            penalties ??= new Dictionary<Point, int>();
            foreach (var p in blocked)
                penalties[p] = Math.Max(penalties.GetValueOrDefault(p), HorsePetPenalty);
        }

        private static void AddHorseAndPetPenalties(GameLocation loc, ref Dictionary<Point, int> penalties)
        {
            if (loc?.characters == null || loc.characters.Count == 0)
                return;
            var boxes = new List<Rectangle>();
            var myMount = Game1.player?.mount;
            foreach (var c in loc.characters)
            {
                if (c == null || c.IsInvisible || c.farmerPassesThrough || c == myMount)
                    continue;
                if (c is Horse || c is Pet || !c.isMoving())
                {
                    var bb = c.GetBoundingBox();
                    if (!bb.IsEmpty)
                        boxes.Add(bb);
                }
            }
            AddBoxPenalties(loc, boxes, ref penalties);
        }

        /// <summary>纯逻辑 A* 寻路核心（便于离线单元测试绕开马/宠物软惩罚与窄路挤过）。</summary>
        internal static List<Point> FindPathCore(Point start, ICollection<Point> goals, Func<Point, int> passable, Dictionary<Point, int> penalties = null, int maxNodes = 60000, int clearCost = 4)
        {
            if (goals == null || goals.Count == 0)
                return null;
            var goalSet = new HashSet<Point>(goals);
            if (goalSet.Contains(start))
                return new List<Point> { start };

            int Heuristic(Point p)
            {
                int best = int.MaxValue;
                foreach (var g in goalSet)
                    best = Math.Min(best, Math.Abs(g.X - p.X) + Math.Abs(g.Y - p.Y));
                return best;
            }

            var open = new PriorityQueue<Point, int>();
            var cameFrom = new Dictionary<Point, Point>();
            var gScore = new Dictionary<Point, int> { [start] = 0 };
            open.Enqueue(start, Heuristic(start));
            int expanded = 0;

            while (open.Count > 0 && expanded < maxNodes)
            {
                var cur = open.Dequeue();
                expanded++;
                if (goalSet.Contains(cur))
                {
                    var path = new List<Point> { cur };
                    while (cameFrom.TryGetValue(cur, out var prev))
                    {
                        cur = prev;
                        path.Add(cur);
                    }
                    path.Reverse();
                    return path;
                }

                int curG = gScore[cur];
                foreach (var d in Dirs)
                {
                    var next = new Point(cur.X + d.X, cur.Y + d.Y);
                    int pass = passable(next);
                    if (pass == 0)
                        continue;
                    int ng = curG + (pass == 2 ? 1 + clearCost : 1);
                    if (penalties != null && penalties.TryGetValue(next, out int extra) && !goalSet.Contains(next))
                        ng += extra;
                    if (gScore.TryGetValue(next, out int old) && old <= ng)
                        continue;
                    gScore[next] = ng;
                    cameFrom[next] = cur;
                    open.Enqueue(next, ng + Heuristic(next));
                }
            }
            return null;
        }

        /// <summary>
        /// 寻找从 start 到任一 goal 的路径（含起点），找不到返回 null。能开的室内门算可走；
        /// throughLockedDoors 时锁着的门也算，只用来解释为什么走不到。
        /// clearable 给了的话，它认可的格子（杂草、石头这类能清掉的障碍）也算能走，每格多算 clearCost 步，
        /// 这样能绕就绕，绕不过去才穿过去；走的时候由调用方把路上的障碍清掉。
        /// </summary>
        public static List<Point> FindPath(GameLocation loc, Point start, ICollection<Point> goals, int maxNodes = 60000, bool throughLockedDoors = false,
            Func<Point, bool> clearable = null, int clearCost = 4, bool? ridingHorse = null)
        {
            if (goals.Count == 0)
                return null;
            if (maxNodes >= 60000)
                maxNodes = MapNodeBudget(loc, maxNodes, 120000);
            var goalSet = new HashSet<Point>(goals);
            if (goalSet.Contains(start))
                return new List<Point> { start };

            // 0 = 走不了，1 = 能走，2 = 有障碍但能清掉
            var passCache = new Dictionary<Point, int>();
            int Passable(Point p)
            {
                if (!passCache.TryGetValue(p, out int v))
                    passCache[p] = v = StepPassableWithWidth(loc, p, goalSet, throughLockedDoors, ridingHorse) ? 1
                        : clearable != null && p.X >= 0 && p.Y >= 0 && p.X < MapWidth(loc) && p.Y < MapHeight(loc) && clearable(p) ? 2 : 0;
                return v;
            }

            var penalties = SpikerLanes(loc);
            AddHorseAndPetPenalties(loc, ref penalties);
            AddAnimalPenalties(loc, ref penalties);
            return FindPathCore(start, goals, Passable, penalties, maxNodes, clearCost);
        }

        /// <summary>目标格四周可站立的格子（用于对目标使用工具/交互）；优先避开 NPC/马/宠物占住的格子。</summary>
        public static List<Point> AdjacentStandTiles(GameLocation loc, Point target, bool? ridingHorse = null)
        {
            var list = new List<Point>();
            foreach (var d in Dirs)
            {
                var p = new Point(target.X + d.X, target.Y + d.Y);
                if (IsPassable(loc, p.X, p.Y, ridingHorse))
                    list.Add(p);
            }
            return FilterUnoccupiedStandTiles(list, NpcOccupiedTiles(loc), allowFallback: true);
        }

        /// <summary>目标格四个斜角可站立的格子（原版一格交互范围含斜角：Utility.tileWithinRadiusOfPlayer 半径 1）；优先避开 NPC/马/宠物。</summary>
        public static List<Point> DiagonalStandTiles(GameLocation loc, Point target, bool? ridingHorse = null)
        {
            var list = new List<Point>();
            foreach (var d in DiagonalDirs)
            {
                var p = new Point(target.X + d.X, target.Y + d.Y);
                if (IsPassable(loc, p.X, p.Y, ridingHorse))
                    list.Add(p);
            }
            return FilterUnoccupiedStandTiles(list, NpcOccupiedTiles(loc), allowFallback: true);
        }

        /// <summary>纯逻辑：按“正方向优先、四面全堵死或走不到才退回斜角”选出站位候选；两侧都走不到则返回空列表。</summary>
        internal static List<Point> SelectCardinalOrDiagonalStandTiles(
            IReadOnlyList<Point> cardinal,
            IReadOnlyList<Point> diagonal,
            Func<IReadOnlyList<Point>, bool> isReachable = null)
        {
            if (cardinal is { Count: > 0 } && (isReachable == null || isReachable(cardinal)))
                return cardinal is List<Point> cl ? new List<Point>(cl) : cardinal.ToList();
            if (diagonal is { Count: > 0 } && (isReachable == null || isReachable(diagonal)))
                return diagonal is List<Point> dl ? new List<Point>(dl) : diagonal.ToList();
            return new List<Point>();
        }

        /// <summary>判断目标格四周（含斜角）是否至少有一个可站立格（统一按步行宽度，供跨图静态筛选，避免骑马时误把窄过道标成走不到）。</summary>
        public static bool HasAdjacentOrDiagonalStandTile(GameLocation loc, Point target)
        {
            foreach (var d in Dirs)
                if (IsPassable(loc, target.X + d.X, target.Y + d.Y, ridingHorse: false))
                    return true;
            foreach (var d in DiagonalDirs)
                if (IsPassable(loc, target.X + d.X, target.Y + d.Y, ridingHorse: false))
                    return true;
            return false;
        }

        /// <summary>
        /// 从起点一次 BFS 扫描得到的可达格集合，供 list_machines / FindNearestAcceptingMachine 对同图多台机器做 O(1) 可达判断。
        /// 状态编码：0=未访，1=不可走（含出口触发格与上锁门），2=可达且可站立，3=仅可穿行（关着的可开门、栅栏门、仅被动物暂挡的格）。
        /// </summary>
        internal sealed class ReachableTiles
        {
            private readonly int width, height;
            private readonly byte[,] state;
            public Point Origin { get; }
            public int VisitedCount { get; }

            internal ReachableTiles(Point origin, int width, int height, byte[,] state, int visitedCount)
            {
                Origin = origin;
                this.width = width;
                this.height = height;
                this.state = state;
                VisitedCount = visitedCount;
            }

            public bool CanStandAt(Point p) =>
                p.X >= 0 && p.Y >= 0 && p.X < width && p.Y < height && state[p.X, p.Y] == 2;

            public bool CanReachAdjacentOrDiagonal(Point target)
            {
                if (Origin != target && Math.Abs(Origin.X - target.X) <= 1 && Math.Abs(Origin.Y - target.Y) <= 1)
                    return true;
                foreach (var d in Dirs)
                    if (CanStandAt(new Point(target.X + d.X, target.Y + d.Y)))
                        return true;
                foreach (var d in DiagonalDirs)
                    if (CanStandAt(new Point(target.X + d.X, target.Y + d.Y)))
                        return true;
                return false;
            }
        }

        /// <summary>
        /// 纯逻辑单次 BFS 扫描：classify 返回 0=不可通行（或出口触发格/上锁门），1=可站立且可穿行，2=仅可穿行（如关着的可开门/栅栏门/仅被动物暂挡）。
        /// </summary>
        internal static ReachableTiles ComputeReachableTilesCore(Point start, int width, int height, Func<Point, int> classify, int maxNodes)
        {
            var state = new byte[Math.Max(0, width), Math.Max(0, height)];
            if (width <= 0 || height <= 0 || start.X < 0 || start.Y < 0 || start.X >= width || start.Y >= height)
                return new ReachableTiles(start, width, height, state, 0);
            var queue = new Queue<Point>();
            state[start.X, start.Y] = 2;
            queue.Enqueue(start);
            int visited = 1;
            while (queue.Count > 0 && visited < maxNodes)
            {
                var cur = queue.Dequeue();
                foreach (var d in Dirs)
                {
                    int nx = cur.X + d.X, ny = cur.Y + d.Y;
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height || state[nx, ny] != 0)
                        continue;
                    int kind = classify(new Point(nx, ny));
                    if (kind == 0)
                    {
                        state[nx, ny] = 1;
                        continue;
                    }
                    state[nx, ny] = kind == 1 ? (byte)2 : (byte)3;
                    visited++;
                    queue.Enqueue(new Point(nx, ny));
                    if (visited >= maxNodes)
                        break;
                }
            }
            return new ReachableTiles(start, width, height, state, visited);
        }

        /// <summary>
        /// 从 start 做一次全图可达扫描（统一按步行宽度判断：马过不去的窄过道实际可下马步行进入；遵循出口触发格、上锁门、栅栏门、悬索桥与动物挤过），
        /// 上限按 MapNodeBudget 随地图大小放宽，避免大农场与骑马状态误报且所有同图机器 O(1) 共用。
        /// </summary>
        internal static ReachableTiles ComputeReachableTiles(GameLocation loc, Point start, int maxNodes = 60000)
        {
            if (loc?.Map == null)
                return new ReachableTiles(start, 0, 0, new byte[0, 0], 0);
            int w = MapWidth(loc), h = MapHeight(loc);
            maxNodes = MapNodeBudget(loc, maxNodes, 120000);
            int Classify(Point p)
            {
                if (InteriorDoor(loc, p) is { } door)
                {
                    if (!CanOpenDoor(loc, door))
                        return 0;
                    if (ClosedDoor(loc, p) != null)
                        return 2;
                }
                if (GateAt(loc, p) != null)
                    return IsPassable(loc, p.X, p.Y, ridingHorse: false) && !IsTouchWarp(loc, p.X, p.Y) ? 1 : 2;
                if (IsTouchWarp(loc, p.X, p.Y))
                    return 0;
                if (IsPassable(loc, p.X, p.Y, ridingHorse: false))
                    return 1;
                if (BlockedOnlyByAnimal(loc, p.X, p.Y, ridingHorse: false))
                    return 2;
                return 0;
            }
            return ComputeReachableTilesCore(start, w, h, Classify, maxNodes);
        }

        /// <summary>判断从 from 能否步行走到 target 四周（统一按步行宽度，正方向优先，四面都不通才试斜角）；上限默认随地图大小放宽。</summary>
        public static bool CanReachAdjacentOrDiagonal(GameLocation loc, Point from, Point target, int maxNodes = 60000)
        {
            if (from != target && Math.Abs(from.X - target.X) <= 1 && Math.Abs(from.Y - target.Y) <= 1)
                return true;
            var orth = AdjacentStandTiles(loc, target, ridingHorse: false).Where(p => !IsTouchWarp(loc, p.X, p.Y)).ToList();
            var diag = DiagonalStandTiles(loc, target, ridingHorse: false).Where(p => !IsTouchWarp(loc, p.X, p.Y)).ToList();
            return SelectCardinalOrDiagonalStandTiles(
                orth, diag,
                tiles => FindPath(loc, from, tiles.ToList(), maxNodes, ridingHorse: false) != null).Count > 0;
        }

        /// <summary>判断从 from 按步行宽度并允许清理路障（杂草/石头/树枝等）时，能否走到 target 四周（正邻优先，四面不通试斜角）。</summary>
        internal static bool CanReachAdjacentOrDiagonalWithClearing(GameLocation loc, Point from, Point target, Func<Point, bool> clearable, int maxNodes = 60000)
        {
            if (clearable == null)
                return CanReachAdjacentOrDiagonal(loc, from, target, maxNodes);
            if (from != target && Math.Abs(from.X - target.X) <= 1 && Math.Abs(from.Y - target.Y) <= 1)
                return true;
            var orth = new List<Point>();
            foreach (var d in Dirs)
            {
                var p = new Point(target.X + d.X, target.Y + d.Y);
                if (loc.isTileOnMap(p.X, p.Y) && !IsTouchWarp(loc, p.X, p.Y)
                    && (IsPassable(loc, p.X, p.Y, ridingHorse: false) || clearable(p)))
                    orth.Add(p);
            }
            var diag = new List<Point>();
            foreach (var d in DiagonalDirs)
            {
                var p = new Point(target.X + d.X, target.Y + d.Y);
                if (loc.isTileOnMap(p.X, p.Y) && !IsTouchWarp(loc, p.X, p.Y)
                    && (IsPassable(loc, p.X, p.Y, ridingHorse: false) || clearable(p)))
                    diag.Add(p);
            }
            return SelectCardinalOrDiagonalStandTiles(
                orth, diag,
                tiles => FindPath(loc, from, tiles.ToList(), maxNodes, clearable: clearable, ridingHorse: false) != null).Count > 0;
        }

        /// <summary>离 target 最近的若干可站立格（target 本身不可站时用，比如地图边缘的传送点）。</summary>
        public static List<Point> NearestStandTiles(GameLocation loc, Point target, int radius)
        {
            var list = new List<Point>();
            int w = MapWidth(loc), h = MapHeight(loc);
            for (int r = 0; r <= radius && list.Count == 0; r++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    for (int dy = -r; dy <= r; dy++)
                    {
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                            continue;
                        int x = target.X + dx, y = target.Y + dy;
                        if (x < 0 || y < 0 || x >= w || y >= h)
                            continue;
                        if (IsPassable(loc, x, y))
                            list.Add(new Point(x, y));
                    }
                }
            }
            return list;
        }

        public static int DirectionTo(Point from, Point to)
        {
            int dx = to.X - from.X, dy = to.Y - from.Y;
            if (Math.Abs(dx) > Math.Abs(dy))
                return dx > 0 ? 1 : 3;
            return dy < 0 ? 0 : 2;
        }
    }
}
