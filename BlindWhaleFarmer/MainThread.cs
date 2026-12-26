using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StardewModdingAPI;
using StardewValley;
using InventoryEntry = System.ValueTuple<string, string, int, int>;

namespace BlindWhaleFarmer
{
    /// <summary>动作协程的最终结果。协程 yield 它就表示结束。</summary>
    internal sealed class ActionResult
    {
        public bool Ok { get; }
        public string Message { get; }

        private ActionResult(bool ok, string message)
        {
            Ok = ok;
            Message = message;
        }

        public static ActionResult Success(string msg) => new ActionResult(true, "成功：" + msg);
        public static ActionResult Fail(string msg) => new ActionResult(false, "失败：" + msg);
    }

    /// <summary>把获得明细单独交给工具，在现有的提醒之后输出。Joined 为真表示并入正在执行的同名动作一起等待最终结果。</summary>
    internal readonly record struct ActionCompletion(string Message, string InventoryNote = null, bool Joined = false);

    /// <summary>子协程用来回传结果的容器（子协程只 yield null 等待）。</summary>
    internal sealed class Outcome
    {
        public bool Ok { get; private set; } = true;
        public string Message { get; private set; } = "";
        public bool InterruptedByThreat { get; private set; }

        public void Fail(string msg, bool interruptedByThreat = false)
        {
            Ok = false;
            Message = msg;
            InterruptedByThreat = interruptedByThreat;
        }

        public void Succeed(string msg = "")
        {
            Ok = true;
            Message = msg;
            InterruptedByThreat = false;
        }
    }

    /// <summary>
    /// 把后台线程（调用大模型）里的请求切换到游戏主线程执行。
    /// 游戏状态只能在主线程读写，所以观察和动作都通过这里排队。
    /// </summary>
    internal sealed class MainThread
    {
        private readonly IMonitor monitor;
        private readonly ConcurrentQueue<Action> queue = new();

        // 请求进入时记下版本；接管后即使马上交还，正在异步准备和已入队的旧请求也不能起步。
        private int actionVersion;
        internal int ActionVersion => Volatile.Read(ref actionVersion);
        internal const string StaleAction = "失败：玩家接管、AI 停止或窗口切换后，旧动作已取消";
        private int currentVersion;
        private IEnumerator<object> current;
        private Func<IEnumerable<object>> currentFactory;
        private volatile TaskCompletionSource<ActionCompletion> currentTcs;
        private Action currentAfterAction;
        private IEnumerator<object> idleCurrent;
        private DateTime lastIdleOrActionEndUtc = DateTime.UtcNow;
        private bool currentTrackInventory;
        private InventoryEntry[] actionInventoryStart;
        private InventoryEntry[] outsideInventoryBaseline;
        private InventoryEntry[] outsideInventoryChanges = Array.Empty<InventoryEntry>();
        private int currentTicks;
        private int currentMaxTicks;
        /// <summary>正在跑的动作叫什么、什么时候开始的（“上一个动作还在执行”时告诉 AI）。</summary>
        private string currentName;
        private DateTime currentStartedUtc;
        /// <summary>动作开始时的生命值；-1 表示这个动作不因掉血中断。</summary>
        private int currentStartHealth = -1;

        /// <summary>读游戏状态；离线测试里没有游戏实例会抛异常，这时返回 fallback。</summary>
        private static T Safe<T>(Func<T> read, T fallback = default)
        {
            try
            {
                return read();
            }
            catch
            {
                return fallback;
            }
        }

        public MainThread(IMonitor monitor)
        {
            this.monitor = monitor;
        }

        public bool IsBusy => currentTcs != null;
        public bool IsIdleRunning => idleCurrent != null;
        public DateTime LastActivityEndedUtc => lastIdleOrActionEndUtc;

        /// <summary>在没有正式动作时启动一个随时可被打断的空闲协程（如联机空闲跟着玩家卖萌）。</summary>
        public bool StartIdle(Func<IEnumerable<object>> factory)
        {
            if (IsBusy || IsIdleRunning || factory == null)
                return false;
            idleCurrent = factory().GetEnumerator();
            return true;
        }

