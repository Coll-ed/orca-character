using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.ValueProps;

namespace OrcaCharacter;

// ═══════════════════════════════════════════════════════════════════════
//  卡牌扩充第三版 · 能力（Power）实现
//  权威：`奥卡卡包集\卡牌包3\卡牌包3.txt`
//
//  本文件实现的 buff / debuff：
//    【封印】OrcaSealPower        学海为锋
//    【解封】OrcaUnsealPower      解
//    【恐惧】OrcaFearPower        解（附加到敌人）
//    【再撰】OrcaRewritePower     再撰典籍
//    烬典落字 OrcaEmberInscribePower
//    再寂再生 OrcaStillRebirthPower
//    锻鳞血甲 OrcaBloodScaleArmorPower
//    苦痛染绯 OrcaPainCrimsonPower
//
//  ★ 战斗期静态账本的收尾统一走 OrcaPack3State.ResetAll()（调用方：银龙血统 AfterCombatEnd）。
// ═══════════════════════════════════════════════════════════════════════

/// <summary>
///     ★★ **卡包3 的战斗期静态账本**（一次性收尾入口）。
///
///     <para>为什么需要它：本批有三样东西是"挂在模型上、但必须随战斗结束而失效"的 ——
///     <list type="bullet">
///       <item>【印记】给卡牌挂的 <c>CardKeyword.Unplayable</c>（卡牌模型跨战斗存活 ⇒ 不清就永久锁牌）；</item>
///       <item>【再撰】给全卡组挂的 <c>CardKeyword.Exhaust</c>（同理，权威要求"本场战斗先临时变化"）；</item>
///       <item>【解封】记住的「消耗卡牌数」（恐惧层数）。</item>
///     </list>
///     三样都以静态形式存在（Power 会被战斗收尾清掉，不是可靠的收尾点），
///     所以统一在这里收口，调用方只有一处：<see cref="OrcaBloodline" /> 的 <c>AfterCombatEnd</c>。</para>
/// </summary>
internal static class OrcaPack3State
{
    /// <summary>【再撰】给哪些牌挂过 <c>Exhaust</c>（战斗结束要摘掉）。</summary>
    private static readonly List<CardModel> ExhaustGranted = new();

    /// <summary>记一笔"这张牌的消耗词条是本场临时挂的"。</summary>
    internal static void RegisterExhaustGrant(CardModel card)
    {
        if (card != null && !ExhaustGranted.Contains(card)) ExhaustGranted.Add(card);
    }

    /// <summary>本场挂过消耗词条的牌数量（日志用）。</summary>
    internal static int ExhaustGrantCount => ExhaustGranted.Count;

    /// <summary>
    ///     一次性收尾：摘印记、摘临时消耗词条、清【解封】账本。
    ///     ⚠️ 任何提前 return 都不允许 —— 漏一样就是"牌组被永久锁死"。
    /// </summary>
    internal static void ResetAll(string why)
    {
        try
        {
            OrcaCardMark.ClearAll(why);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 卡包3 收尾·清印记失败：{ex.Message}");
        }

        try
        {
            foreach (var card in ExhaustGranted.ToList())
            {
                try
                {
                    CardCmd.RemoveKeyword(card, new[] { CardKeyword.Exhaust });
                }
                catch (Exception ex)
                {
                    OrcaLog.Warn($"[Orca] 卡包3 收尾·摘 {card.Id.Entry} 的临时消耗失败：{ex.Message}");
                }
            }

            if (ExhaustGranted.Count > 0)
            {
                OrcaLog.Info($"[Orca] 再撰：{why} ⇒ 已摘掉 {ExhaustGranted.Count} 张牌的临时【消耗】", 2);
            }

            ExhaustGranted.Clear();
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 卡包3 收尾·清临时消耗失败：{ex.Message}");
        }

        OrcaUnsealPower.ResetFearStacks(why);
    }
}

/// <summary>
///     ★ **【封印】**（学海为锋给玩家的 debuff，权威 L12-13）：
///     <i>"buff 存在期间打出剑类型卡牌造成伤害时减少 50%，并获得一层【封印】"</i>。
///
///     <para>★ <b>「剑类型卡牌」的判据</b>：用卡牌自己的体系标签
///     （<see cref="OrcaCardMark.IsSwordFamily" /> = <c>OrcaCard.OrbForm == Sword</c>），
///     而不是逐张 <c>OfType</c> —— 这样往剑体系里加牌时判定自动跟着走。
///     ⇒ 当前命中：嗜血龙剑 / 嗜血魔剑 / 渴血猩剑 / 再寂再生 / 侵砺龙锋。</para>
///
///     <para>★ 层数是 <c>Counter</c>（可叠、可显示）。权威只写了"减少 50%"这一档，
///     没有写"每层叠加" ⇒ <b>减伤恒为 50%，层数只用来给【解】换算解封层数</b>（不自行发明倍率）。</para>
/// </summary>
public sealed class OrcaSealPower : PowerModel
{
    /// <summary>剑系卡牌造成伤害的削减比例（权威 L13：50%）。</summary>
    private const decimal SwordDamageFactor = 0.5m;

