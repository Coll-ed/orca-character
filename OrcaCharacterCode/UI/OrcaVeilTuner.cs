using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;

namespace OrcaCharacter;

/// <summary>
///     ★ 婚纱「黑纱」透明度的**运行时**调节（不碰素材、不重新打包）。
///
///     <para><b>为什么能这么做</b>：Spine 每个**槽位(slot)**都带颜色，绘制时按
///     <c>顶点色 × 贴图</c> 相乘。把槽位色设成 <c>(k, k, k, k)</c>，就等于把该件的
///     **RGB 与 α 同乘 k** —— 与"改贴图时的预乘同比缩放"数学上完全等价（只缩 α 会破坏
///     预乘不变量、边缘发白，这一点美术侧也踩过）。</para>
///
///     <para><b>怎么认出那块纱</b>：不写死槽位名（.skel 里槽位名与图片件名不一定一致），
///     而是遍历 <c>skeleton.get_slots()</c>，用 <c>slot.get_attachment().get_name()</c>
///     与目标件名比对 —— 件名就是 .atlas 里的 region 名，是这个仓库里的既有事实。</para>
///
///     <para>原生方法名来自 <c>libspine_godot</c> 二进制里的实据：
///     <c>SpineSkeleton.get_slots()</c> / <c>SpineSlot.get_attachment()</c> /
///     <c>SpineAttachment.get_name()</c> / <c>SpineSlot.set_color(Color)</c> /
///     <c>SpineSprite.get_skeleton()</c>（最后一条也由引擎绑定 <c>MegaSprite.GetSkeleton</c> 印证）。</para>
/// </summary>
internal static partial class OrcaVeilTuner
{
    /// <summary>
    ///     要调透明度的目标名。
    ///
    ///     <para>★ 实测（诊断输出，日志实据）：这套骨架里**槽位名与 .atlas 的 region 名同名**
    ///     （如 <c>WD_Dress_Middle</c> / <c>WD_Dress_Back</c> 都原样出现），而 <c>get_attachment()</c>
    ///     在"刚设完骨架数据"这一刻**全是空**（皮肤件还没挂上）⇒ 只认 attachment 名会一个都匹配不到。
    ///     所以按**槽位名**匹配，attachment 名作为兜底（同一份表两处都认，不复制第二份）。</para>
    /// </summary>
    /// <summary>
    ///     目标件名 → 分组：**唯一来源在 <see cref="OrcaPartGroups.Names" />**
    ///     （用户 2026-11-04：「多加几个套件的透明度：角，衣服，装饰这类」）。
    /// </summary>
    // TargetNames 已删除：分组映射搬到 OrcaPartGroups（单一来源）。

    /// <summary>Godot 的用户数据虚拟路径前缀（引擎协议常量，只能照写）。</summary>
    private const string UserScheme = "user://";   // hardcode-ok: Godot 引擎定义的虚拟路径前缀，字符串由引擎规定，只能照写

    /// <summary>倍数落盘文件名（放在用户目录 ⇒ 随模组持久化，不进仓库、不进 pck）。</summary>
    private const string StoreFileName = "orca_veil.txt";

    /// <summary>
    ///     可调范围与步长。
    ///     <para>★ 下限 = 0（用户口径："最低可以到 0%"）⇒ 允许把纱调到完全不可见。
    ///     初版设的是 0.20（怕用户误以为贴身的件丢了），按用户口径放开。</para>
    /// </summary>
    private const float MinMultiplier = 0f;
    private const float MaxMultiplier = 1.00f;
    private const float StepMultiplier = 0.05f;
    private const float DefaultMultiplier = 1.00f;

    /// <summary>百分比显示用的比例（×100 ⇒ 显示成整数百分比）。</summary>
    private const float PercentScale = 100f;

    /// <summary>诊断输出里最多列多少条「槽位=件名」（有界：不让一次日志刷爆）。</summary>
    private const int DumpLimit = 40;

    /// <summary>「一个都没匹配上」的诊断是否已经打过（只打一次，避免每次调值都刷屏）。</summary>
    private static bool _dumpedSlots;

    /// <summary>每组的当前倍数（下标 = <see cref="OrcaPartGroup" />）。</summary>
    private static readonly float[] Multipliers = InitMultipliers();