        /// <summary>立刻中止空闲协程（有新任务、有人说话、玩家接管、换图/回标题时调用），不报错、不阻塞正式动作。</summary>
        public void CancelIdle(bool haltPlayer = true)
        {
            if (idleCurrent == null)
                return;
            try
            {
                idleCurrent.Dispose();
            }
            catch
            {
                // 忽略空闲行为清理异常
            }
            idleCurrent = null;
            lastIdleOrActionEndUtc = DateTime.UtcNow;
            if (haltPlayer)
            {
                Safe(() =>
                {
                    StardewValley.Game1.player?.Halt();
                    return true;
                });
            }
        }

        private static InventoryEntry[] CaptureLocalInventory() => Safe(() =>
        {
            var items = Context.IsWorldReady ? Game1.player?.Items : null;
            if (items == null)
                return null;
            return InventoryDiff.Snapshot(items.Where(item => item != null).Select(item =>
            {
                string id = item.QualifiedItemId;
                return (id, Safe(() => Util.ItemDisplayName(item), id), item.Quality, item.Stack);
            }));
        });

        public void ResetInventory(bool worldReady = false)
        {
            actionInventoryStart = null;
            outsideInventoryBaseline = worldReady ? CaptureLocalInventory() : null;
            outsideInventoryChanges = Array.Empty<InventoryEntry>();
        }

        private void UpdateOutsideInventory(InventoryEntry[] now)
        {
            if (now == null)
                return;
            if (outsideInventoryBaseline != null)
                outsideInventoryChanges = InventoryDiff.Sum(outsideInventoryChanges.Concat(
                    InventoryDiff.Difference(outsideInventoryBaseline, now)));
            outsideInventoryBaseline = now;
        }

        public string TakeOutsideInventoryNote()
        {
            // 等过场时动作还没开始；动作已经在跑时，只读开始前攒下的变化。
            if (!IsBusy || !currentTrackInventory || currentFactory != null)
                UpdateOutsideInventory(CaptureLocalInventory());
            string gains = InventoryDiff.FormatGains(outsideInventoryChanges);
            outsideInventoryChanges = Array.Empty<InventoryEntry>();
            return gains == null ? null : "上次以来动作外获得：" + gains;
        }

        /// <summary>长动作自己报的进度（比如“矿洞第 12 层，已下 3/5 层”），动作开始时清空。</summary>
        public static volatile string Progress;

        /// <summary>正在跑的动作：名字、跑了几秒、进度。没在跑返回 null。（HTTP 线程读，字段都是一次性赋值，读到旧值也无妨）</summary>
        public string RunningSummary()
        {
            if (!IsBusy)
                return null;
            int sec = (int)(DateTime.UtcNow - currentStartedUtc).TotalSeconds;
            string p = Progress;
            return $"{currentName ?? "动作"} 已经执行 {sec / 60} 分 {sec % 60} 秒" + (string.IsNullOrEmpty(p) ? "" : $"，进度：{p}");
        }

        private readonly object lateLock = new();
        private string lateResult;

        /// <summary>调用方等不及先拿到了“还在执行”的回复：动作做完后的结果先存着，下次 get_state 放在最前面。</summary>
        public void StoreLateResult(string name, string result)
        {
            lock (lateLock)
                lateResult = $"{name}（{DateTime.Now:HH:mm:ss} 做完）：{result}";
        }

        public string TakeLateResult()
        {
            lock (lateLock)
            {
                string r = lateResult;
                lateResult = null;
                return r;
            }
        }

        public Task<T> Invoke<T>(Func<T> func)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.Enqueue(() =>
            {
                try
                {
                    tcs.SetResult(func());
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });
            return tcs.Task;
        }

        /// <summary>当前异步调用链路（如 MCP SSE 请求）的断连令牌：有其他同名调用并入等待时，单个调用方断连不会误杀正在跑的动作。</summary>
        internal static readonly AsyncLocal<CancellationToken> CallerDisconnectToken = new();

        /// <summary>
        /// 可选的“结果送达确认”注册器：由外部传输层（如 MCP HTTP/SSE）注入。
        /// 未注入时，动作结束且仍有未断连调用方即视为已送达；注入后，等任意一个在线调用方把响应写回对端后再触发回调。
        /// </summary>
        internal static readonly AsyncLocal<Action<Action>> CallerDeliveryRegistrar = new();