    /// <summary>每次打出剑系卡牌追加的层数（权威 L13：一层）。</summary>
    private const int StacksPerSwordPlay = 1;

    public override PowerType Type => PowerType.Debuff;

    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<DynamicVar> CanonicalVars =>
        new[] { new DynamicVar("SwordDamageFactor", SwordDamageFactor * 100m) };

    /// <summary>打出剑系卡牌造成的伤害 ×0.5。</summary>
    public override decimal ModifyDamageMultiplicative(
        Creature? target, decimal amount, ValueProp props,
        Creature? dealer, CardModel? cardSource, CardPlay? cardPlay)
    {
        try
        {
            if (dealer != Owner) return 1m;                       // 只削"自己打出去"的伤害
            if (!OrcaCardMark.IsSwordFamily(cardSource)) return 1m;

            return SwordDamageFactor;
        }
        catch
        {
            return 1m;                                            // 任何异常都放行，绝不吃掉玩家的伤害
        }
    }

    /// <summary>每次打出剑系卡牌 ⇒ 自己 +1 层（权威 L13）。</summary>
    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        try
        {
            if (Owner?.Player == null) return;
            if (cardPlay?.Card is not { } card) return;
            if (card.Owner != Owner.Player) return;               // 只认自己的牌
            if (!OrcaCardMark.IsSwordFamily(card)) return;

            await PowerCmd.Apply<OrcaSealPower>(
                choiceContext, Owner, StacksPerSwordPlay, Owner, null, true);

            OrcaLog.Info($"[Orca] 封印：打出剑系 {card.Id.Entry} ⇒ 【封印】+{StacksPerSwordPlay} 层"
                       + $"（现 {Amount + StacksPerSwordPlay} 层）", 2);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 封印·加层失败：{ex.Message}");
        }
    }
}

/// <summary>
///     ★ **【解封】**（「解」给玩家的 buff，权威 L18-19）：
///     <i>"龙剑本体任意方式打出时，消耗一层额外触发一次狂躁打出效果，
///     并为敌人附加【消耗卡牌数】层【恐惧】"</i>。
///
///     <para><b>层数从哪来</b>：权威写的是「获得【封印】层【解封】buff」
///     ⇒ 打【解】时把当前【封印】的层数**整体搬过来**当解封层数（搬完封印消失）。</para>
///
///     <para><b>「消耗卡牌数」怎么记</b>：那是打【解】那一瞬间被消耗掉的印记牌数量，
///     之后的每次触发都用它 ⇒ 存在本类的静态账本 <see cref="FearStacks" /> 里
///     （Power 实例不适合放——自定义字段还得重写 <c>DeepCloneFields</c>，
///     而这份数值本来就是"这一场战斗的常量"，静态更直白）。收尾见
///     <see cref="ResetFearStacks" />。</para>
///
///     <para><b>「额外触发一次狂躁打出效果」</b>：狂躁的判定是
///     <c>OrcaFrenzyCard.IsFrenzyPlay</c> = <c>play.IsAutoPlay &amp;&amp; 不是魔典给的</c>
///     ⇒ 这里用 <c>CardCmd.AutoPlay</c> 再打一次龙剑，它自己就会走狂躁分支
///     （魔剑的狂躁 = 对所有敌人造成伤害附加），**不需要**在这里复刻任何伤害逻辑。</para>
/// </summary>
public sealed class OrcaUnsealPower : PowerModel
{
    /// <summary>【解】那次消耗掉的印记牌数量 ⇒ 每次触发附加的【恐惧】层数。</summary>
    private static int _fearStacks;

    /// <summary>一次触发消耗的解封层数（权威：消耗一层）。</summary>
    private const int StacksPerTrigger = 1;

    /// <summary>当前记录的【恐惧】层数。</summary>
    internal static int FearStacks => _fearStacks;

    /// <summary>【解】打出时写入"消耗卡牌数"。</summary>
    internal static void SetFearStacks(int stacks) => _fearStacks = Math.Max(0, stacks);

