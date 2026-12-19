using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;

namespace OrcaCharacter;

/// <summary>
///     银龙血统（起始遗物）。规格（用户口径）：
///       ① 每次受到一次伤害 → 本场战斗内**临时**获得 floor(所受伤害 × 50%) 点生命上限（**不回复生命**）；
///       ② 每回合若生命值没有受到伤害 → 回复 ceil(最大生命值 × 2%) 点生命；
///       ③ 触发时要有**原版遗物的触发特效**（`RelicModel.Flash()`，public ✓，不用反射私有方法）；
///       ④ 触发时能量球形态切回**龙头**（用户点名的 A 方案）。
///
///     API 依据（都来自 `_api\\sts2.api.txt` + 反编译 `CreatureCmd`）：
///       · 钩子在 `AbstractModel` 上可覆写：`AfterDamageReceived(ctx, target, DamageResult, props, dealer, cardSource)` /
///         `AfterPlayerTurnStart(ctx, player)` / `AfterCombatEnd(CombatRoom)`；
///       · `CreatureCmd.GainMaxHp` **会顺带回血**（内部 `await Heal(...)`）⇒ 规格要"不回复生命"，
///         所以改用 `CreatureCmd.SetMaxHp(creature, 当前上限 + 加成)`（纯加上限）；
///       · `DamageResult.UnblockedDamage` = 实际掉的血（被完全格挡时为 0 ⇒ 不算"受到伤害"）；
///       · 遗物触发特效 = `RelicModel.Flash()`（public）。
/// </summary>
public sealed class OrcaBloodline : RelicModel
{
    /// <summary>
    ///     ★ 战斗开始**之前**刷一次黑纱透明度。
    ///
    ///     <para>时机的来由（用户实测 2026-11-04）：「人物模型在回合开始弹出前就加载好了，
    ///     补丁却在弹出后才改纱布」⇒ 挂在第一回合（<c>AfterPlayerTurnStart</c>）太晚，会看到一次跳变。
    ///     <c>AbstractModel.BeforeCombatStart()</c> 早于战斗界面亮相 ⇒ 这里是正确的时点。
    ///     另配 0.2/0.6s 两次补偿（骨架可能比这个回调稍晚建好）。</para>
    /// </summary>
    public override Task BeforeCombatStart()
    {
        OrcaVeilTuner.ApplyNow("战斗开始(战前)");

        // ★ 2026-12-09 新增（防御性收尾）：**开战前**再清一次印记 / 临时消耗词条 / 解封账本。
        //   为什么收尾要两处都做：正常路径由 AfterCombatEnd 清（见那边），但"中途退出战斗再读档"
        //   之类的情形不保证走到那里；而印记是把 `CardKeyword.Unplayable` 挂在 CardModel 上
        //   ⇒ 一旦残留，牌组里那几张牌会**永久打不出**。开战前无战斗状态可读，
        //   清除动作用的是已记录的引用，两个钩子里都跑一遍是安全的（幂等）。
        OrcaPack3State.ResetAll("战斗开始(战前)");

        return Task.CompletedTask;
    }

    /// <summary>受伤转血上限的比例（50%）。</summary>
    private const decimal DamageToMaxHpRatio = 0.5m;

    /// <summary>
    ///     每回合回血的基准比例（最大生命的百分比）。
    ///
    ///     <para>★ 2026-12-09：由 <c>private</c> 放开为 <c>internal</c>，供
    ///     <see cref="OrcaBloodScaleArmorPower" />（锻鳞血甲「每失去生命就触发银龙血统的回血」）
    ///     取用 —— **数值仍只有这一处**（单一来源），不代表规则变了。</para>
    /// </summary>
    internal const decimal HealRatio = 0.02m;

    /// <summary>
    ///     ★★ 上回合**是否被敌人打过** —— 只给 ②（回合回血）的"翻倍"判定用。
    ///
    ///     <para>⚠️ 与 ① 的判定**必须分开**：
    ///     ① 要含自残（卖血是启动燃料，走 <c>AfterCurrentHpChanged</c>）；
    ///     ② 只认**敌人打的**（自残不算"受到伤害"）。
    ///     理由：奥卡整套牌都在卖血自残，若自残也把"无伤"判掉，**翻倍永远拿不到**，
    ///     与用户"卖血获得临时血上限来启动"的设计直接对立。</para>
    ///
    ///     <para>挂点在 <see cref="AfterDamageReceived" /> —— 它签名里**带 <c>dealer</c>**，
    ///     而 <c>AfterCurrentHpChanged</c> 看不见伤害来源，所以只能挂这里。
    ///     另外自残走的是 <c>CreatureCmd.SetCurrentHp</c>（绕过伤害管线）⇒ 天然不会触发。</para>
    /// </summary>
    private bool _hitByEnemyThisTurn;

    /// <summary>
    ///     本场战斗累计的临时血上限 —— ★ 2026-09-17 起改为**共享池** <see cref="OrcaTempHp" />
    ///     （卡牌扩充第二版的【浴血涅槃】要消耗它、【栖途】要把它转成真实上限）。
    ///     这里不再自己存字段，避免两处记账对不上。
    /// </summary>
    private static decimal TempMaxHp => OrcaTempHp.Current;

    /// <summary>★ 本场战斗是否已经说过开场白（每场只说一次）。</summary>
    private bool _spokeCombatStart;