        private bool currentInterruptOnChat;
        private bool primaryDisconnected;
        private CancellationToken primaryDisconnectToken;
        private Action<Action> primaryDeliveryRegistrar;
        private CancellationTokenRegistration primaryDisconnectReg;
        /// <summary>动作还没开始跑就在等过场（游戏冻结操作）的帧数；开始跑以后为 -1。</summary>
        private int currentFreezeWait;
        /// <summary>途中冒出剧情就停下（开始时就在剧情里的不算）；连续看到剧情的帧数，防抖用。</summary>
        private bool currentStopOnScene;
        private int currentSceneTicks;

        /// <summary>
        /// 在主线程上逐帧运行一个动作协程，返回其结果文字。
        /// preemptWhenStuck：处理界面的动作（dialogue、skip_event 等）在剧情/界面打开时可以打断正在跑的动作——
        /// 那个动作被剧情挡住本来也走不动，不打断的话两边互相等，会卡死。
        /// </summary>
        public Task<ActionCompletion> RunAction(Func<IEnumerable<object>> factory, int maxSeconds, bool preemptWhenStuck = false,
            bool interruptOnDamage = false, string name = null, bool interruptOnChat = false, bool stopOnScene = false,
            bool trackInventory = true, Action afterAction = null)
            => RunPreparedAction(ActionVersion, factory, maxSeconds, preemptWhenStuck, interruptOnDamage, name,
                interruptOnChat, stopOnScene, trackInventory, afterAction);

        internal Task<ActionCompletion> RunPreparedAction(int version, Func<IEnumerable<object>> factory, int maxSeconds,
            bool preemptWhenStuck, bool interruptOnDamage, string name, bool interruptOnChat, bool stopOnScene,
            bool trackInventory, Action afterAction)
        {
            var disconnectToken = CallerDisconnectToken.Value;
            var deliveryRegistrar = CallerDeliveryRegistrar.Value;
            var tcs = new TaskCompletionSource<ActionCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.Enqueue(() =>
            {
                // 先拦旧请求，避免打断新动作或并入新一轮的 sleep。
                if (version != ActionVersion)
                {
                    tcs.SetResult(new ActionCompletion(StaleAction));
                    return;
                }
                if (IsIdleRunning)
                    CancelIdle(haltPlayer: true);
                if (IsBusy && preemptWhenStuck && Safe(() => Game1.eventUp || Game1.activeClickableMenu != null))
                    Finish("失败：被剧情/界面打断，已中止（先处理剧情或界面，再重新执行）");
                // 同名可合并动作（wait 并行调用，或 sleep/rest 被上层打断后重发）：不报“还在执行”，并进正在跑的那个，一起拿最终结果
                if (IsBusy && CanJoinRunningAction(currentName, name))
                {
                    CancellationTokenRegistration reg = default;
                    if (disconnectToken.CanBeCanceled)
                        reg = disconnectToken.Register(() => OnFollowerDisconnected(tcs));
                    joinedFollowers.Add((tcs, reg, disconnectToken, deliveryRegistrar));
                    return;
                }
                if (IsBusy)
                {
                    int sec = (int)(DateTime.UtcNow - currentStartedUtc).TotalSeconds;
                    string what = currentName != null ? $"（{currentName}，已经执行 {sec / 60} 分 {sec % 60} 秒，最长 {currentMaxTicks / 3600} 分钟）" : "";
                    string p = Progress;
                    tcs.SetResult(new ActionCompletion($"失败：上一个动作{what}还在执行，它结束前其他动作都会被拒绝。"
                        + (string.IsNullOrEmpty(p) ? "" : $"进度：{p}。")
                        + "它做完后结果会出现在 get_state 最前面；可以用 get_state 看情况，过一会儿再试，或者 cancel_action 让它停下"));
                    return;
                }
                currentVersion = version;
                currentFactory = factory;
                currentAfterAction = afterAction;
                currentTrackInventory = trackInventory;
                currentName = name;
                currentStartedUtc = DateTime.UtcNow;
                Progress = null;
                currentTicks = 0;
                currentMaxTicks = Math.Max(1, maxSeconds) * 60;
                currentInterruptOnChat = interruptOnChat;
                currentFreezeWait = 0;
                currentStopOnScene = stopOnScene && !Safe(() => Game1.eventUp, false);
                currentSceneTicks = 0;
                currentStartHealth = interruptOnDamage ? Safe(() => Game1.player?.health ?? -1, -1) : -1;
                primaryDisconnected = false;
                primaryDisconnectToken = disconnectToken;
                primaryDeliveryRegistrar = deliveryRegistrar;
                primaryDisconnectReg.Dispose();
                primaryDisconnectReg = disconnectToken.CanBeCanceled
                    ? disconnectToken.Register(() => OnPrimaryDisconnected(tcs))
                    : default;
                currentTcs = tcs;
            });
            return tcs.Task;
        }