    /// <summary>战斗结束清账（由 <see cref="OrcaPack3State.ResetAll" /> 调用）。</summary>
    internal static void ResetFearStacks(string why)
    {
        if (_fearStacks == 0) return;

        OrcaLog.Info($"[Orca] 解封：{why} ⇒ 清掉记录的【恐惧】层数 {_fearStacks}", 2);
        _fearStacks = 0;
    }

    public override PowerType Type => PowerType.Buff;

    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<DynamicVar> CanonicalVars =>
        new[] { new DynamicVar("FearStacks", (decimal)_fearStacks) };

    /// <summary>龙剑本体被打出（任何方式）⇒ 消耗一层、额外狂躁一次、给敌人上恐惧。</summary>
    public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        try
        {
            if (Owner?.Player == null) return;
            if (cardPlay?.Card is not OrcaBloodSword sword) return;
            if (sword.Owner != Owner.Player) return;
            if (Amount < StacksPerTrigger) return;                // 没层数了

            await PowerCmd.Decrement(this);

            OrcaLog.Info($"[Orca] 解封：龙剑本体被打出 ⇒ 消耗一层（剩 {Math.Max(0, Amount - StacksPerTrigger)}），"
                       + "额外触发一次狂躁打出", 2);

            // ② 额外一次"狂躁打出"（AutoPlay ⇒ IsFrenzyPlay 为真，走狂躁分支）
            await CardCmd.AutoPlay(choiceContext, sword, null);

            // ③ 给所有存活敌人附加【消耗卡牌数】层恐惧
            if (_fearStacks <= 0) return;

            var combat = Owner.CombatState;
            if (combat == null) return;

            int hit = 0;
            foreach (var enemy in combat.Enemies.Where(e => !e.IsDead).ToList())
            {
                await PowerCmd.Apply<OrcaFearPower>(
                    choiceContext, enemy, _fearStacks, Owner, null, false);
                hit++;
            }

            OrcaLog.Info($"[Orca] 解封：给 {hit} 个敌人各 {_fearStacks} 层【恐惧】", 2);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 解封·触发失败：{ex.Message}");
        }
    }
}

/// <summary>
///     ★ **【恐惧】**（附加到敌人身上的 debuff，权威 L20-21）：
///     <i>"敌人攻击会将 50% 伤害转变为格挡，只造成 50% 的伤害，无法给自己上 buff（除负面）"</i>。
///
///     <para>三个效果各自一个挂点：
///     <list type="number">
///       <item><b>只造成 50% 伤害</b> ⇒ <c>ModifyDamageMultiplicative</c>（这个敌人当 dealer 时 ×0.5）。
///         ⚠️ 只削它对**别人**造成的伤害（<c>target != Owner</c>），不削它自伤/被反伤；</item>
///       <item><b>50% 转变为格挡</b> ⇒ <c>AfterDamageReceived</c> 里给被打的一方补等额格挡。
///         口径说明：减半后实际结算的就是原伤害的 50%，所以补的格挡 = <c>result.TotalDamage</c>
///         （= 减半后那 50%），合计仍等于"原伤害的一半变成格挡"；</item>
///       <item><b>无法给自己上 buff</b> ⇒ <c>ModifyPowerAmountGivenAdditive</c> 返回 0
///         （只拦 <c>PowerType.Buff</c>，负面照旧生效 —— 权威括号里写明"除负面"）。</item>
///     </list></para>
/// </summary>
public sealed class OrcaFearPower : PowerModel
{
    /// <summary>伤害削减比例（权威 L20：50%）。</summary>
    private const decimal AttackFactor = 0.5m;

    /// <summary>转成格挡的比例（权威 L20：50%）。</summary>
    private const decimal BlockShareFactor = 0.5m;

    public override PowerType Type => PowerType.Debuff;

    public override PowerStackType StackType => PowerStackType.Counter;

    protected override IEnumerable<DynamicVar> CanonicalVars =>
        new[] { new DynamicVar("AttackFactor", AttackFactor * 100m) };

    /// <summary>① 这个敌人打出去的所有伤害 ×0.5。</summary>
    public override decimal ModifyDamageMultiplicative(
        Creature? target, decimal amount, ValueProp props,
        Creature? dealer, CardModel? cardSource, CardPlay? cardPlay)
    {
        try
        {
            if (dealer != Owner) return 1m;      // 只削"这个敌人"造成的伤害
            if (target == Owner) return 1m;      // 它打自己（自伤 / 反伤）不动

            return AttackFactor;
        }
        catch
        {
            return 1m;
        }
    }