    private static float[] InitMultipliers()
    {
        var a = new float[OrcaPartGroups.Count];
        for (int i = 0; i < a.Length; i++) a[i] = DefaultMultiplier;
        return a;
    }

    private static bool _loaded;

    /// <summary>已经被套过皮的 SpineSprite（改倍数时要立刻重刷在场的所有小人）。</summary>
    private static readonly List<GodotObject> Tracked = new();

    /// <summary>取某组的当前倍数（会先读档一次）。</summary>
    internal static float MultiplierOf(OrcaPartGroup group)
    {
        EnsureLoaded();
        return Multipliers[(int)group];
    }

    /// <summary>兼容旧调用：等于纱组的倍数。</summary>
    internal static float Multiplier => MultiplierOf(OrcaPartGroup.Veil);

    /// <summary>某组的百分比显示，如 <c>85%</c>。</summary>
    internal static string DisplayOf(OrcaPartGroup group) =>
        string.Format(CultureInfo.InvariantCulture, "{0:0}%", MultiplierOf(group) * PercentScale);

    /// <summary>兼容旧调用：纱组的百分比。</summary>
    internal static string Display => DisplayOf(OrcaPartGroup.Veil);

    private static string StorePath => ProjectSettings.GlobalizePath(UserScheme + StoreFileName);

    /// <summary>读盘一次（取不到就用默认值，并把原因记进日志，不静默）。</summary>
    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            var path = StorePath;
            if (!File.Exists(path))
            {
                OrcaLog.Info($"[Orca] 黑纱透明度：无存档，用默认 {Display}（面板上可调）", 2);
                return;
            }

            var text = File.ReadAllText(path).Trim();
            if (text.Length == 0)
            {
                OrcaLog.Info($"[Orca] 部位透明度：存档为空，用默认 {Display}", 2);
                return;
            }