        private void OnPrimaryDisconnected(TaskCompletionSource<ActionCompletion> tcs)
        {
            queue.Enqueue(() =>
            {
                if (currentTcs != tcs)
                    return;
                primaryDisconnected = true;
                if (joinedFollowers.Count == 0)
                    Finish("失败：MCP 客户端断开了连接，动作已中止");
                else
                    tcs.TrySetResult(new ActionCompletion("失败：MCP 客户端断开了连接，动作已中止"));
            });
        }

        private void OnFollowerDisconnected(TaskCompletionSource<ActionCompletion> followerTcs)
        {
            queue.Enqueue(() =>
            {
                int idx = joinedFollowers.FindIndex(f => f.Tcs == followerTcs);
                if (idx < 0)
                    return;
                var removed = joinedFollowers[idx];
                joinedFollowers.RemoveAt(idx);
                removed.Reg.Dispose();
                followerTcs.TrySetResult(new ActionCompletion("失败：MCP 客户端断开了连接，动作已中止", Joined: true));
                if (currentTcs != null && primaryDisconnected && joinedFollowers.Count == 0)
                    Finish("失败：MCP 客户端断开了连接，动作已中止");
            });
        }

        /// <summary>每帧由 ModEntry 调用。</summary>
        public void Tick(bool worldReady)
        {
            while (queue.TryDequeue(out var action))
                action();

            // 后台停止可能恰好发生在出队之后、currentTcs 赋值之前。
            if (IsBusy && currentVersion != ActionVersion)
            {
                Finish(StaleAction);
                return;
            }

            // 正在吃星之果实：谁都先别动，打断了体力上限就加不上（见 Stardrop）
            if (worldReady && (IsBusy || idleCurrent != null) && Safe(Stardrop.Holding, false))
                return;

            if (!IsBusy)
            {
                if (idleCurrent != null)
                {
                    if (!worldReady)
                    {
                        CancelIdle(haltPlayer: false);
                        return;
                    }
                    try
                    {
                        if (!idleCurrent.MoveNext() || idleCurrent.Current is ActionResult)
                            CancelIdle(haltPlayer: true);
                    }
                    catch (Exception ex)
                    {
                        monitor?.Log($"空闲互动出错，已停止：{ex.Message}", LogLevel.Trace);
                        CancelIdle(haltPlayer: true);
                    }
                }
                return;
            }

            if (!worldReady)
            {
                Finish("失败：游戏世界未就绪（可能回到了标题画面）");
                return;
            }
            if (Safe(() => GameActions.IsClientDisconnected(), false))
            {
                Finish("失败：" + GameActions.ClientDisconnectedMessage);
                return;
            }

            // 社区中心修复房间之类的过场：游戏冻结操作（freezeControls），这时走路会被我们直接设位置硬拖着走、卡在半路。
            // 动作开始前先等过场播完（最多 60 秒，不算进动作自己的时限）
            if (currentFreezeWait >= 0)
            {
                if (currentFreezeWait < 60 * 60 && Safe(() => StardewValley.Game1.freezeControls && StardewValley.Game1.activeClickableMenu == null && !StardewValley.Game1.eventUp, false))
                {
                    currentFreezeWait++;
                    return;
                }
                currentFreezeWait = -1;
            }

            currentTicks++;
            if (currentTicks > currentMaxTicks)
            {
                Finish("失败：动作超时，已中止");
                return;
            }
            // 走进某个地方、和东西互动时触发了剧情（心事件、第一次进矿洞/社区中心……）：马上停下。
            // 接着走路、传送会把人带离放剧情的地图，剧情卡在原地、人困在地图外
            if (currentStopOnScene)
            {
                string scene = Safe(() => GameActions.SceneStartedNote(), null);
                if (scene == null)
                    currentSceneTicks = 0;
                else if (++currentSceneTicks >= 5)
                {
                    Finish("失败：" + scene);
                    return;
                }
            }
            // 联机时有人说话：先停下听（结果后面会附上说了什么）
            if (currentInterruptOnChat && Safe(() => GameActions.ChatWantsAttention(), false))
            {
                Finish("失败：有人说话了，已停下（动作没做完，听完可以接着做）");
                return;
            }
            // 非打怪动作途中掉血（被怪打了）：停下，让 AI 先清怪（结果后面会附上附近的怪）
            int health = currentStartHealth >= 0 ? Safe(() => StardewValley.Game1.player.health, currentStartHealth) : -1;
            if (currentStartHealth >= 0 && health < currentStartHealth)
            {
                string attacker = Safe(() => GameActions.NearestAttacker(), null);
                Finish($"失败：干活时被攻击了（生命 {currentStartHealth} → {health}），已停下。"
                    + (attacker != null ? $"最近的怪是{attacker}。" : "") + "先用 fight 清掉附近的怪再继续");
                return;
            }

            try
            {
                if (currentFactory is { } factory)
                {
                    if (currentTrackInventory)
                    {
                        actionInventoryStart = CaptureLocalInventory();
                        UpdateOutsideInventory(actionInventoryStart);
                    }
                    Safe(() =>
                    {
                        GameActions.OnActionStarted(currentName);
                        return true;
                    });
                    currentFactory = null;
                    current = factory().GetEnumerator();
                }
                if (!current.MoveNext())
                {
                    Finish("成功：完成");
                    return;
                }
                if (current.Current is ActionResult result)
                    Finish(result.Message);
            }
            catch (Exception ex)
            {
                monitor?.Log($"动作执行出错：{ex}", LogLevel.Warn);
                Finish("错误：" + ex.Message);
            }
        }