    /// <summary>② 挨打的一方按"原伤害的另一半"获得格挡。</summary>
    public override async Task AfterDamageReceived(
        PlayerChoiceContext choiceContext, Creature target,
        DamageResult result, ValueProp props, Creature? dealer, CardModel? cardSource)
    {
        try
        {
            if (dealer != Owner || target == Owner) return;
            if (result == null) return;

            // 完全被格挡 ⇒ 没有"伤害"可转
            if (result.BlockedDamage + result.UnblockedDamage <= 0) return;

            // 减半后结算的那 50% 就是"原伤害的一半" ⇒ 补等额格挡 = 原伤害的 50% 变成格挡
            decimal block = result.TotalDamage > 0
                ? result.TotalDamage
                : Math.Floor((result.BlockedDamage + result.UnblockedDamage) * BlockShareFactor);

            if (block <= 0) return;

            await CreatureCmd.GainBlock(target, block, (ValueProp)8, null, true);

            OrcaLog.Info($"[Orca] 恐惧：{Owner?.Name} 的攻击 ⇒ {target.Name} 获得 {block} 点格挡"
                       + $"（{BlockShareFactor * 100m}% 伤害转为格挡）", 2);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 恐惧·转格挡失败：{ex.Message}");
        }
    }

    /// <summary>③ 这个敌人**不能给自己上正面 buff**（负面照旧）。</summary>
    public override decimal ModifyPowerAmountGivenAdditive(
        PowerModel power, Creature? giver, decimal amount, Creature? target, CardModel? cardSource)
    {
        try
        {
            if (power == null) return amount;
            if (giver != Owner || target != Owner) return amount;      // 只拦"给自己"
            if (power.Type != PowerType.Buff) return amount;            // 负面放行

            OrcaLog.Info($"[Orca] 恐惧：{Owner?.Name} 试图给自己上 {power.Id.Entry} ⇒ 被拦下", 2);
            return 0m;
        }
        catch
        {
            return amount;
        }
    }
}

/// <summary>
///     ★ **【再撰】**（「再撰典籍」给玩家的 buff，权威 L27-30）：
///     <list type="bullet">
///       <item>所有卡牌获得【消耗】词条；</item>
///       <item>被消耗后**永久**变化为任意一张随机品质/类型的卡牌；</item>
///       <item>所有**大于 1 费**的魔典卡牌费用 −1。</item>
///     </list>
///
///     <para>★ 三条各自的挂点：
///     <list type="number">
///       <item>① 挂词条 = 施加时遍历 <c>PlayerCombatState.AllCards</c>，逐张
///         <c>CardCmd.ApplyKeyword(Exhaust)</c>，并登记进
///         <see cref="OrcaPack3State.RegisterExhaustGrant" />（战斗结束要摘，权威：
///         <i>"本场战斗先临时变化"</i>）；</item>
///       <item>② 变化 = <c>AfterCardExhausted</c> 里 <c>CardCmd.Transform</c> 换成随机牌。
///         ★ 这里换的是**消耗堆里那张牌本身** —— 战斗结束后消耗堆的牌会回牌组，
///         于是"变化"就自然变成了永久的（不需要另写落盘逻辑）；</item>
///       <item>③ 降费 = <c>TryModifyEnergyCostInCombat</c>（战斗中改费的原生钩子）。</item>
///     </list></para>
///
///     <para>⚠️ <b>防重入</b>：本牌自己被消耗时也会走 ②⇒ 再变化出新牌 ⇒ 新牌若也带消耗会继续链式。
///     用 <c>_transforming</c> 闸门挡住自己这一趟，且只对**带消耗词条的牌**动作。</para>
/// </summary>
public sealed class OrcaRewritePower : PowerModel
{
    /// <summary>降费下限（费用不能降到负数）。</summary>
    private const int MinCost = 0;

    /// <summary>触发转换时防止自递归的闸门。</summary>
    private bool _transforming;

    public override PowerType Type => PowerType.Buff;

    /// <summary>
    ///     ★ <c>Counter</c> 而不是 <c>Single</c>：层数被当成**敲后开关**用
    ///     （1 = 未敲 / 2 = 敲后 ⇒ 变化出来的牌与被消耗的牌同品质，权威"敲后变化同种品质卡牌"）。
    /// </summary>
    public override PowerStackType StackType => PowerStackType.Counter;

    /// <summary>层数 ≥ 本值 = 敲后形态（变化出的牌与被消耗的牌同品质）。</summary>
    private const int SameRarityThreshold = 2;

    private bool SameRarity => Amount >= SameRarityThreshold;