    /// <summary>
    ///     ★★ **本场战斗的基准生命上限**（战斗开始时记下，战斗结束照它还原）。
    ///
    ///     <para>⚠️ 为什么需要它 —— 2026-09-17 实机第二次 bug 的根因：
    ///     **`CreatureCmd.SetMaxHp` 对玩家生物过不了回合边界**。
    ///     实机日志实锤（同一个战斗内）：
    ///     <code>
    ///     掉血 16 → 本场临时血上限 +8（累计 +35，当前上限 94）
    ///     未受伤回合 → 回复 2 点生命（60/60）     ← 回合开始，上限被同步回持久值 60
    ///     掉血 12 → 本场临时血上限 +6（累计 +41，当前上限 66）  ← 60 + 6
    ///     …
    ///     战斗结束，临时血上限 -52 已还原（当前上限 27）        ← 79 - 52，永久亏 33
    ///     </code>
    ///     ⇒ 池子在累加、上限却每逢回合开始被打回基准。所以**还原绝不能做减法**，
    ///     必须**绝对写回基准值**（幂等，无论引擎有没有清过都不会亏）。</para>
    /// </summary>
    private decimal _combatBaseMaxHp;

    /// <summary>
    ///     ★★ <b>2026-10-07 新增：本局"真实赚到的生命上限"账本</b> —— 只有**真实增益**会记这里
    ///     （击杀奖励、栖途转化…），每笔都由 <see cref="AdvanceCombatBase" /> 同步。
    ///
    ///     <para><b>为什么要它</b>：实机日志实锤——战斗1收尾明明把上限写回 62，
    ///     战斗2开局生物上限却是 **68**（多出来的 6 正好等于上一场第一笔临时上限"掉血 12 → +6"）
    ///     ⇒ 引擎会把我们为了"临时上限"写的 <c>SetMaxHp</c> 吞进持久值。
    ///     只靠"收尾绝对写回"救不回来（那一步在引擎写回**之后**才生效）⇒ 开局必须按**账本**校正。</para>
    /// </summary>
    private decimal _earnedRealMaxHp;

    /// <summary>
    ///     ★★ 上一场战斗里"临时上限贴到过的峰值"（= <see cref="OrcaTempHp" /> 的峰值）。
    ///     <para>只用于开局校正的判据：观测到的超账本增量**不超过这个峰值**时，
    ///     判为"引擎把临时上限写进了持久值"⇒ 按账本扣回（不认这笔）。
    ///     超过峰值则认作**别的来源给的**真实增益（不会误删别人的收益）。</para>
    /// </summary>
    private decimal _lastBattleTempPeak;

    /// <summary>
    ///     ★ 重入闸门（审查发现的真实缺陷）：我们自己在钩子里调 <c>SetMaxHp</c> 会**再次**引发
    ///     "当前生命变化"（降上限时会截断当前生命）⇒ 二次触发本钩子 ⇒ 反复加血上限。
    ///     战斗结束还原上限那一步尤其危险。所以自己的操作期间屏蔽钩子。
    /// </summary>
    private bool _applying;

    /// <summary>
    ///     ★★ <b>2026-10-07 新增：这一下掉血是不是"敌人打的"</b> —— 只给【栖途】的触发判定用
    ///     （权威 卡牌说明2.txt L46：「在没有受到敌人伤害（烧血自残不算）的情况下触发【银龙血统】时，
    ///     获得1层再生」）。
    ///
    ///     <para>为什么不能在 <see cref="AfterCurrentHpChanged" /> 里判：那个钩子的签名只有
    ///     <c>(Creature, decimal)</c>，<b>看不见伤害来源</b>（这也正是 ① 必须含自残、而 ② 只能改用
    ///     <see cref="AfterDamageReceived" /> 判"被敌人打"的原因）。而
    ///     <c>ModifyHpLostAfterOsty(target, amount, props, dealer, cardSource)</c> 的签名里
    ///     <b>带 dealer</b>，且在"扣血"**之前**被调用 ⇒ 在那里打标、在生命变化钩子里消费。</para>
    ///
    ///     <para>⚠️ <b>必须清零，否则会串味</b>：被完全格挡时生命不变 ⇒ <c>AfterCurrentHpChanged</c>
    ///     根本不触发，这个标记就会残留到下一次（可能是自残的）掉血上 ⇒ 把该发的【再生】判掉 ✗。
    ///     所以 <see cref="AfterDamageReceived" /> 里**无条件**先清一次（那是"这一下伤害处理完了"的
    ///     天然收尾点）。自残走 <c>SetCurrentHp</c>、绕过伤害管线 ⇒ 天然不会打这个标 ✓。</para>
    /// </summary>
    private bool _enemyHitInFlight;

    public override RelicRarity Rarity => (RelicRarity)1;   // Starter

    /// <summary>基名（别处若按基名找图就用它）。</summary>
    protected override string IconBaseName => "orca_horn";

    /// <summary>小图标（战斗里那条遗物栏，80×80）＝ 我们自己带的图，不走原版遗物图集。</summary>
    public override string PackedIconPath => ImageHelper.GetImagePath("relics/orca_horn.png");

    /// <summary>大图标（遗物详情 / 图鉴，256×256）＝ 同一只角的放大版。</summary>
    protected override string BigIconPath => ImageHelper.GetImagePath("relics/orca_horn_big.png");

    /// <summary>轮廓图（不可用状态）＝ 同一张，后续有专门轮廓图再换。</summary>
    protected override string PackedIconOutlinePath => ImageHelper.GetImagePath("relics/orca_horn.png");