        /// <summary>使旧请求失效，并在主线程下一帧中止当前动作；那时已换成别的动作就不动它。</summary>
        public void CancelCurrent(string reason)
        {
            var tcs = currentTcs;
            Interlocked.Increment(ref actionVersion);
            if (tcs == null)
                return;
            queue.Enqueue(() =>
            {
                if (currentTcs == tcs)
                    Finish("失败：" + reason);
            });
        }

        /// <summary>并进正在跑的同名动作（wait/sleep/rest）的后续调用，等它结束时一起返回。</summary>
        private readonly List<(TaskCompletionSource<ActionCompletion> Tcs, CancellationTokenRegistration Reg, CancellationToken DisconnectToken, Action<Action> DeliveryRegistrar)> joinedFollowers = new();

        /// <summary>正在跑的动作能否接纳同名重复调用并一起等同一个最终结果。</summary>
        internal static bool CanJoinRunningAction(string runningName, string incomingName) =>
            !string.IsNullOrEmpty(runningName)
            && runningName == incomingName
            && runningName is "wait" or "sleep" or "rest";

        /// <summary>给并入等待的同名调用格式化最终结果，明确说明是接着等上一次动作，避免 AI 误以为执行了两次。</summary>
        internal static string FormatJoinedResult(string actionName, string message)
        {
            if (string.IsNullOrEmpty(message))
                return message;
            if (actionName == "wait")
                return message.StartsWith("成功：") ? "成功：（和同时发出的上一个 wait 合并成了一次）" + message.Substring(3) : message;
            string tag = $"（接着等上一次的 {actionName}，未重复执行）";
            if (message.StartsWith("成功："))
                return "成功：" + tag + message.Substring(3);
            if (message.StartsWith("失败："))
                return "失败：" + tag + message.Substring(3);
            if (message.StartsWith("错误："))
                return "错误：" + tag + message.Substring(3);
            return tag + message;
        }

        /// <summary>中止正在执行的动作（cancel_action）：返回中止了什么、跑了多久。</summary>
        public Task<string> CancelForTool()
            => CancelForVersion(ActionVersion);