    /// <summary>① 施加时：全卡组挂【消耗】。（本体无 await ⇒ 直接返回已完成 Task）</summary>
    public override Task AfterApplied(Creature? applier, CardModel? cardSource)
    {
        try
        {
            var player = Owner?.Player;
            var all = player?.PlayerCombatState?.AllCards;
            if (all == null)
            {
                OrcaLog.Warn("[Orca] 再撰：取不到本场卡组 ⇒ 没有牌获得【消耗】");
                return Task.CompletedTask;
            }

            int n = 0;
            foreach (var card in all.ToList())
            {
                if (card == null) continue;
                if (card.Keywords.Contains(CardKeyword.Exhaust)) continue;   // 本来就消耗的不重复挂

                CardCmd.ApplyKeyword(card, new[] { CardKeyword.Exhaust });
                OrcaPack3State.RegisterExhaustGrant(card);
                n++;
            }

            OrcaLog.Info($"[Orca] 再撰：{n} 张牌获得【消耗】词条（本场临时，战斗结束摘掉）", 2);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 再撰·挂消耗词条失败：{ex.Message}");
        }

        return Task.CompletedTask;
    }

    /// <summary>② 被消耗 ⇒ 永久变化为随机一张牌。</summary>
    public override async Task AfterCardExhausted(
        PlayerChoiceContext choiceContext, CardModel card, bool causedByEthereal)
    {
        if (_transforming) return;

        try
        {
            var player = Owner?.Player;
            if (player == null || card == null) return;
            if (card.Owner != player) return;      // 只认自己的牌

            // 从"玩家能拿到的牌"里随机一张（品质/类型都不限 —— 权威："任意一张随机品质类型卡牌"）
            var candidates = ModelDb.AllCards
                .Where(c => c != null)
                .Where(c => c.Rarity is (CardRarity)2 or (CardRarity)3 or (CardRarity)4)
                .Where(c => c.Type is (CardType)1 or (CardType)2 or (CardType)3)
                .ToList();

            // ★ 敲后（权威 L24："敲后变化同种品质卡牌"）：只从**与被消耗牌同品质**的候选里抽；
            //   池子里没有同品质的就退回全品质（宁可弱一点，也不"什么都不给"）。
            if (SameRarity)
            {
                var same = candidates.Where(c => c.Rarity == card.Rarity).ToList();
                if (same.Count > 0) candidates = same;
            }

            if (candidates.Count == 0)
            {
                OrcaLog.Warn("[Orca] 再撰：找不到可变化的候选卡 ⇒ 本次不变化");
                return;
            }

            var template = Rng.Chaotic.NextItem(candidates);
            if (template == null)
            {
                OrcaLog.Warn("[Orca] 再撰：随机抽取取到 null ⇒ 本次不变化");
                return;
            }

            var replacement = template.ToMutable();

            _transforming = true;
            try
            {
                await CardCmd.Transform(card, replacement, CardPreviewStyle.None);
                OrcaLog.Info($"[Orca] 再撰：{card.Id.Entry} 被消耗 ⇒ 永久变化为 {replacement.Id.Entry}", 2);
            }
            finally
            {
                _transforming = false;
            }
        }
        catch (Exception ex)
        {
            _transforming = false;
            OrcaLog.Warn($"[Orca] 再撰·变化失败（这张牌保持原样）：{ex.Message}");
        }
    }