    /// <summary>
    ///     ★★ <b>掉血来源打标</b>（2026-10-07 新增）：伤害管线在"扣血之前"调这里，而且**签名带 dealer**
    ///     ⇒ 这是唯一能标出"这一下是敌人打的"的位置（反编译实据：
    ///     <c>AbstractModel.ModifyHpLostAfterOsty(Creature target, decimal amount, ValueProp props,
    ///     Creature? dealer, CardModel? cardSource)</c>）。自残走 <c>SetCurrentHp</c> ⇒ 绕过伤害管线，
    ///     天然不会打标 ✓（与 ① 的既有口径一致）。</para>
    ///
    ///     <para>★ 这是个**纯函数**（返回值就是放行的掉血量），绝不能在里面 await ——
    ///     只打一个 bool 标记，与浴血涅槃的 <c>_pending</c> 打标是同一套做法。</para>
    /// </summary>
    public override decimal ModifyHpLostAfterOsty(
        Creature target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource, DamagePreviewTiming timing)
    {
        try
        {
            // 0.115：预览调用（Immediate / Poison）只是界面预演，不是真挨打 —— 不能给它打「敌人伤害」标记。
            if (timing != DamagePreviewTiming.None) return amount;

            var me = Owner?.Creature;
            if (me != null && target == me && amount > 0 && dealer != null && dealer != me)
            {
                _enemyHitInFlight = true;
            }
        }
        catch (Exception ex)
        {
            // 不静默吞：打标失败只会让【栖途】少发一次【再生】（偏保守），但根因必须可查。
            OrcaLog.Warn($"[Orca] 银龙血统·掉血来源打标出错（本次按非敌人伤害处理）：{ex.Message}", 2);
        }
        return amount;
    }

    /// <summary>
    ///     ① 只要**当前生命下降**就触发（用户口径："受到伤害就会触发遗物，**包括自残的**"）。
    ///
    ///     ★ 为什么挂在 <c>AfterCurrentHpChanged</c> 而不是 <c>AfterDamageReceived</c>：
    ///     我们的嗜血龙剑自残用的是 <c>CreatureCmd.SetCurrentHp(CurrentHp - n)</c>，
    ///     **完全绕过伤害管线** ⇒ 伤害钩子收不到（实测：自残不掉血上限）。
    ///     而"当前生命变化"这个钩子对**一切**掉血都生效（敌人伤害、自残、其它失去生命），
    ///     且被完全格挡时生命不变 ⇒ 自然不触发（符合原规格"受到伤害"）。
    ///     <paramref name="delta" /> 为负 = 掉血；治疗（正值）不触发。
    /// </summary>
    public override async Task AfterCurrentHpChanged(Creature creature, decimal delta)
    {
        if (_applying) return;                      // ★ 自己的 SetMaxHp 引发的回调，直接忽略
        try
        {
            var me = Owner?.Creature;
            if (me == null || creature != me) return;

            // ★★ 只在**战斗进行中**生效。
            //    非战斗期（开局初始化 / 读档恢复 / 战斗收尾）也会产生"当前生命变化"，
            //    那不是"受伤"；若照记会把池子灌大，而战斗结束是按**池子**还原上限的
            //    ⇒ 净效果就是**永久掉血上限**（2026-09-17 实机 bug：一局打完 60 → 34）。
            if (!CombatManager.Instance.IsInProgress) return;

            // ★ 2026-09-23：治疗（delta > 0）⇒ 回血台词；这里原来直接 return，先接一句再走。
            if (delta > 0)
            {
                if (CombatManager.Instance.IsInProgress) OrcaSpeech.SayEvent(me, "heal");
                return;
            }

            int lost = (int)Math.Floor(-delta);
            if (lost <= 0) return;                  // 治疗（正值）不触发；日志不再逐次刷屏（审查：降噪）

            // ★★ 2026-10-07：这一下掉血是不是**敌人打的** —— 由 ModifyHpLostAfterOsty 打标，
            //    在这里**读完即清**（消费掉，免得串到下一次掉血上）——【栖途】的触发判定要用它。
            bool fromEnemy = _enemyHitInFlight;
            _enemyHitInFlight = false;

            // ★★ 2026-09-23：这里**不再**置 `_damagedThisTurn`。
            //    ①（受伤 → 本场临时上限）必须**含自残** —— 用户口径：
            //      "受到伤害就会触发遗物，包括自残的"、"卖血就是在本场战斗内获得临时生命上限而启动"
            //      ⇒ 自残是**启动燃料**，绝不能在这里判掉。
            //    ②（回合回血）的"受到伤害"是另一套判定，只认**敌人打的**，见 AfterDamageReceived。
            decimal bonus = Math.Floor(lost * DamageToMaxHpRatio);
            if (bonus <= 0) return;

            // ★★ 记账必须记「**实际生效**的增量」，不是"打算加多少"。
            //    反编译实据（`CreatureCmd.SetMaxHp`）：它 `return newMaxHp - oldMaxHp;`
            //    —— 真实增量由它算好返回；若上限被引擎钳制或被别的 mod 抑制，
            //    返回 0/偏小，此时**不能**把意图值记进池子，否则战斗结束会多扣。
            //    （注：`GainMaxHp` 内部也是调 `SetMaxHp`，两者是同一套机制。）
            _applying = true;
            decimal applied;
            try { applied = await CreatureCmd.SetMaxHp(me, me.MaxHp + bonus); }
            finally { _applying = false; }

            if (applied <= 0)
            {
                OrcaLog.Info($"[Orca] 银龙血统：掉血 {lost} 但上限未真正提高（实际 +{applied}）⇒ 不记账", 2);
                return;
            }

            OrcaTempHp.Add(applied);
            _lastBattleTempPeak = Math.Max(_lastBattleTempPeak, TempMaxHp);   // ★ 记峰值（开局校正要用）
            TriggerFx($"掉血 {lost} → 本场临时血上限 +{applied}（累计 +{TempMaxHp}，当前上限 {me.MaxHp}）");

            // ★ 受伤台词（用户 2026-09-17："受伤……都会额外说话"）
            //   分类上限 2 句/场 —— 受伤太频繁，不设上限会把开场白/狂躁的额度吃光。
            OrcaSpeech.SayCapped(me, VfxDuration.Short, "hurt", 2,
                "ORCA.banter.hurt.1", "ORCA.banter.hurt.2", "ORCA.banter.hurt.3",
                "ORCA.banter.hurt.4", "ORCA.banter.hurt.5", "ORCA.banter.hurt.6");

            // ★★ 2026-10-07【栖途】联动（权威 卡牌说明2.txt L46）：
            //    "在没有受到敌人伤害（烧血自残不算）的情况下触发【银龙血统】时，获得1层再生"
            //    ⇒ 挂点选在"这一次血统**真的**触发了"之后（applied > 0 的这一支里）——
            //      与账本记账用同一个判据，不另立标准；敌人打的那一下由 fromEnemy 判掉。
            //    ⚠️ 玩家身上没【栖途】时 GetPower 返回 null ⇒ 什么都不做（正常路径，不打日志）。
            var homestead = me.GetPower<OrcaHomesteadPower>();
            if (homestead != null)
            {
                await homestead.NoteBloodlineTrigger(me, fromEnemy, $"掉血 {lost}");
            }
        }
        catch (Exception ex)
        {
            _applying = false;
            OrcaLog.Warn($"[Orca] 银龙血统·生命变化钩子出错：{ex.Message}", 2);
        }
    }