        internal Task<string> CancelForVersion(int version)
        {
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.Enqueue(() =>
            {
                if (version != ActionVersion)
                {
                    tcs.SetResult(StaleAction);
                    return;
                }
                if (!IsBusy)
                {
                    tcs.SetResult("成功：现在没有正在执行的动作，不用中止");
                    return;
                }
                int sec = (int)(DateTime.UtcNow - currentStartedUtc).TotalSeconds;
                string what = currentName ?? "动作";
                Finish("失败：被 cancel_action 中止了，动作可能只做了一半。先 get_state 看看现在的情况");
                Safe(() =>
                {
                    StardewValley.Game1.player?.Halt();
                    return true;
                });
                tcs.SetResult($"成功：已中止 {what}（跑了 {sec / 60} 分 {sec % 60} 秒）。它可能只做了一半，先 get_state 看看现在的情况再决定接下来做什么");
            });
            return tcs.Task;
        }

        private void Finish(string message)
        {
            var tcs = currentTcs;
            string finishedName = currentName;
            bool primaryAlive = !primaryDisconnected && !primaryDisconnectToken.IsCancellationRequested;
            var primaryRegistrar = primaryDeliveryRegistrar;
            string inventoryNote = null;
            try
            {
                try
                {
                    current?.Dispose();
                }
                catch (Exception ex)
                {
                    monitor?.Log($"动作清理出错：{ex}", LogLevel.Warn);
                    message = "错误：" + ex.Message;
                }
                Safe(() =>
                {
                    if (Context.IsWorldReady && Game1.player != null && !Game1.eventUp && Game1.currentMinigame == null)
                    {
                        Game1.player.Halt();
                        if (!Game1.player.UsingTool && !Game1.player.isRidingHorse())
                            Game1.player.FarmerSprite?.StopAnimation();
                    }
                    return true;
                });
                if (currentFactory == null)
                {
                    try
                    {
                        // 玩家已接管时仍要清理协程，但不能再自动换装或领取任务奖励。
                        if (currentVersion == ActionVersion)
                            currentAfterAction?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        monitor?.Log($"动作后处理出错：{ex}", LogLevel.Trace);
                    }
                    if (currentTrackInventory)
                    {
                        var now = CaptureLocalInventory();
                        if (actionInventoryStart != null && now != null)
                        {
                            try
                            {
                                inventoryNote = InventoryDiff.FormatGains(InventoryDiff.Difference(actionInventoryStart, now));
                            }
                            catch (Exception ex)
                            {
                                monitor?.Log($"背包结算出错：{ex}", LogLevel.Trace);
                            }
                        }
                        outsideInventoryBaseline = now;
                    }
                }
            }
            finally
            {
                current = null;
                currentFactory = null;
                currentAfterAction = null;
                actionInventoryStart = null;
                currentTcs = null;
                primaryDisconnected = false;
                primaryDisconnectToken = default;
                primaryDeliveryRegistrar = null;
                primaryDisconnectReg.Dispose();
                primaryDisconnectReg = default;
                lastIdleOrActionEndUtc = DateTime.UtcNow;
            }
            var deliveryAck = GameActions.TakePendingSleepClear();
            if (deliveryAck != null && message != null && message.StartsWith("成功："))
            {
                bool deliveredImmediately = false;
                List<Action<Action>> deferredRegistrars = null;
                if (primaryAlive)
                {
                    if (primaryRegistrar == null)
                        deliveredImmediately = true;
                    else
                        (deferredRegistrars ??= new()).Add(primaryRegistrar);
                }
                foreach (var f in joinedFollowers)
                {
                    if (f.DisconnectToken.IsCancellationRequested)
                        continue;
                    if (f.DeliveryRegistrar == null)
                        deliveredImmediately = true;
                    else
                        (deferredRegistrars ??= new()).Add(f.DeliveryRegistrar);
                }
                if (deliveredImmediately)
                    deliveryAck();
                else if (deferredRegistrars != null)
                {
                    foreach (var reg in deferredRegistrars)
                        reg(deliveryAck);
                }
            }
            tcs?.TrySetResult(new ActionCompletion(message, inventoryNote, Joined: false));
            if (joinedFollowers.Count > 0)
            {
                string merged = FormatJoinedResult(finishedName, message);
                foreach (var f in joinedFollowers)
                {
                    f.Reg.Dispose();
                    f.Tcs.TrySetResult(new ActionCompletion(merged, inventoryNote, Joined: true));
                }
                joinedFollowers.Clear();
            }
        }
    }
}