    /// <summary>③ 大于 1 费的魔典卡费用 −1。</summary>
    /// <remarks>
    ///     ⚠️ 第三个参数是 <c>out</c> 而不是 <c>ref</c> —— 反射读当前 <c>sts2.dll</c> 实据：
    ///     <c>TryModifyEnergyCostInCombat(CardModel card, Decimal originalCost, Decimal&amp; modifiedCost [out])</c>。
    ///     写成 <c>ref</c> 会得到 CS0115「没有找到适合的方法来重写」。
    /// </remarks>
    public override bool TryModifyEnergyCostInCombat(
        CardModel card, decimal originalCost, out decimal modifiedCost)
    {
        modifiedCost = originalCost;

        try
        {
            if (card == null) return false;
            if (Owner?.Player == null || card.Owner != Owner.Player) return false;
            if (!OrcaCardMark.IsCodex(card)) return false;
            if (originalCost <= 1m) return false;

            modifiedCost = Math.Max(MinCost, originalCost - 1m);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
///     ★ **烬典落字**（「烬典落字」给玩家的 buff，权威 L55-56）：
///     <i>"魔典卡牌被消耗时，往手牌中加入 1 张随机品质魔典类型卡牌"</i>；
///     敲后 <i>"加入品质为消耗卡牌同种品质"</i>。
///
///     <para>★ 敲后口径怎么表达：权威只说"加入品质为消耗卡牌同种品质"，没给新名字 ⇒
///     用**同一个 Power 的层数**当开关（1 = 未敲、2 = 敲后），并在卡面/说明里写清楚。
///     这样不需要第二个 Power（否则 buff 栏会并排两条，玩家分不清）。</para>
/// </summary>
public sealed class OrcaEmberInscribePower : PowerModel
{
    /// <summary>层数 ≥ 本值 = 敲后形态（加入的牌品质跟被消耗的牌一致）。</summary>
    private const int SameRarityThreshold = 2;

    public override PowerType Type => PowerType.Buff;

    public override PowerStackType StackType => PowerStackType.Counter;

    private bool SameRarity => Amount >= SameRarityThreshold;

    public override async Task AfterCardExhausted(
        PlayerChoiceContext choiceContext, CardModel card, bool causedByEthereal)
    {
        try
        {
            var player = Owner?.Player;
            if (player == null || card == null) return;
            if (card.Owner != player) return;
            if (!OrcaCardMark.IsCodex(card)) return;      // 只认魔典牌

            var template = PickCodexCard(card.Rarity);
            if (template == null)
            {
                OrcaLog.Warn("[Orca] 烬典落字：找不到可加入的魔典牌 ⇒ 本次不加入");
                return;
            }

            var instance = template.ToMutable();
            await CardPileCmd.AddGeneratedCardToCombat(
                instance, PileType.Hand, player, CardPilePosition.Bottom);

            OrcaLog.Info($"[Orca] 烬典落字：魔典 {card.Id.Entry} 被消耗 ⇒ 手牌加入 "
                       + $"{instance.Id.Entry}（品质 {template.Rarity}{(SameRarity ? "，敲后：与被消耗牌同品质" : "")}）", 2);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 烬典落字·加入卡牌失败：{ex.Message}");
        }
    }

    /// <summary>
    ///     抽一张【魔典】体系的牌。未敲：品质不限；敲后：与被消耗的牌同品质。
    ///     ⚠️ 池子里没有同品质的就退回不限品质（宁可弱一点，也不"什么都不给"）。
    /// </summary>
    private CardModel? PickCodexCard(CardRarity rarity)
    {
        var pool = ModelDb.CardPool<OrcaCardPool>()?.AllCards?
            .Where(c => c != null && OrcaCardMark.IsCodex(c))
            .ToList();

        if (pool == null || pool.Count == 0) return null;

        if (SameRarity)
        {
            var same = pool.Where(c => c.Rarity == rarity).ToList();
            if (same.Count > 0) return Rng.Chaotic.NextItem(same);
        }

        return Rng.Chaotic.NextItem(pool);
    }
}

/// <summary>
///     ★ **再寂再生**（权威 L35-36）：
///     <i>"失去所有格挡且本回合无法获得格挡，将龙剑本体储存的伤害化作临时生命值进行抵挡，
///     新回合开始后将剩余临时生命值重新转化为龙剑的储存伤害"</i>。
///
///     <para><b>为什么做成 Power 而不是直接给格挡</b>：权威同时要求
///     "失去所有格挡 + 本回合无法获得格挡" ⇒ 格挡这条路被本卡自己堵死了，
///     所以那笔"临时生命值"只能是一个**独立吸收池**。做法：
///     <list type="bullet">
///       <item>吸收 = <c>ModifyDamageCap</c> 把受到的伤害**封顶**在剩余池量（超出的被吃掉）；</item>
///       <item>消耗 = <c>AfterDamageReceived</c> 按实际伤害扣池；池空即摘掉自己；</item>
///       <item>返还 = 新回合开始（<c>AfterPlayerTurnStart</c>）把剩余量加回龙剑附加，然后摘掉自己；</item>
///       <item>禁格挡 = <c>ModifyBlockMultiplicative</c> 本回合返回 0。</item>
///     </list></para>
/// </summary>
public sealed class OrcaStillRebirthPower : PowerModel
{
    /// <summary>
    ///     ★ 每次抵挡伤害后**回补**的百分比（权威 L36："期间每次伤害会根据造成 25%（向下）点伤害
    ///     额外获得对应点临时生命值"）。
    ///
    ///     <para>口径：抵挡了 <c>D</c> 点 ⇒ 额外获得 <c>floor(D × 25%)</c> 点临时生命，
    ///     ⇒ 池子净减少 <c>D − floor(D × 25%)</c>。这条让池子在挨打时"漏得慢一点"，
    ///     与权威"额外获得对应点临时生命值"同向。</para>
    /// </summary>
    private const decimal RefundPercent = 25m;

    /// <summary>本回合禁止获得格挡（下个我方回合开始时解除）。</summary>
    private bool _blockLocked = true;

    public override PowerType Type => PowerType.Buff;

    public override PowerStackType StackType => PowerStackType.Counter;

    /// <summary>本回合封住一切格挡获取。</summary>
    public override decimal ModifyBlockMultiplicative(
        Creature? target, decimal block, ValueProp props, CardModel? cardSource, CardPlay? cardPlay)
    {
        try
        {
            if (!_blockLocked) return 1m;
            if (target != Owner) return 1m;

            return 0m;      // 归零 = 本回合拿不到格挡
        }
        catch
        {
            return 1m;
        }
    }

    /// <summary>吸收：把这次伤害封顶在剩余池量上。</summary>
    public override decimal ModifyDamageCap(
        Creature? target, ValueProp props, Creature? dealer, CardModel? cardSource, CardPlay? cardPlay)
    {
        try
        {
            if (target != Owner) return decimal.MaxValue;   // 不适用 ⇒ 原版口径（无上限）
            if (Amount <= 0) return decimal.MaxValue;

            // ★ 留一条诊断：这条日志出现 ⇒ 封顶钩子确实被走到过（用户实机"挡不住"时能一眼分辨
            //   是"钩子没走到"还是"池子是空的"）。
            OrcaLog.Info($"[Orca] 再寂再生：本次伤害被封顶到 {Amount} 点（池内剩余）", 2);
            return Amount;
        }
        catch
        {
            return decimal.MaxValue;
        }
    }

    /// <summary>按实际吃到的伤害扣池；池空即摘掉自己。</summary>
    public override async Task AfterDamageReceived(
        PlayerChoiceContext choiceContext, Creature target,
        DamageResult result, ValueProp props, Creature? dealer, CardModel? cardSource)
    {
        try
        {
            if (target != Owner || result == null) return;

            int eaten = result.BlockedDamage + result.UnblockedDamage;
            if (eaten <= 0) return;

            // ★ 回补：这一趟吃掉的伤害里有 25%（向下）重新长回临时生命
            int refund = (int)Math.Floor(eaten * RefundPercent / 100m);
            int delta = -(eaten - refund);
            int left = Math.Max(0, Amount + delta);

            await PowerCmd.ModifyAmount(choiceContext, this, delta, Owner, null, false);

            OrcaLog.Info($"[Orca] 再寂再生：临时生命抵挡 {eaten} 点（回补 {refund}）"
                       + $" ⇒ 剩余 {left}", 2);

            if (left <= 0) await PowerCmd.Remove(this);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 再寂再生·扣池失败：{ex.Message}");
        }
    }

    /// <summary>新回合开始：剩余量还回龙剑附加，解除禁格挡，摘掉自己。</summary>
    public override async Task AfterPlayerTurnStart(
        PlayerChoiceContext choiceContext, Player player)
    {
        try
        {
            if (player != Owner?.Player) return;

            _blockLocked = false;      // 本回合的禁格挡到此为止

            int left = Amount;
            if (left > 0)
            {
                // ★ 还回**当前携带的那把剑**（龙剑 / 魔剑）—— 取的时候两把都取，还的时候同理，
                //   否则"带魔剑存档"会出现"取走了却还不回去"的单向亏空。
                const OrcaSwordBonus.OrcaSwordPick pick = OrcaSwordBonus.OrcaSwordPick.Both;
                var hits = OrcaSwordBonus.Add(player, left, pick);
                OrcaLog.Info($"[Orca] 再寂再生：新回合 ⇒ 剩余 {left} 点临时生命重新转化为"
                           + $"剑的伤害附加（{OrcaSwordBonus.Describe(hits, pick)}）", 2);
            }

            await PowerCmd.Remove(this);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 再寂再生·回合收尾失败：{ex.Message}");
        }
    }
}

/// <summary>
///     ★ **锻鳞血甲**（权威 L43-44）：
///     <i>"消耗 25%（向上）当前生命，在本回合内，每当你失去生命（包括自残）时，
///     触发【银龙血统】的回血"</i>；敲后 20%。
///
///     <para><b>"触发银龙血统的回血"指的是哪一条</b>：银龙血统的回合回血是
///     <c>ceil(最大生命 × 2%)</c>（<see cref="OrcaBloodline.HealRatio" />，单一来源）。
///     本 Power 每次掉血就按这个口径回一次 —— <b>不带"未被攻击则翻倍"那一档</b>
///     （那是回合结算的规则，不是"回血"本身）。</para>
///
///     <para>⚠️ <b>必须防重入</b>：回血会让当前生命变化 ⇒ 再次触发 <c>AfterCurrentHpChanged</c>。
///     用 <c>_healing</c> 闸门挡住自己这一趟。</para>
/// </summary>
public sealed class OrcaBloodScaleArmorPower : PowerModel
{
    private bool _healing;

    public override PowerType Type => PowerType.Buff;

    public override PowerStackType StackType => PowerStackType.Single;

    /// <summary>每次失去生命 ⇒ 触发一次银龙血统的回血。</summary>
    public override async Task AfterCurrentHpChanged(Creature creature, decimal delta)
    {
        if (_healing) return;                  // 自己回血引发的变化，忽略
        if (creature != Owner) return;
        if (delta >= 0) return;                // 只认"失去生命"（含自残，权威明写）

        try
        {
            var me = Owner;
            if (me == null || me.IsDead) return;

            decimal heal = Math.Ceiling(me.MaxHp * OrcaBloodline.HealRatio);
            if (heal <= 0) return;
            if (me.CurrentHp >= me.MaxHp) return;   // 满血就没有可回的

            _healing = true;
            try
            {
                await CreatureCmd.Heal(me, heal, true);
                OrcaLog.Info($"[Orca] 锻鳞血甲：失去 {-delta} 点生命 ⇒ 触发银龙血统回血 {heal} 点", 2);
            }
            finally
            {
                _healing = false;
            }
        }
        catch (Exception ex)
        {
            _healing = false;
            OrcaLog.Warn($"[Orca] 锻鳞血甲·回血失败：{ex.Message}");
        }
    }

    /// <summary>本回合结束（我方回合结束时）⇒ 摘掉自己。</summary>
    public override async Task AfterSideTurnEnd(
        PlayerChoiceContext choiceContext, CombatSide side, IEnumerable<Creature> participants)
    {
        try
        {
            if (side != CombatSide.Player) return;
            if (Owner?.Player == null) return;
            if (!participants.Contains(Owner)) return;

            OrcaLog.Info("[Orca] 锻鳞血甲：本回合结束 ⇒ 效果解除", 2);
            await PowerCmd.Remove(this);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 锻鳞血甲·收尾失败：{ex.Message}");
        }
    }
}

/// <summary>
///     ★ **苦痛染绯**（权威 L33）：
///     <i>"本回合提升 20%（向上）临时生命上限，获得 1 层易伤，
///     新回合到来后减少 20% 临时生命上限"</i>；敲后 25%。
///
///     <para><b>为什么记在 <see cref="OrcaTempHp" /> 而不是直接改上限就走</b>：
///     银龙血统每回合开始会把上限重挂成 <c>基准 + 临时池</c>（见 <see cref="OrcaBloodline" />）
///     ⇒ 只改上限、不改账本的话，下回合会被遗物按账本覆盖回去，看似"自动还原"，
///     但账本与实际脱钩，之后任何一次结算都会错。
///     ⇒ 正确做法：加进账本 + 现在就抬上限；下一回合开始把**同一笔**从账本里扣掉。</para>
///
///     <para>本 Power 只负责"下一回合扣回那一笔"，层数 = 要扣的量。</para>
/// </summary>
public sealed class OrcaPainCrimsonPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;

    /// <summary>
    ///     ★★ **必须是 <c>Counter</c>**：本 Power 的 <c>Amount</c> 就是"下回合要扣回多少临时上限"，
    ///     而 <c>Single</c> 的语义是"不叠层、层数恒为 1" ⇒ 用 Single 只会扣回 1 点。
    /// </summary>
    public override PowerStackType StackType => PowerStackType.Counter;

    /// <summary>我方回合一开始（Early ⇒ 早于银龙血统的重挂）就把这笔临时上限扣回去。</summary>
    public override async Task AfterPlayerTurnStartEarly(
        PlayerChoiceContext choiceContext, Player player)
    {
        try
        {
            if (player != Owner?.Player) return;

            int take = Amount;
            if (take > 0)
            {
                decimal used = OrcaTempHp.Consume(take);
                OrcaLog.Info($"[Orca] 苦痛染绯：新回合 ⇒ 临时生命上限 −{used}（账本余 {OrcaTempHp.Current}）", 2);
            }

            await PowerCmd.Remove(this);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 苦痛染绯·收尾失败：{ex.Message}");
        }
    }
}