    /// <summary>
    ///     ★★ ② 的"是否受到伤害"判定 —— **只认敌人打的**（2026-09-23 新增）。
    ///
    ///     <para>反编译实据：<c>AbstractModel.AfterDamageReceived(choiceContext, target, result,
    ///     props, dealer, cardSource)</c> —— 签名里**带 <c>dealer</c>**，这是唯一能区分
    ///     "被敌人打"和"自己卖血"的钩子（<c>AfterCurrentHpChanged</c> 只有 creature + delta）。
    ///     原版遗物 <c>CentennialPuzzle</c> / <c>DemonTongue</c> / <c>SelfFormingClay</c>
    ///     都挂在这个钩子上，是标准写法。</para>
    ///
    ///     <para>①（受伤 → 临时上限）**不在这里**，仍在 <c>AfterCurrentHpChanged</c> ——
    ///     那一处要含自残。</para>
    /// </summary>
    public override Task AfterDamageReceived(PlayerChoiceContext choiceContext, Creature target,
        DamageResult result, ValueProp props, Creature? dealer, CardModel? cardSource)
    {
        try
        {
            // ★★ 2026-10-07：这一下伤害处理完了 ⇒ **无条件**清掉落血来源标记（理由见 _enemyHitInFlight）。
            //    必须放在下面任何 return 之前 —— 被完全格挡时生命不变、AfterCurrentHpChanged 不会触发，
            //    少了这一清，标记会残留到下一次自残上，把该发的【再生】判掉 ✗。
            _enemyHitInFlight = false;

            var me = Owner?.Creature;
            if (me == null || target != me) return Task.CompletedTask;
            if (dealer != null && dealer == me) return Task.CompletedTask;   // 自己打自己 ≠ 被敌人打
            if (result.UnblockedDamage <= 0) return Task.CompletedTask;      // 被完全格挡 = 没受伤
            _hitByEnemyThisTurn = true;

            // ★ 2026-09-23：事件类台词（用户："受到重击，格挡伤害…都有的"）。
            //   完全挡下（总伤 > 0 但一点没漏）⇒ blocked；一次漏掉的血够多 ⇒ heavyHurt。
            if (result.TotalDamage > 0)
            {
                if (result.UnblockedDamage <= 0)
                {
                    OrcaSpeech.SayEvent(me, "blocked");
                }
                else
                {
                    decimal heavy = Math.Max(15m, Math.Floor(me.MaxHp * 0.25m));
                    if (result.UnblockedDamage >= heavy) OrcaSpeech.SayEvent(me, "heavyHurt");
                }
            }
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 银龙血统·受伤判定出错：{ex.Message}", 2);
        }
        return Task.CompletedTask;
    }