            // ★ 多组格式：veil=0;horn=1;dress=1;decor=1
            if (text.Contains('='))
            {
                foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = part.Split('=', 2);
                    if (kv.Length != 2) continue;
                    if (!OrcaPartGroups.TryParseKey(kv[0].Trim(), out var g)) continue;
                    if (!float.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) continue;
                    Multipliers[(int)g] = Clamp(value);
                }
                OrcaLog.Info($"[Orca] 部位透明度：读档 {DescribeAll()}", 2);
                return;
            }

            // 旧格式（只有一个数字）⇒ 当作纱组，其余保持默认（向后兼容，不丢老存档）
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var legacy))
            {
                Multipliers[(int)OrcaPartGroup.Veil] = Clamp(legacy);
                OrcaLog.Info($"[Orca] 部位透明度：读档（旧格式，仅纱 {Display}），其余组用默认", 2);
                return;
            }

            OrcaLog.Warn($"[Orca] 部位透明度：存档内容无法解析（{text}）⇒ 全部用默认", 2);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 黑纱透明度存档读取失败（用默认 {Display}）：{ex.Message}", 2);
        }
    }

    private static float Clamp(float v) => Math.Clamp(v, MinMultiplier, MaxMultiplier);

    /// <summary>按 <paramref name="steps" /> 步调整（正=更实、负=更透），落盘并立刻重刷在场小人。</summary>
    internal static float Step(int steps) => Step(OrcaPartGroup.Veil, steps);

    /// <summary>按 <paramref name="steps" /> 步调整**某一组**（正=更实、负=更透），落盘并立刻重刷在场小人。</summary>
    internal static float Step(OrcaPartGroup group, int steps)
    {
        EnsureLoaded();
        int idx = (int)group;
        Multipliers[idx] = Clamp(Multipliers[idx] + steps * StepMultiplier);
        Save();
        var n = ReapplyAll();
        OrcaLog.Info($"[Orca] {OrcaPartGroups.Label(group)} → {DisplayOf(group)}（本次重刷 {n} 个 SpineSprite）", 2);
        return Multipliers[idx];
    }

    /// <summary>四组的当前值，形如 <c>veil=0%;horn=100%</c>（日志用）。</summary>
    private static string DescribeAll()
    {
        var parts = new List<string>(OrcaPartGroups.Count);
        for (int i = 0; i < OrcaPartGroups.Count; i++)
        {
            var g = OrcaPartGroups.At(i);
            parts.Add($"{OrcaPartGroups.Key(g)}={DisplayOf(g)}");
        }
        return string.Join("、", parts);
    }

    private static void Save()
    {
        try
        {
            var parts = new List<string>(OrcaPartGroups.Count);
            for (int i = 0; i < OrcaPartGroups.Count; i++)
            {
                var g = OrcaPartGroups.At(i);
                parts.Add($"{OrcaPartGroups.Key(g)}={Multipliers[i].ToString("0.##", CultureInfo.InvariantCulture)}");
            }
            File.WriteAllText(StorePath, string.Join(";", parts));
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 黑纱透明度存档写入失败（本次仍生效，重启会丢）：{ex.Message}", 2);
        }
    }

    /// <summary>
    ///     把当前倍数应用到这棵子树里**所有** SpineSprite（含自己）。
    ///
    ///     <para>★ 为什么面板调值必须走这里，而不是只刷"套过皮的那些"：
    ///     皮肤面板里的**预览小人**是自己造 <c>SpineSprite</c> 再 <c>SetSkeletonDataRes</c> 的，
    ///     **不经过 <see cref="OrcaSceneSkin.Apply" />** ⇒ 从来不在追踪表里。
    ///     用户实测「人物不会跟着变」的根因就在这：按箭头时重刷了 0 个（日志可见）。</para>
    /// </summary>
    internal static int ApplyToTree(Node? root)
    {
        EnsureLoaded();
        EnsureNodeHook();
        if (root == null || !GodotObject.IsInstanceValid(root)) return 0;

        var n = 0;
        foreach (var sprite in OrcaSceneSkin.FindSpineSprites(root))
        {
            Track(sprite);
            n += ApplyTo(sprite, "面板调值");
        }
        return n;
    }

    /// <summary>
    ///     ★ 接引擎自带的 <c>SceneTree.NodeAdded</c> 信号（**不挂钩子、不轮询**）。
    ///
    ///     <para>用户口径（2026-11-04）：「别挂钩子了，直接询问自带的 API，因为我们要走商店的」。
    ///     做法：任何节点被 <c>AddChild</c> 进场景树时，Godot 都会发 <c>NodeAdded</c>；
    ///     我们只比对 <c>GetClass() == MegaSprite.spineClassName</c>（与
    ///     <see cref="OrcaSceneSkin.FindSpineSprites" /> **同一判据，不复制第二份**），
    ///     命中就立刻套上当前倍数 ⇒ 战斗 / 商店 / 选人 / 任何场景**天然全覆盖**，
    ///     且没有周期扫描的开销。</para>
    /// </summary>
    private static bool _nodeHookInstalled;

    private static void EnsureNodeHook()
    {
        if (_nodeHookInstalled) return;
        if (Engine.GetMainLoop() is not SceneTree tree)
        {
            OrcaLog.Warn("[Orca] 黑纱透明度：拿不到 SceneTree，NodeAdded 未接入（面板调值仍可用）");
            return;
        }

        _nodeHookInstalled = true;
        tree.NodeAdded += OnSpineNodeAdded;
        OrcaLog.Info("[Orca] 黑纱透明度：已接入 SceneTree.NodeAdded（引擎自带信号，零轮询）", 2);
    }

    /// <summary>
    ///     新骨架的补偿时点（有界，不轮询）。
    ///
    ///     <para>★ 2026-11-04 实机：战斗中骨架是**先 AddChild、后 SetSkeletonDataRes**，
    ///     所以 <c>NodeAdded</c> 触发的那一刻槽位表还是空的 ⇒ 套不上；
    ///     而战斗场景**不经过 <see cref="OrcaSceneSkin.Apply" />** ⇒ 之后没有第二次机会。</para>
    /// </summary>
    private static readonly double[] NodeAddedRetryDelays = { 0.10, 0.30 };

    /// <summary>
    ///     立刻扫一次**整棵场景树**并套当前倍数（并追加两次短延迟补偿）。
    ///
    ///     <para>★ 兜底时点：战斗开始（由遗物的 <c>AfterPlayerTurnStart</c> 首回合调用）。
    ///     <c>SceneTree.NodeAdded</c> 在"节点进树"时触发，但战斗骨架可能
    ///     **复用已有节点 / 换骨架数据**（不产生 NodeAdded）⇒ 靠它覆盖不到。
    ///     每场战斗刷一次，代价是一次树遍历（几十个节点），与轮询无关。</para>
    /// </summary>
    private static readonly double[] ApplyNowRetryDelays = { 0.10, 0.30 };

    internal static void ApplyNow(string why)
    {
        EnsureLoaded();
        if (Engine.GetMainLoop() is not SceneTree tree || tree.Root == null)
        {
            OrcaLog.Warn($"[Orca] 黑纱透明度：{why} 时拿不到场景根，本次跳过");
            return;
        }

        int hits = ApplyToTree(tree.Root);
        OrcaLog.Info($"[Orca] 黑纱透明度：{why} → 扫全树命中 {hits} 个槽位（{Display}）", 2);

        // ★ 命中就**不再补刷**：用户实测 2026-11-04「模型重置了一下」——
        //   旧写法无条件在 0.2/0.6s 再写一遍，若期间引擎重设过槽位色，就会再翻一次（可见的跳变）。
        //   没命中才继续往下试，一旦命中立即停止。
        if (hits == 0) RetryUntilHit(null, ApplyNowRetryDelays, 0, "战前补偿");
    }

    /// <summary>
    ///     串行重试：每次尝试后若命中 &gt; 0 就**停**；全都没命中才走下一档。
    ///     <paramref name="sprite" /> 为 null 时表示"扫整棵树"。
    /// </summary>
    private static void RetryUntilHit(Node? sprite, double[] delays, int index, string why)
    {
        if (index >= delays.Length) return;
        if (Engine.GetMainLoop() is not SceneTree tree || tree.Root == null) return;

        var timer = tree.CreateTimer(delays[index]);
        timer.Timeout += () =>
        {
            if (sprite != null && !GodotObject.IsInstanceValid(sprite)) return;

            int hits = sprite != null ? ApplyTo(sprite, why) : ApplyToTree(tree.Root);
            if (hits > 0) return;                    // ★ 命中即停
            RetryUntilHit(sprite, delays, index + 1, why);
        };
    }

    /// <summary>节点进树回调：只认 Spine 骨架节点（类型名比对是唯一开销）。</summary>
    private static void OnSpineNodeAdded(Node node)
    {
        try
        {
            if (!GodotObject.IsInstanceValid(node)) return;
            if (node.GetClass() != MegaSprite.spineClassName) return;

            int hits = TrackAndApply(node);
            OrcaLog.Info($"[Orca] 黑纱透明度：骨架进树 → 命中 {hits} 个槽位（{Display}）", 2);

            // ★ 命中即停（同上：避免二次刷新造成可见的跳变）；没命中才补两次。
            if (hits == 0) RetryUntilHit(node, NodeAddedRetryDelays, 0, "NodeAdded 补偿");
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 黑纱透明度：NodeAdded 回调出错（本条骨架跳过）：{ex.Message}", 2);
        }
    }

    /// <summary>记住这个 SpineSprite 并立刻套上当前倍数（套皮后调用）。</summary>
    internal static int TrackAndApply(Node spineSprite)
    {
        EnsureLoaded();
        EnsureNodeHook();                   // 首次套皮时把 NodeAdded 接上（覆盖之后的所有场景）
        Track(spineSprite);
        return ApplyTo(spineSprite, "套皮后");
    }

    private static void Track(Node spineSprite)
    {
        foreach (var tracked in Tracked)
        {
            if (ReferenceEquals(tracked, spineSprite)) return;      // 已在表里
        }
        Tracked.Add(spineSprite);
    }

    /// <summary>把当前倍数应用到所有还在场的 SpineSprite 上（改完值立刻可见）。</summary>
    private static int ReapplyAll()
    {
        // 先剪掉已被引擎释放的节点（Godot 节点由场景树持有，这里只留引用、不阻止回收）
        Tracked.RemoveAll(obj => !GodotObject.IsInstanceValid(obj));

        var n = 0;
        foreach (var obj in Tracked)
        {
            if (obj is Node node) n += ApplyTo(node, "改值后");
        }
        return n;
    }

    /// <summary>
    ///     把当前倍数写进该骨架里所有目标槽位；返回命中的槽位数。
    ///     <para>命中 0 是**正常情况**：板甲皮肤没有这几个件。</para>
    /// </summary>
    private static int ApplyTo(Node spineSprite, string why)
    {
        try
        {
            if (!GodotObject.IsInstanceValid(spineSprite)) return 0;

            var mega = new MegaSprite(spineSprite);
            if (mega.BoundObject == null) return 0;          // ★ 空引用防线：某些节点只是名字像，没有绑定对象
            var skeleton = mega.GetSkeleton();
            if (skeleton == null || skeleton.BoundObject == null) return 0;

            var slotsVariant = skeleton.BoundObject.Call("get_slots");
            if (slotsVariant.VariantType != Variant.Type.Array) return 0;

            var hit = 0;
            var scanned = 0;
            var orcaLike = false;                            // ★ 只有"像奥卡"的骨架才摊开 dump（敌人骨架会占掉一次性名额）
            var dump = new List<string>();
            foreach (var item in slotsVariant.AsGodotArray())
            {
                var slot = item.AsGodotObject();
                if (slot == null) continue;
                scanned++;

                var slotName = SlotLabel(slot);
                if (!orcaLike && LooksLikeOrca(slotName)) orcaLike = true;

                var attachmentVariant = slot.Call("get_attachment");
                var attachmentName = string.Empty;
                if (attachmentVariant.VariantType == Variant.Type.Object)
                {
                    var attachment = attachmentVariant.AsGodotObject();
                    if (attachment != null) attachmentName = attachment.Call("get_name").AsString();
                }

                if (dump.Count < DumpLimit)
                {
                    dump.Add($"{slotName}={(attachmentName.Length == 0 ? "<无件>" : attachmentName)}");
                }

                // ★ 主判据 = 槽位名（实测与 region 名同名）；attachment 名作兜底。
                //   分组映射在 OrcaPartGroups（单一来源）；不在任何组的件保持原样。
                var group = OrcaPartGroups.GroupOf(slotName) ?? OrcaPartGroups.GroupOf(attachmentName);
                if (group == null) continue;

                // (k,k,k,k) = RGB 与 α 同乘 k ⇒ 与贴图级预乘同比缩放等价
                float k = Multipliers[(int)group.Value];
                slot.Call("set_color", new Color(k, k, k, k));
                hit++;
            }

            if (hit > 0)
            {
                OrcaLog.Info($"[Orca] 黑纱透明度 {Display} 已应用到 {hit} 个槽位（{why}）", 2);
            }
            else if (!_dumpedSlots && orcaLike)
            {
                // ★ 只在第一次"**奥卡骨架**一个都没匹配上"时摊开真实「槽位=件名」：
                //   否则"命中 0"永远说不清是件名不同、还是件根本没挂在该皮肤上。
                //   ⚠️ 必须限定 orcaLike：日志实据显示敌人的骨架（tendril_*/body/low_knob_*）
                //   会先跑一遍，把一次性名额占掉 ⇒ 奥卡自己的清单反而永远看不到。
                _dumpedSlots = true;
                OrcaLog.Info($"[Orca] 黑纱透明度：奥卡骨架扫了 {scanned} 个槽位，没有目标件。"
                             + $"前 {dump.Count} 条「槽位=件名」：{string.Join(" | ", dump)}", 2);
            }
            return hit;
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 黑纱透明度应用失败（{why}，不影响画面其余部分）：{ex.Message}", 2);
            return 0;
        }
    }

    /// <summary>判断这条骨架是否"像奥卡"（用于限制诊断输出，避免被敌人骨架占掉一次性名额）。</summary>
    private static bool LooksLikeOrca(string slotName)
    {
        if (string.IsNullOrEmpty(slotName)) return false;
        return slotName.Contains("Skirt", StringComparison.OrdinalIgnoreCase)
            || slotName.Contains("Dress", StringComparison.OrdinalIgnoreCase)
            || slotName.Contains("Hair", StringComparison.OrdinalIgnoreCase)
            || slotName.Contains("Voile", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     槽位名（<c>slot.get_data().get_name()</c>；取不到就退回问号，不抛）。
    ///     <para>只用于诊断输出——匹配件名走的是 attachment 名，不是槽位名。</para>
    /// </summary>
    private static string SlotLabel(GodotObject slot)
    {
        try
        {
            var dataVariant = slot.Call("get_data");
            if (dataVariant.VariantType != Variant.Type.Object) return "?";
            var data = dataVariant.AsGodotObject();
            if (data == null) return "?";
            return data.Call("get_name").AsString();
        }
        catch (Exception)
        {
            return "?";   // 诊断用：取不到槽位名不该影响主流程，但也只在诊断里出现
        }
    }
}