    /// <summary>② 回合开始：回 ceil(MaxHp × 2%)；上回合没被敌人打 ⇒ 翻倍（再发一份）。</summary>
    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        try
        {
            if (Owner == null || player != Owner) return;

            // ★★ 回合开始：① 第一回合记下**基准上限**；② 把「基准 + 临时池」**绝对写回**。
            //    引擎会在回合开始把上限同步回持久值 ⇒ 必须每回合重新施加一次，
            //    否则临时上限只在打出那一个回合内有效（实机第二个 bug）。
            //    用**绝对目标**而不是增量 ⇒ 幂等：引擎没清也不会翻倍，清了也会补回来。
            var self = Owner.Creature;
            if (_combatBaseMaxHp <= 0)
            {
                decimal observed = self.MaxHp;
                decimal expected = Orca.StartingMaxHp + _earnedRealMaxHp;
                decimal drift = observed - expected;

                // ★★ 2026-10-07 修「临时上限被引擎写进持久值」（用户实机：4 个怪却多了 14 点上限）。
                //    引擎侧实据：CreatureCmd.SetMaxHp 只调 creature.SetMaxHpInternal
                //    （CreatureCmd.cs:895-905），全工程**没有任何"上限变化"钩子**（AfterMaxHp* 零命中）
                //    ⇒ 无法从钩子侧拦；只能在每场开局**按自己的账本**判断并扣回。
                if (drift > 0 && drift <= _lastBattleTempPeak)
                {
                    OrcaLog.Warn($"[Orca] 银龙血统：本场开局上限 {observed} 比账本 {expected} 多 {drift}"
                               + $"（≤ 上场临时峰值 {_lastBattleTempPeak}）"
                               + " ⇒ 判为引擎把临时上限写进了持久值，按账本扣回");
                    _applying = true;
                    try { await CreatureCmd.SetMaxHp(self, expected); }
                    finally { _applying = false; }
                    observed = self.MaxHp;
                }
                else if (drift > 0)
                {
                    OrcaLog.Info($"[Orca] 银龙血统：开局上限 {observed} 比账本 {expected} 多 {drift}"
                               + $"（> 上场临时峰值 {_lastBattleTempPeak}）⇒ 认作**别的来源**给的真实增益，并入账本", 2);
                }
                else if (drift < 0)
                {
                    OrcaLog.Warn($"[Orca] 银龙血统：开局上限 {observed} 比账本 {expected} 少 {-drift}"
                               + " ⇒ 按观测值记基准（不凭空补，避免与别处的上限改动打架）");
                }

                _combatBaseMaxHp = observed;
                _earnedRealMaxHp = observed - Orca.StartingMaxHp;   // 账本与观测对齐（单一来源）
                _lastBattleTempPeak = 0;                            // 峰值只服务"上一场 → 本场"这一次判断
                OrcaLog.Info($"[Orca] 银龙血统：本场基准生命上限 = {_combatBaseMaxHp}"
                           + $"（账本 = 初始 {Orca.StartingMaxHp} + 真实增益 {_earnedRealMaxHp}）", 2);
            }

            decimal want = _combatBaseMaxHp + TempMaxHp;
            if (self.MaxHp != want)
            {
                if (TempMaxHp > 0)
                {
                    OrcaLog.Info($"[Orca] 银龙血统：回合开始重挂临时上限 "
                             + $"{self.MaxHp} → {want}（基准 {_combatBaseMaxHp} + 临时 {TempMaxHp}）", 2);
                }

                _applying = true;
                try { await CreatureCmd.SetMaxHp(self, want); }
                finally { _applying = false; }
            }

            // ★ 本场第一回合：清空说话计数 + 说一句开场白
            //   （用户口径 2026-09-17："奥卡战斗冒文字气泡"；气泡颜色见 Orca.SpeechBubbleColor）
            if (!_spokeCombatStart)
            {
                _spokeCombatStart = true;
                OrcaSpeech.ResetCombat();
                OrcaSpeech.SayOne(Owner.Creature, VfxDuration.Standard,
                    "ORCA.banter.combatStart.1", "ORCA.banter.combatStart.2", "ORCA.banter.combatStart.3",
                    "ORCA.banter.combatStart.4", "ORCA.banter.combatStart.5", "ORCA.banter.combatStart.6");
            }

            // ★★ 2026-09-23 用户口径改版：
            //    「每回合过去后，回复 2% **当前最大生命值**的生命，**若没有受到伤害则翻倍回复**」
            //    · 基础那份**无条件**发（挨打也发）—— 这是保底再生，解决"挨一下整回合白板"
            //    · 上回合**没被敌人打** ⇒ 再发一份（合计 2 份 ≈ 4%）
            //    · 分母是 `me.MaxHp`（**含本场临时上限**）⇒ 卖血把上限顶上去，回血自动跟着涨 = 启动
            if (_hitByEnemyThisTurn)
            {
                OrcaLog.Info("[Orca] 银龙血统：上回合被敌人打过 ⇒ 只回基础那份", 2);
            }

            var me = Owner.Creature;
            decimal perTurn = Math.Ceiling(me.MaxHp * HealRatio);
            decimal heal = _hitByEnemyThisTurn ? perTurn : perTurn * 2;
            if (heal > 0)
            {
                await CreatureCmd.Heal(me, heal, true);
                TriggerFx($"回合回血 {heal} 点"
                          + $"{(_hitByEnemyThisTurn ? "（挨打·基础）" : "（无伤·翻倍）")}"
                          + $"（{me.CurrentHp}/{me.MaxHp}）");

                // ★★ 2026-10-07【栖途】的**第二个触发点**（用户口径："没有受到敌人伤害，
                //    用格挡触发银龙回血也是有再生的"）：
                //    回合回血本身就是【银龙血统】的一次触发 ⇒ 只要上一回合**没有真的挨打**
                //    （判据就是这里现成的 _hitByEnemyThisTurn —— 它只认"真漏了生命"的攻击，
                //      被完全格挡 ⇒ 不算挨打 ⇒ 走"无伤·翻倍"这一支）就给 1 层【再生】。
                //    挨打那一支（只回基础那份）**不给**（权威：在没有受到敌人伤害的情况下）。
                if (!_hitByEnemyThisTurn)
                {
                    var homestead = me.GetPower<OrcaHomesteadPower>();
                    if (homestead != null)
                    {
                        await homestead.NoteBloodlineTrigger(me, fromEnemy: false, why: "回合回血（上回合无伤）");
                    }
                }
            }

            _hitByEnemyThisTurn = false;      // 新回合重新计数
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 银龙血统·回合钩子出错：{ex.Message}", 2);
        }
    }

    /// <summary>
    ///     ★ **击杀台词**（用户 2026-09-17："击杀敌人都会额外说话"）。
    ///
    ///     <para>挂点 = <c>AbstractModel.AfterDeath</c>（任何生物死亡都会广播）。
    ///     只认**敌人**死亡：<c>!creature.IsPlayer</c>；玩家自己死了不冒台词。
    ///     分类上限 2 句/场，与其它类别共享每场 4 句的总额度。</para>
    ///
    ///     <para>★★ <b>2026-12-09 签名修正（引擎版本漂移，必须知道）</b>：
    ///     本机 <c>sts2.dll</c> 已更新到 <b>2026-11-25</b> 那一版，<c>AbstractModel.AfterDeath</c>
    ///     的签名从 4 个参数变成了 5 个 —— 中间多出一个 <c>CardModel source</c>（致死的那张牌）：
    ///     <code>
    ///     // 反射读当前 sts2.dll（唯一可信判据，不靠记忆）：
    ///     AfterDeath(PlayerChoiceContext choiceContext, Creature creature, CardModel source,
    ///                Boolean wasRemovalPrevented, Single deathAnimLength)
    ///     </code>
    ///     ⇒ 旧源码（4 参数）**编译不过**（CS0115 "没有找到适合的方法来重写"）。
    ///     本卡的击杀台词与"死于哪张牌"无关，故新参数**只接收不使用**（命名 <c>source</c> 保持语义清楚）。</para>
    /// </summary>
    public override Task AfterDeath(
        PlayerChoiceContext choiceContext, Creature? creature, CardModel? source,
        bool wasRemovalPrevented, float deathAnimLength)
    {
        try
        {
            if (wasRemovalPrevented) return Task.CompletedTask;          // 死亡被阻止 ⇒ 没死成
            if (!CombatManager.Instance.IsInProgress) return Task.CompletedTask;
            if (creature == null || creature.IsPlayer) return Task.CompletedTask;

            var me = Owner?.Creature;
            if (me == null || me.IsDead) return Task.CompletedTask;

            OrcaSpeech.SayCapped(me, VfxDuration.Short, "kill", 2,
                "ORCA.banter.kill.1", "ORCA.banter.kill.2", "ORCA.banter.kill.3",
                "ORCA.banter.kill.4", "ORCA.banter.kill.5", "ORCA.banter.kill.6");
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 击杀台词出错：{ex.Message}", 2);
        }

        return Task.CompletedTask;
    }

    // ★ 2026-10-04 移除：原先这里 override AfterCombatVictory 调用
    //   OrcaReverseScaleSource.GrantOnBossVictory（BOSS 战胜利按 0.5 概率给逆鳞/睥睨）。
    //   用户口径：「BOSS 专属奖励卡牌还是没掉落，去掉专属奖励吧，回归肉鸽随机属性」
    //   ⇒ 掉落机制整体移除；逆鳞与睥睨已放回普通随机池（见 Pools.cs），
    //     通过常规战斗奖励 / 商店获得。此处不再 override，回归基类行为。

    /// <summary>③ 战斗结束：把本场临时加上去的血上限还原。</summary>
    public override async Task AfterCombatEnd(CombatRoom room)
    {
        try
        {
            decimal pool = TempMaxHp;
            var me = Owner?.Creature;
            decimal basis = _combatBaseMaxHp > 0 ? _combatBaseMaxHp : (me?.MaxHp ?? 0m);

            // ★★ **不做裸减法**：目标 = max(基准, 当前上限 - 池子)，并**以基准兜底**。
            //    - 临时上限还挂着（本回合刚加过）→ 当前 = 基准+池子 → 回到基准 ✓
            //    - 临时上限已被引擎清掉（回合开始同步过）→ 当前 = 基准 → 仍是基准 ✓（旧代码这里会亏）
            //    两种情况都不会低于基准 ⇒ 永久掉血上限在数学上不可能再发生。
            if (me != null && basis > 0)
            {
                decimal before = me.MaxHp;
                decimal target = Math.Max(basis, me.MaxHp - pool);
                if (me.MaxHp != target)
                {
                    _applying = true;               // ★ 同上：降上限会截断当前生命，屏蔽钩子重入
                    try { await CreatureCmd.SetMaxHp(me, target); }
                    finally { _applying = false; }
                }

                OrcaLog.Info($"[Orca] 银龙血统：战斗结束还原 —— 基准 {basis} / 临时池 {pool} / "
                         + $"{before} → {me.MaxHp}"
                         + (before == basis && me.MaxHp == basis ? "（临时上限已被引擎同步清掉，无需处理）" : ""), 2);
            }

            OrcaTempHp.Reset();

            // ★★ 2026-12-09 新增：摘掉本场战斗留下的【印记】，并清掉卡包3 的战斗期静态账本。
            //    为什么必须在这里：印记是把 `CardKeyword.Unplayable` 挂在 CardModel 上，而卡牌模型
            //    **跨战斗存活**（战斗结束只是把牌放回牌组）⇒ 不清就会把牌组里的牌永久锁成不可打出。
            //    为什么选这个位置：银龙血统是起始遗物、必然存在，是全场唯一稳的收尾钩子
            //    （Power 会被战斗收尾清掉，不一定收得到 AfterCombatEnd）。
            OrcaPack3State.ResetAll("战斗结束");

            // ★ 峰值要留到**下一场开局**用（本轮修的那笔"临时上限被写进持久值"就靠它判）⇒ 先记后清。
            _lastBattleTempPeak = Math.Max(_lastBattleTempPeak, pool);
            _combatBaseMaxHp = 0;           // ★ 下场战斗重新记基准
            _hitByEnemyThisTurn = false;
            _spokeCombatStart = false;      // ★ 下场战斗重新说开场白
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 银龙血统·战斗结束还原出错：{ex.Message}", 2);
        }
    }

    /// <summary>
    ///     ★★ **把一笔"战斗中赚到的真实生命上限"并入本场基准** —— 2026-10-05 修：
    ///     击杀奖励（龙剑 / 魔剑，档位数值单一来源见 <see cref="OrcaKillReward" />）
    ///     在**杀掉场上最后一只敌人**时会被战斗收尾的还原抹掉。
    ///
    ///     <para><b>本次修的实机反馈</b>：杀掉**场上最后一只**敌人（战斗随即结束、进搜刮奖励界面）时
    ///     **回血冒出来了，但生命上限没有加上**；而杀第一只（死后战斗仍继续）时能正常 +2。
    ///     （回血是 <c>CreatureCmd.GainMaxHp</c> 内部 <c>await Heal(...)</c> 的副作用，
    ///     所以它反而**证明**击杀那段代码确实执行了。）</para>
    ///
    ///     <para><b>根因</b>：本类的上限管理是**绝对写回**（为什么必须是绝对写回见
    ///     <see cref="_combatBaseMaxHp" /> 的注释），而两处写回的目标值都只由
    ///     「战斗开始冻结的基准 + 临时池」构成：
    ///     <list type="bullet">
    ///       <item>回合开始重挂：<c>want = _combatBaseMaxHp + TempMaxHp</c>（见 <see cref="AfterPlayerTurnStart" />）；</item>
    ///       <item>战斗结束还原：<c>target = max(basis, MaxHp − pool)</c>（见 <see cref="AfterCombatEnd" />）。</item>
    ///     </list>
    ///     击杀奖励那笔是**真实**上限，它从来没进过「基准」⇒ 引擎一把上限同步回持久值，
    ///     下一次重算 / 收尾就按**旧基准**把它覆盖掉。</para>
    ///
    ///     <para>⇒ 谁赚到真实上限，谁就**紧随其后**把基准一起推进（本方法）。
    ///     推进之后：基准 = 战斗开始的上限 + 本场赚到的真实上限，
    ///     于是后续每回合重挂与战斗结束还原都**包含这笔**，不会再抹掉它。</para>
    ///
    ///     <para>⚠️ <b>绝不能把绝对写回改成减法</b>：2026-09-17 实机实锤（日志见
    ///     <see cref="_combatBaseMaxHp" />）—— 引擎**过不了回合边界**会自己把玩家生物的上限同步回持久值。
    ///     减法在"引擎已经清过"的那一侧会**永久亏上限**；绝对写回是幂等的，引擎清没清都不亏。
    ///     本方法只把基准抬高，**一个字都不动那套写回机制**。</para>
    /// </summary>
    /// <param name="gain">本场战斗中**真实**赚到的生命上限（击杀奖励等），必须 &gt; 0。</param>
    internal void AdvanceCombatBase(decimal gain)
    {
        if (gain <= 0) return;                  // 没赚到就不动账（边界显式；不打日志，避免每击一次刷屏）

        // ★ 2026-10-07：先记进"真实增益账本" —— 即使下面因为"基准未记录"而不动基准，
        //    账本也必须反映这笔（下一场开局的校正要用它当**期望值**）。
        _earnedRealMaxHp += gain;

        // ★★ 本场基准还没记过 = 战斗**尚未开始**或**已经结束**（`_combatBaseMaxHp` 已在 AfterCombatEnd 里归零）。
        //    这两种情况都**不许凭空造基准**：
        //      · 尚未开始：基准的语义是"战斗开始时那个真实上限"，由回合钩子按当时的 MaxHp 去记；
        //        在这里拿 gain 现造一个，会把战斗前的持久上限算漏（基准偏小 ⇒ 收尾反而把上限压低）；
        //      · 已经结束：收尾那次绝对写回**已经跑完**，此刻再抬基准不会被重算第二次，
        //        只会污染**下一场战斗**的开场记账。
        //    ⇒ 只记日志、安全返回。**不静默吞**：这行 Warn 就是"这笔上限可能已经被抹掉"的排查依据。
        if (_combatBaseMaxHp <= 0)
        {
            OrcaLog.Warn($"[Orca] 银龙血统：收到真实生命上限 +{gain}，但本场基准未记录"
                      + "（战斗尚未开始或已结束）⇒ 不动基准"
                      + "（那笔上限已由 GainMaxHp 直接写在当前上限上）", 2);
            return;
        }

        decimal before = _combatBaseMaxHp;
        _combatBaseMaxHp += gain;
        OrcaLog.Info($"[Orca] 银龙血统：本场基准生命上限 {before} → {_combatBaseMaxHp}"
                  + $"（并入战斗中赚到的真实 +{gain} ⇒ 之后每回合重挂与战斗结束还原都会算上它）", 2);
    }

    /// <summary>
    ///     ★★ **把一笔临时生命上限从生物身上真正摘掉** —— 2026-10-05 修「浴血涅槃·临时上限泄漏」。
    ///
    ///     <para><b>修的是什么</b>：<see cref="OrcaBloodNirvanaPower" /> 的 <c>SettleFromLethal</c> 原先只调
    ///     <c>OrcaTempHp.Consume(全部)</c> —— 那只减**账本**（共享池），**一个字都没动生物身上的
    ///     <c>MaxHp</c>**。而本类的收尾是**绝对写回** <c>target = Max(basis, me.MaxHp − pool_rem)</c>
    ///     （见 <see cref="AfterCombatEnd" />），池子被清零后 <c>pool_rem = 0</c>
    ///     ⇒ <c>target = basis + pool_at_settle</c> ⇒ 那笔"被消耗掉"的临时上限**被永久坐实成真实上限**。
    ///     又因为恒有 <c>basis ≤ me.MaxHp</c>，<c>Math.Max</c> 那个兜底在这种情况下**永远救不了**
    ///     （它只防"低于基准"，不防"高于基准"）。</para>
    ///
    ///     <para><b>为什么必须走这里、而不是 Power 里直接 <c>CreatureCmd.SetMaxHp</c></b>：
    ///     降上限会**截断当前生命**（引擎把 CurrentHp 钳到新上限）⇒ 再次触发
    ///     <see cref="AfterCurrentHpChanged" />；而浴血涅槃此刻正把生命钳在 1 点，截断几乎必然发生
    ///     ⇒ 钩子互相打架。本类的重入闸门 <see cref="_applying" /> 正是为这种操作准备的
    ///     （开合写法与 <see cref="AfterPlayerTurnStart" /> / <see cref="AfterCombatEnd" /> 逐字一致），
    ///     所以这一步必须**在类内**完成。</para>
    ///
    ///     <para><b>递减量口径 = 「实际挂着的临时上限」，不是"消耗掉多少"</b>
    ///     （<c>attached = Max(0, me.MaxHp − basis)</c>，再 <c>dec = Min(amount, attached)</c>）。
    ///     理由是仓库里对"引擎到底会不会在回合边界把本地玩家上限同步回持久值"有**冲突证据**：
    ///     <see cref="_combatBaseMaxHp" /> 记的 2026-09-17 实机日志说"会清"，
    ///     而 2026-10-05 的全量 IL 扫描找不到该清除路径（唯一同步点带 <c>IsMe</c> 守卫 ⇒ 只同步别人）。
    ///     ⇒ 本方法必须**在两种世界下都安全**：
    ///     <list type="bullet">
    ///       <item><b>引擎没清</b>（上限上确实挂着这笔）⇒ <c>attached == 这笔</c> ⇒ 递减它 ✓</item>
    ///       <item><b>引擎已清</b>（<c>me.MaxHp</c> 已回基准）⇒ <c>attached == 0</c> ⇒ <c>dec == 0</c>
    ///         ⇒ <b>不碰上限</b>，绝不会把上限压到基准以下 ✗ 避免。</item>
    ///     </list>
    ///     若反过来无脑按消耗量递减，第二种世界下就会把**基准**一起削掉 = 永久掉上限，
    ///     且与 <see cref="AfterCombatEnd" /> 的 <c>Math.Max(basis, …)</c> 兜底无关（那是收尾时才算的账）。</para>
    ///
    ///     <para><b>返回值</b>：实际从上限摘掉的量（0 = 没碰上限，含"没挂"与"拿不到基准"两种情形），
    ///     调用方据此记日志。**边界一律显式**：<c>amount &lt; 0</c> 直接返回 0（不该发生）；
    ///     基准未记录 ⇒ <c>Warn</c> + 返回 0（**不静默吞**、不凭空造基准）；
    ///     <c>dec == 0</c> ⇒ <c>Info</c> + 返回 0；新上限还夹一道 <c>&gt;= 1</c> 的保护。</para>
    /// </summary>
    /// <param name="amount">想摘掉的临时上限（&gt; 0）；实际摘掉量取它与"身上挂着的量"的较小值。</param>
    /// <returns>实际从 <c>MaxHp</c> 上摘掉的量。</returns>
    internal async Task<decimal> ConsumeAttachedTempMaxHp(decimal amount)
    {
        if (amount < 0) return 0;               // 负值无意义（调用方传的是池子消耗量，恒 ≥ 0）

        var me = Owner?.Creature;
        if (me == null) return 0;               // 没生物可摘（遗物尚未挂到玩家身上）

        // ★★ 基准未记录 —— 与 AdvanceCombatBase 同一套边界纪律（见其注释）：**不凭空造基准**。
        //    成因很清楚：(_combatBaseMaxHp) 由 AfterPlayerTurnStart 在**本场第一个回合开始**时记录、
        //    由 AfterCombatEnd 归零。浴血涅槃只能"打出牌之后、战斗结束之前"触发 ⇒ 基准必然已记录。
        //    走到这里说明有别的路径绕过钩子改了上限（别的 mod / 控制台）⇒ 此刻 MaxHp 里的临时成分
        //    无法判定，任何"猜"都可能把基准削掉，故**只记日志、不动上限**
        //    （代价是那笔临时上限仍会被收尾坐实 —— 与修前同级，不会更坏）。
        if (_combatBaseMaxHp <= 0)
        {
            OrcaLog.Warn($"[Orca] 银龙血统：收到摘除临时上限 {amount}，但本场基准未记录"
                      + "（战斗尚未开始或已结束）⇒ 不碰上限，只消耗账本", 2);
            return 0;
        }

        decimal before = me.MaxHp;
        decimal basis = _combatBaseMaxHp;

        // ★ 口径见方法摘要：只摘**身上确实挂着**的那部分。
        decimal attached = Math.Max(0m, before - basis);
        decimal dec = Math.Min(amount, attached);

        if (dec <= 0)
        {
            OrcaLog.Info($"[Orca] 银龙血统：临时上限消耗 {amount}，但上限 {before} 上没挂着临时成分"
                      + $"（基准 {basis}）⇒ 不改上限", 2);
            return 0;
        }

        decimal target = Math.Max(1m, before - dec);   // 下限夹一道，绝不把上限压到 1 以下
        _applying = true;                              // ★ 同上：降上限会截断当前生命，屏蔽钩子重入
        try { await CreatureCmd.SetMaxHp(me, target); }
        finally { _applying = false; }

        OrcaLog.Info($"[Orca] 银龙血统：临时上限消耗 {amount} ⇒ 实际从上限摘掉 {dec}"
                  + $"（上限 {before} → {me.MaxHp}，基准 {basis}）", 2);
        return dec;
    }

    /// <summary>统一的触发表现：原版遗物闪光特效 + 能量球形态切回龙头 + 日志。</summary>
    private void TriggerFx(string what)
    {
        try
        {
            Flash();                       // ★ 原版遗物触发特效（用户点名要"能看到遗物那里出现触发特效"）
            OrcaOrbIcon.ShowDragon();      // ★ 触发时能量球切回龙头形态
            OrcaLog.Info($"[Orca] 银龙血统触发：{what}", 2);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 银龙血统触发表现出错：{ex.Message}", 2);
        }
    }
}