using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.ValueProps;

namespace OrcaCharacter;

// ═══════════════════════════════════════════════════════════════════════
//  卡牌扩充第三版 · 第二批（权威：`奥卡卡包集\卡牌包3\卡牌包3.txt`）
//
//  第一批（渴血猩剑）在 `Cards-Pack3.cs`；本文件是其余 13 张。
//  ★ 枚举值（`_api` dump 实据）：
//      CardType   : Attack=1 Skill=2 Power=3
//      CardRarity : Basic=1 Common=2 Uncommon=3 Rare=4 Ancient=5
//      TargetType : Self=1 AnyEnemy=2 AllEnemies=3
//  ★ 「体系」= <see cref="OrcaCard.OrbForm" />（Sword / Codex / Dragon / None=无色）。
// ═══════════════════════════════════════════════════════════════════════

/// <summary>
///     ★ **馈我**（1 费 · **剑** · 技能 · 蓝卡 Uncommon · 任一敌人；权威 L6-8）。
///
///     <para>权威：<i>"失去 20%（向下）当前生命，转移给一名敌人，使其恢复对应生命值，
///     并为其附加 2 层易伤，自身获得一层吸血"</i>；敲后 <i>15%</i>。</para>
///
///     <para>★ 敲后方向：20% → **15%**（付得更少 = 加强），不是"失去更多"。</para>
/// </summary>
public sealed class OrcaFeedMe : OrcaCard
{
    /// <summary>未敲：失去当前生命的百分比。</summary>
    private const int BasePercent = 20;

    /// <summary>敲后：失去当前生命的百分比（更少 ⇒ 更强）。</summary>
    private const int UpgradedPercent = 15;

    /// <summary>给敌人附加的易伤层数（权威：2 层）。</summary>
    private const int VulnerableStacks = 2;

    /// <summary>自身获得的【吸血】层数（权威：一层）。</summary>
    private const int LifestealStacks = 1;

    private int Percent => IsUpgraded ? UpgradedPercent : BasePercent;

    public override OrcaOrbForm OrbForm => OrcaOrbForm.Sword;

    public OrcaFeedMe() : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.AnyEnemy) { }

    protected override void AddExtraArgsToDescription(LocString description)
    {
        description.Add(new DynamicVar("Percent", (decimal)Percent));
        description.Add(new DynamicVar("HpLoss", (decimal)CurrentLoss));
        description.Add(new DynamicVar("Vulnerable", (decimal)VulnerableStacks));
    }

    /// <summary>本次会失去多少生命（卡面与结算同源）。</summary>
    private int CurrentLoss
    {
        get
        {
            try
            {
                var me = Owner?.Creature;
                if (me == null) return 0;
                return (int)Math.Floor(me.CurrentHp * Percent / 100.0);
            }
            catch
            {
                return 0;
            }
        }
    }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var me = Owner?.Creature;
        var target = play.Target;
        if (me == null || target == null)
        {
            Log.Warn("[Orca] 馈我：拿不到自己或目标 ⇒ 本次不结算", 2);
            return;
        }

        int loss = CurrentLoss;
        if (loss > 0)
        {
            await CreatureCmd.SetCurrentHp(me, Math.Max(0, me.CurrentHp - loss));
        }

        // 转移：把这条命给敌人（权威：使其恢复对应生命值）
        if (loss > 0 && !target.IsDead)
        {
            await CreatureCmd.Heal(target, loss, true);
        }

        await PowerCmd.Apply<VulnerablePower>(ctx, target, VulnerableStacks, me, this, false);
        await PowerCmd.Apply<OrcaLifestealPower>(ctx, me, LifestealStacks, me, this, false);

        Log.Info($"[Orca] 馈我：失去 {loss} 点生命（当前生命 {Percent}%）⇒ {target.Name} 回 {loss} 点、"
               + $"获得 {VulnerableStacks} 层易伤；自身获得 {LifestealStacks} 层吸血", 2);
    }

    protected override void OnUpgrade() { /* 数值由 Percent 按 IsUpgraded 派生 */ }
}

/// <summary>
///     ★ **学海为锋**（1 费 → 敲后 **0 费** · **魔典** · 技能 · 金卡 Rare · 自己；权威 L10-13）。
///
///     <para>权威：<i>"将手牌中所有魔典牌与龙剑本体卡牌附加印记，带有印记的卡牌无法被打出……
///     并将这张牌变化为【解】进入弃牌堆，获得一层【封印】buff"</i>。</para>
///
///     <para>★ 三处实现要点：
///     <list type="number">
///       <item>印记 = <see cref="OrcaCardMark" />（挂 <c>CardKeyword.Unplayable</c>）；
///         **排除自身** —— 它正在被打出并即将变成【解】，给自己盖章只会让【解】背上不可打出；</item>
///       <item>"变化为【解】进入弃牌堆" ⇒ <c>TransformIntoAfterPlay</c>（原版为这条量身的钩子）；</item>
///       <item>【封印】层数 = 1。</item>
///     </list></para>
/// </summary>
public sealed class OrcaLearnAsBlade : OrcaCard
{
    /// <summary>施加的【封印】层数（权威：一层）。</summary>
    private const int SealStacks = 1;

    public override OrcaOrbForm OrbForm => OrcaOrbForm.Codex;

    public OrcaLearnAsBlade() : base(1, CardType.Skill, CardRarity.Rare, TargetType.Self) { }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var player = Owner;

        // ① 手牌里的魔典牌 + 龙剑本体 ⇒ 全部打上印记
        var hand = PileType.Hand.GetPile(player);
        var targets = hand?.Cards?
            .Where(c => c != null && c != this)
            .Where(OrcaCardMark.IsCodexOrBloodSword)
            .ToList() ?? new List<CardModel>();

        foreach (var card in targets) OrcaCardMark.Mark(card);

        // ② 自身 ⇒ 变成【解】（打出后进弃牌堆的那张就是【解】）
        try
        {
            TransformIntoAfterPlay = ModelDb.Card<OrcaUnseal>();
        }
        catch (Exception ex)
        {
            Log.Warn($"[Orca] 学海为锋：设置「变为【解】」失败（本张仍会正常进弃牌堆）：{ex.Message}", 2);
        }

        // ③ 获得【封印】
        await PowerCmd.Apply<OrcaSealPower>(ctx, Owner.Creature, SealStacks, Owner.Creature, this, false);

        Log.Info($"[Orca] 学海为锋：给 {targets.Count} 张手牌打上【印记】"
               + $"（{string.Join("、", targets.Select(c => c.Id.Entry))}），"
               + $"自身变为【解】，获得 {SealStacks} 层【封印】", 2);
    }

    /// <summary>敲后 1 费 → **0 费**。</summary>
    protected override void OnUpgrade() => EnergyCost.UpgradeBy(-1);
}

/// <summary>
///     ★ **解**（0 费 · **剑** · 技能 · 金卡 Rare · 自己；权威 L15-21）。
///
///     <para>权威：<i>"所有附加印记的卡牌全部消耗，获得【封印】层【解封】buff：
///     龙剑本体任意方式打出时，消耗一层额外触发一次狂躁打出效果，
///     并为敌人附加【消耗卡牌数】层【恐惧】"</i>；敲后<b>保留</b>。</para>
///
///     <para>★ 「【封印】层【解封】」的读法：把**当前【封印】的层数**整体搬过去当解封层数
///     （搬完封印消失）。这样 [学海为锋 盖章 → 反复打剑牌攒封印 → 解 转化] 才是一条完整的收益链；
///     否则"解封层数"没有来源。</para>
///
///     <para>★ 敲后 = <c>CardKeyword.Retain</c>（保留），用 <c>CardCmd.ApplyKeyword</c> 挂 ——
///     与 <c>OrcaDragonDignity</c> 那份注释里"敲后去关键词"是同一套机制的反向用法。</para>
///
///     <para>★★ <b>「解」不是独立牌（用户 2026-12-09 裁定）</b>：它只是【学海为锋】变化出来的形态 ——
///     **不入随机池 / 奖励 / 商店**（见 <c>Pools.cs</c> 排除名单），打出后**变回【学海为锋】**。
///     与 温故↔知新 完全同构（`TransformIntoAfterPlay` 互指）。</para>
/// </summary>
public sealed class OrcaUnseal : OrcaCard
{
    /// <summary>兜底：一次【解】至少给的解封层数（封印不在身上时，权威写的是 0 层 ⇒ 本卡会是空转）。</summary>
    private const int FallbackUnsealStacks = 1;

    public override OrcaOrbForm OrbForm => OrcaOrbForm.Sword;

    public OrcaUnseal() : base(0, CardType.Skill, CardRarity.Rare, TargetType.Self) { }

    protected override void AddExtraArgsToDescription(LocString description)
    {
        description.Add(new DynamicVar("SealStacks", (decimal)CurrentSealStacks));
        description.Add(new DynamicVar("MarkedCount", (decimal)OrcaCardMark.Count));
    }

    /// <summary>当前【封印】层数（卡面 <c>{SealStacks}</c> 与结算同源）。</summary>
    private int CurrentSealStacks
    {
        get
        {
            try
            {
                return (int)(Owner?.Creature?.GetPower<OrcaSealPower>()?.Amount ?? 0);
            }
            catch
            {
                return 0;
            }
        }
    }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var me = Owner?.Creature;
        if (me == null) return;

        // ① 所有带印记的牌 ⇒ 全部消耗（先把印记摘掉，避免"消耗后还挂着不可打出"）
        var marked = OrcaCardMark.Snapshot();
        int consumed = 0;
        foreach (var card in marked)
        {
            try
            {
                OrcaCardMark.Unmark(card);
                await CardCmd.Exhaust(ctx, card, false, false);
                consumed++;
            }
            catch (Exception ex)
            {
                Log.Warn($"[Orca] 解：消耗印记牌 {card.Id.Entry} 失败（跳过这张）：{ex.Message}", 2);
            }
        }

        // ② 封印层数 ⇒ 解封层数（封印消失）
        int seal = CurrentSealStacks;
        var sealPower = me.GetPower<OrcaSealPower>();
        if (sealPower != null) await PowerCmd.Remove(sealPower);

        int unseal = seal > 0 ? seal : FallbackUnsealStacks;
        await PowerCmd.Apply<OrcaUnsealPower>(ctx, me, unseal, me, this, false);

        // ③ 记下"消耗卡牌数" ⇒ 之后每次解封触发给敌人的恐惧层数
        OrcaUnsealPower.SetFearStacks(consumed);

        // ④ ★ 2026-12-09 用户裁定：「解」不是一张能拿到的独立牌，它只是【学海为锋】变化出来的形态
        //    ⇒ 打出后**变回【学海为锋】**（与 温故↔知新 完全同构）。
        //    变化用原版为这条量身的 `TransformIntoAfterPlay`（与学海为锋变过来时同一对钩子）。
        try
        {
            TransformIntoAfterPlay = ModelDb.Card<OrcaLearnAsBlade>();
        }
        catch (Exception ex)
        {
            Log.Warn($"[Orca] 解：设置「变回【学海为锋】」失败（本张仍会正常进弃牌堆）：{ex.Message}", 2);
        }

        Log.Info($"[Orca] 解：消耗 {consumed} 张印记牌；【封印】{seal} 层 ⇒ "
               + $"【解封】{unseal} 层（每次触发给敌人 {consumed} 层【恐惧】）；变回【学海为锋】", 2);
    }

    /// <summary>敲后：**保留**（<c>CardKeyword.Retain</c>）。</summary>
    protected override void OnUpgrade() => CardCmd.ApplyKeyword(this, new[] { CardKeyword.Retain });
}

/// <summary>
///     ★ **再撰典籍**（3 费 · **魔典** · 能力 · **先古 Ancient** · 自己；权威 L23-30）。
///
///     <para>权威：<i>"获得【再撰】buff：所有卡牌获得消耗词条，被消耗后将其永久变化为
///     任意一张随机品质类型卡牌，所有大于 1 费用的魔典卡牌费用 −1
///     （本场战斗先临时变化，战斗结束后把变化刻入牌组）"</i>；敲后 <i>"变化同种品质卡牌"</i>。</para>
///
///     <para>★ 敲后用**同一个 Power 的层数**当开关（1 = 未敲，2 = 敲后 ⇒ 品质跟被消耗的牌一致），
///     不另开第二个 Power（否则 buff 栏会并排两条，玩家分不清哪个是哪个）。</para>
///
///     <para>⚠️ 先古牌 = <c>CardRarity.Ancient(5)</c>；卡图是 **606×852 竖版**（见画风总表）。</para>
/// </summary>
public sealed class OrcaRewriteCodex : OrcaCard
{
    /// <summary>未敲：层数 1。</summary>
    private const int StacksBase = 1;

    /// <summary>敲后：层数 2 ⇒ 变化出的牌与被消耗的牌同品质。</summary>
    private const int StacksUpgraded = 2;

    public override OrcaOrbForm OrbForm => OrcaOrbForm.Codex;

    public OrcaRewriteCodex() : base(3, CardType.Power, CardRarity.Ancient, TargetType.Self) { }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var me = Owner.Creature;
        int stacks = IsUpgraded ? StacksUpgraded : StacksBase;
        await PowerCmd.Apply<OrcaRewritePower>(ctx, me, stacks, me, this, false);

        Log.Info($"[Orca] 再撰典籍：获得【再撰】{(IsUpgraded ? "（敲后：同品质变化）" : "")}"
               + " —— 全卡组获得消耗词条 / 消耗后永久变化 / 大于 1 费的魔典牌 −1 费", 2);
    }

    protected override void OnUpgrade() { /* 无独立数值：敲后由 stacks 表达 */ }
}

/// <summary>
///     ★ **苦痛染绯**（1 费 · **银龙** · 技能 · 蓝卡 Uncommon · 自己；权威 L32-33）。
///
///     <para>权威：<i>"本回合提升 20%（向上）临时生命上限，获得 1 层易伤，
///     新回合到来后减少 20% 临时生命上限"</i>；敲后 25%。</para>
///
///     <para>★ <b>百分比的基数 = "当前已有的临时生命上限"</b>（用户 2026-12-09 裁定）。
///     即：<c>+ceil(OrcaTempHp.Current × 20%)</c>，下回合再把同一笔扣回去。
///     ⇒ 这条强化的是"银龙血统"那本账（先卖血攒临时上限，再用它换本回合更高的上限），
///     没有临时上限时这张牌只挂 1 层易伤（这是权威口径的直接后果，不是 bug）。</para>
/// </summary>
public sealed class OrcaPainToCrimson : OrcaCard
{
    /// <summary>未敲：抬升当前生命上限的百分比（向上取整）。</summary>
    private const int BasePercent = 20;

    /// <summary>敲后百分比。</summary>
    private const int UpgradedPercent = 25;

    /// <summary>自身获得的易伤层数（权威：1 层）。</summary>
    private const int VulnerableSelf = 1;

    private int Percent => IsUpgraded ? UpgradedPercent : BasePercent;

    public override OrcaOrbForm OrbForm => OrcaOrbForm.Dragon;

    public OrcaPainToCrimson() : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self) { }

    protected override void AddExtraArgsToDescription(LocString description)
    {
        description.Add(new DynamicVar("Percent", (decimal)Percent));
        description.Add(new DynamicVar("TempHp", (decimal)CurrentGrant));
    }

    /// <summary>
    ///     本回合会抬多少临时上限（卡面与结算同源）。
    ///     ★ 基数 = **当前已有的临时生命上限**（用户裁定），不是生命上限、也不是现血量。
    /// </summary>
    private decimal CurrentGrant
    {
        get
        {
            try
            {
                decimal pool = OrcaTempHp.Current;
                if (pool <= 0) return 0m;
                return Math.Ceiling(pool * Percent / 100m);
            }
            catch
            {
                return 0m;
            }
        }
    }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var me = Owner?.Creature;
        if (me == null) return;

        decimal add = CurrentGrant;
        if (add <= 0)
        {
            Log.Warn("[Orca] 苦痛染绯：当前没有临时生命上限 ⇒ 抬升 0 点，只上易伤"
                   + "（本卡基数 = 已有的临时生命上限，见类摘要）", 2);
        }
        else
        {
            OrcaTempHp.Add(add);                       // 记进战斗临时上限账本
            await CreatureCmd.SetMaxHp(me, me.MaxHp + add);   // 现在就抬上限（不碰当前生命）

            await PowerCmd.Apply<OrcaPainCrimsonPower>(ctx, me, (int)add, me, this, false);
        }

        await PowerCmd.Apply<VulnerablePower>(ctx, me, VulnerableSelf, me, this, false);

        Log.Info($"[Orca] 苦痛染绯：临时生命上限 +{add}（按现有临时上限 {Percent}% 向上取整），"
               + $"获得 {VulnerableSelf} 层易伤；新回合开始时扣回", 2);
    }

    protected override void OnUpgrade() { /* 数值由 Percent 派生 */ }
}

/// <summary>
///     ★ **再寂再生**（2 费 · **剑** · 技能 · 蓝卡 Uncommon · 自己；权威 L35-36）。
///
///     <para>权威：<i>"失去所有格挡且本回合无法获得格挡，将龙剑本体储存的伤害化作临时生命值进行抵挡，
///     新回合开始后将剩余临时生命值重新转化为龙剑的储存伤害，期间每次伤害会根据造成 25%（向下）
///     点伤害额外获得对应点临时生命值"</i>。</para>
///
///     <para>★ 最后那半句的实现：每当这条临时生命**真的吃下伤害**，
///     就按吃掉量的 25%（向下）**补回**同样的点数（用于"临时生命值"这一侧，不额外生成格挡）。
///     做法在 <see cref="OrcaStillRebirthPower" /> 的扣池处 —— 见那边的 <c>RefundPercent</c>。</para>
///
///     <para>★ <b>敲后 = 费用 2 → 1</b>（用户 2026-12-09 裁定：权威那一行"敲后"后面是空的，
///     由用户补定"敲后费用 2→1"）。</para>
/// </summary>
public sealed class OrcaStillRebirth : OrcaCard
{
    public override OrcaOrbForm OrbForm => OrcaOrbForm.Sword;

    public OrcaStillRebirth() : base(2, CardType.Skill, CardRarity.Uncommon, TargetType.Self) { }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var me = Owner?.Creature;
        var player = Owner;
        if (me == null || player == null) return;

        // ① 失去所有格挡
        //    ★ 单独 try/catch：这一步失败**绝不能**连带把后面的吸收池也吞掉
        //      （实机排查"抵挡失败"时，要先排除"格挡那一步抛异常导致整张牌没走完"）。
        int block = me.Block;
        if (block > 0)
        {
            try
            {
                await CreatureCmd.LoseBlock(ctx, me, block, null);
            }
            catch (Exception ex)
            {
                Log.Warn($"[Orca] 再寂再生：清空格挡失败（继续走吸收池）：{ex.Message}", 2);
            }
        }

        // ② 取走储存的伤害 ⇒ 化作临时生命（吸收池）
        //    ★★ 2026-12-09 实机反馈修正：原来只从 `OrcaBloodSword` 取 ⇒ **带魔剑的存档一点都挡不住**
        //       （魔剑是龙剑升上去的同一条剑，`OrcaBloodBlade` 是另一个类，`OfType` 抓不到）。
        //       现在两把都收，与 `OrcaSwordBonus.Add` 的 Pick.Both 同一口径。
        int taken = 0;
        int fromSword = 0, fromBlade = 0;

        var allCards = player.PlayerCombatState?.AllCards;
        if (allCards != null)
        {
            foreach (var sword in allCards.OfType<OrcaBloodSword>()) fromSword += sword.TakeBonus();
            foreach (var blade in allCards.OfType<OrcaBloodBlade>()) fromBlade += blade.TakeBonus();
        }

        taken = fromSword + fromBlade;

        if (taken > 0)
        {
            await PowerCmd.Apply<OrcaStillRebirthPower>(ctx, me, taken, me, this, false);
        }
        else
        {
            // ★ 没储存伤害时**也给 1 点**：权威的"本回合无法获得格挡"是这张牌的代价，
            //   必须落地；顺便留一条能定位原因的日志（是没剑、还是剑上没附加）。
            Log.Warn("[Orca] 再寂再生：剑上没有储存任何伤害（未携带龙剑/魔剑，或附加已被用掉）"
                   + " ⇒ 吸收池按 1 点落地，仅保证「本回合无法获得格挡」生效", 2);
            await PowerCmd.Apply<OrcaStillRebirthPower>(ctx, me, 1, me, this, false);
        }

        // ★ 读回真实落地的层数（若引擎侧没吃到这个数值，这条日志会立刻暴露）
        var applied = me.GetPower<OrcaStillRebirthPower>();
        Log.Info($"[Orca] 再寂再生：失去 {block} 点格挡、本回合无法获得格挡；"
               + $"从龙剑取 {fromSword} / 从魔剑取 {fromBlade} ⇒ 临时生命 {taken}，"
               + $"Power 实际层数 {applied?.Amount ?? -1}；新回合剩余量还回剑", 2);
    }

    /// <summary>敲后：费用 2 → **1**（用户裁定，权威"敲后"为空）。</summary>
    protected override void OnUpgrade() => EnergyCost.UpgradeBy(-1);
}

/// <summary>
///     ★ **侵砺龙锋**（1 费 · **剑** · 技能 · 蓝卡 Uncommon · 自己 · **消耗**（敲后去消耗）；权威 L38-39）。
///
///     <para>权威：<i>"将手牌中的一张攻击牌消耗，并将其伤害存入龙剑本体中"</i>。</para>
///
///     <para>★ "其伤害"取 <c>DynamicVars.Damage</c> 的**当前面板值**（含升级与所有修正），
///     不是卡的原始数值 —— 否则把一张敲过 / 被加成过的攻击牌喂进去会亏。</para>
/// </summary>
public sealed class OrcaWhetEdge : OrcaCard
{
    /// <summary>消耗（词条本身；敲后摘掉）。</summary>
    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    public override OrcaOrbForm OrbForm => OrcaOrbForm.Sword;

    public OrcaWhetEdge() : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self) { }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var player = Owner;
        if (player == null) return;

        // ★ 先把候选算出来：本牌会被龙族魔典 / 睥睨**自动打出**，那时玩家点不了 ⇒ 必须退化
        var hand = PileType.Hand.GetPile(player)?.Cards?
            .Where(c => c != null && c != play.Card && c.Type == CardType.Attack)
            .ToList() ?? new List<CardModel>();

        CardModel? card;
        if (hand.Count == 0)
        {
            Log.Info("[Orca] 侵砺龙锋：手牌里没有攻击牌 ⇒ 不给龙剑加附加", 2);
            return;
        }
        else if (play.IsAutoPlay)
        {
            card = hand[0];
            Log.Info($"[Orca] 侵砺龙锋：本次是**自动打出** ⇒ 无法弹选择界面，"
                   + $"按手牌顺序取第一张攻击牌 {card.Id.Entry}", 2);
        }
        else
        {
            // ① 选一张手牌里的**攻击牌**
            var picked = await CardSelectCmd.FromHand(
                ctx,
                player,
                new CardSelectorPrefs(CardSelectorPrefs.ExhaustSelectionPrompt, 1)
                {
                    Cancelable = true,
                    PretendCardsCanBePlayed = true
                },
                c => c != play.Card && c.Type == CardType.Attack,
                this);

            card = picked?.FirstOrDefault();
        }

        if (card == null)
        {
            Log.Info("[Orca] 侵砺龙锋：没有选择攻击牌 ⇒ 不给龙剑加附加", 2);
            return;
        }

        // ② 取它的伤害（当前面板值）
        int damage = 0;
        try
        {
            damage = (int)Math.Floor(card.DynamicVars.Damage.BaseValue);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Orca] 侵砺龙锋：读 {card.Id.Entry} 的伤害失败（按 0 处理）：{ex.Message}", 2);
        }

        // ③ 消耗它
        await CardCmd.Exhaust(ctx, card, false, false);

        // ④ 伤害存入**龙剑本体**
        const OrcaSwordBonus.OrcaSwordPick pick = OrcaSwordBonus.OrcaSwordPick.BloodSword;
        var hits = OrcaSwordBonus.Add(player, damage, pick);

        Log.Info($"[Orca] 侵砺龙锋：消耗攻击牌 {card.Id.Entry}（伤害 {damage}）⇒ "
               + $"{OrcaSwordBonus.Describe(hits, pick)}", 2);
        OrcaCardUi.Refresh(this);
    }

    /// <summary>敲后去**消耗**。</summary>
    protected override void OnUpgrade() => CardCmd.RemoveKeyword(this, new[] { CardKeyword.Exhaust });
}

/// <summary>
///     ★ **锻鳞血甲**（1 费 · **银龙** · 技能 · 金卡 Rare · 自己 · **消耗**；权威 L42-44）。
///
///     <para>权威：<i>"消耗 25%（向上）当前生命，在本回合内，每当你失去生命（包括自残）时，
///     触发【银龙血统】的回血"</i>；敲后 20%。</para>
///
///     <para>★ 敲后方向：25% → **20%**（付得更少 = 加强）。</para>
/// </summary>
public sealed class OrcaBloodScaleArmor : OrcaCard
{
    /// <summary>未敲：消耗当前生命的百分比（向上取整）。</summary>
    private const int BasePercent = 25;

    /// <summary>敲后百分比。</summary>
    private const int UpgradedPercent = 20;

    private int Percent => IsUpgraded ? UpgradedPercent : BasePercent;

    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    public override OrcaOrbForm OrbForm => OrcaOrbForm.Dragon;

    public OrcaBloodScaleArmor() : base(1, CardType.Skill, CardRarity.Rare, TargetType.Self) { }

    protected override void AddExtraArgsToDescription(LocString description)
    {
        description.Add(new DynamicVar("Percent", (decimal)Percent));
        description.Add(new DynamicVar("HpLoss", (decimal)CurrentCost));
    }

    /// <summary>本次要消耗多少当前生命（卡面与结算同源；不会把自己扣死）。</summary>
    private int CurrentCost
    {
        get
        {
            try
            {
                var me = Owner?.Creature;
                if (me == null) return 0;

                var cost = (int)Math.Ceiling(me.CurrentHp * Percent / 100.0);
                return Math.Min(cost, Math.Max(0, me.CurrentHp - 1));   // 至少留 1 点
            }
            catch
            {
                return 0;
            }
        }
    }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var me = Owner?.Creature;
        if (me == null) return;

        int cost = CurrentCost;
        if (cost > 0)
        {
            await CreatureCmd.SetCurrentHp(me, me.CurrentHp - cost);
        }

        await PowerCmd.Apply<OrcaBloodScaleArmorPower>(ctx, me, 1, me, this, false);

        Log.Info($"[Orca] 锻鳞血甲：消耗 {cost} 点当前生命（{Percent}% 向上）⇒ 本回合内每次失去生命"
               + "都触发一次银龙血统的回血", 2);
    }

    protected override void OnUpgrade() { /* 数值由 Percent 派生 */ }
}

/// <summary>
///     ★ **温故**（1 费 · **魔典** · 技能 · 蓝卡 Uncommon · 自己；权威 L46-47）。
///
///     <para>权威：<i>"选择弃牌堆中的一张魔典牌，将其移动至当前手牌中，
///     并将本张卡牌变化为【知新】"</i>；敲后<b>选 2 张</b>。</para>
/// </summary>
public sealed class OrcaReviewPast : OrcaCard
{
    /// <summary>未敲选几张。</summary>
    private const int BasePick = 1;

    /// <summary>敲后选几张。</summary>
    private const int UpgradedPick = 2;

    private int Pick => IsUpgraded ? UpgradedPick : BasePick;

    public override OrcaOrbForm OrbForm => OrcaOrbForm.Codex;

    public OrcaReviewPast() : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self) { }

    protected override void AddExtraArgsToDescription(LocString description)
        => description.Add(new DynamicVar("Pick", (decimal)Pick));

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var player = Owner;
        if (player == null) return;

        // ① 候选先自己算出来（★ 不能直接弹选择界面：本牌是【魔典】体系，
        //    会被龙族魔典 / 睥睨 / 狂躁**自动打出**，那时玩家根本没法点，
        //    直接弹选择器会"一张都拿不到"⇒ 见 Cards-Pack2-B.cs 里睥睨那段的实机教训）
        var discard = PileType.Discard.GetPile(player);
        var candidates = discard?.Cards?
            .Where(c => c != null && OrcaCardMark.IsCodex(c))
            .ToList() ?? new List<CardModel>();

        var got = new List<CardModel>();
        if (discard == null)
        {
            Log.Warn("[Orca] 温故：取不到弃牌堆 ⇒ 本次不取回", 2);
        }
        else if (candidates.Count == 0)
        {
            Log.Info("[Orca] 温故：弃牌堆里没有魔典牌 ⇒ 本次不取回", 2);
        }
        else if (play.IsAutoPlay)
        {
            // 自动打出 ⇒ 退化成确定性行为：按弃牌堆顺序取前 Pick 张
            got = candidates.Take(Pick).ToList();
            Log.Info($"[Orca] 温故：本次是**自动打出** ⇒ 无法弹选择界面，"
                   + $"按弃牌堆顺序取 {got.Count} 张（{string.Join("、", got.Select(c => c.Id.Entry))}）", 2);
        }
        else
        {
            var picked = await CardSelectCmd.FromCombatPile(
                ctx,
                discard,
                player,
                new CardSelectorPrefs(CardSelectorPrefs.TransformSelectionPrompt, Math.Min(Pick, candidates.Count))
                {
                    Cancelable = true,
                    PretendCardsCanBePlayed = true
                },
                c => OrcaCardMark.IsCodex(c));

            got = picked?.Where(c => c != null).ToList() ?? new List<CardModel>();
        }

        foreach (var card in got)
        {
            await CardPileCmd.Add(card, PileType.Hand, CardPilePosition.Bottom, null, false);
        }

        // 自身 ⇒ 变成【知新】
        try
        {
            TransformIntoAfterPlay = ModelDb.Card<OrcaLearnNew>();
        }
        catch (Exception ex)
        {
            Log.Warn($"[Orca] 温故：设置「变为【知新】」失败：{ex.Message}", 2);
        }

        Log.Info($"[Orca] 温故：从弃牌堆取回 {got.Count} 张魔典牌"
               + $"（{string.Join("、", got.Select(c => c.Id.Entry))}），自身变为【知新】", 2);
    }

    /// <summary>敲后：选 1 → **2** 张（数值由 <see cref="Pick" /> 派生）。</summary>
    protected override void OnUpgrade() { }
}

/// <summary>
///     ★ **知新**（1 费 → 敲后 **0 费** · **魔典** · 技能 · 蓝卡 Uncommon · 自己；权威 L49-50）。
///
///     <para>权威：<i>"将一张手牌随机变化为随机卡牌（不限卡牌池），并将本张卡牌变化为【温故】"</i>；
///     敲后 <b>0 费</b>；<b>不入牌组</b>（只能由【温故】变化而来，不进随机池/奖励/商店）。</para>
///
///     <para>★ "不限卡牌池" ⇒ 候选来自 <c>ModelDb.AllCards</c>（含原版与其它模组的牌），
///     但只取玩家真正能拿到的品质/类型（排除 Status / Curse / Token / Quest 等不可获得项）。</para>
/// </summary>
public sealed class OrcaLearnNew : OrcaCard
{
    public override OrcaOrbForm OrbForm => OrcaOrbForm.Codex;

    public OrcaLearnNew() : base(1, CardType.Skill, CardRarity.Uncommon, TargetType.Self) { }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var player = Owner;
        if (player == null) return;

        // ① 手牌里随机一张（不含自己）
        var hand = PileType.Hand.GetPile(player)?.Cards?
            .Where(c => c != null && c != play.Card)
            .ToList() ?? new List<CardModel>();

        if (hand.Count == 0)
        {
            Log.Info("[Orca] 知新：手牌里没有别的牌 ⇒ 本次不变化", 2);
        }
        else
        {
            var victim = Rng.Chaotic.NextItem(hand);
            var replacement = PickRandomCard();

            if (victim == null)
            {
                Log.Warn("[Orca] 知新：随机取手牌取到 null ⇒ 本次不变化", 2);
            }
            else if (replacement == null)
            {
                Log.Warn("[Orca] 知新：找不到可变化的候选卡 ⇒ 本次不变化", 2);
            }
            else
            {
                var victimEntry = victim.Id.Entry;
                try
                {
                    await CardCmd.Transform(victim, replacement.ToMutable(), CardPreviewStyle.None);
                    Log.Info($"[Orca] 知新：{victimEntry} 随机变化为 {replacement.Id.Entry}", 2);
                }
                catch (Exception ex)
                {
                    Log.Warn($"[Orca] 知新：变化 {victimEntry} 失败：{ex.Message}", 2);
                }
            }
        }

        // ② 自身 ⇒ 变成【温故】
        try
        {
            TransformIntoAfterPlay = ModelDb.Card<OrcaReviewPast>();
        }
        catch (Exception ex)
        {
            Log.Warn($"[Orca] 知新：设置「变为【温故】」失败：{ex.Message}", 2);
        }
    }

    /// <summary>随机一张"玩家能拿到"的牌（不限卡池 ⇒ 走 ModelDb.AllCards）。</summary>
    private static CardModel? PickRandomCard()
    {
        try
        {
            var pool = ModelDb.AllCards
                .Where(c => c != null)
                .Where(c => c.Rarity is CardRarity.Common or CardRarity.Uncommon or CardRarity.Rare)
                .Where(c => c.Type is CardType.Attack or CardType.Skill or CardType.Power)
                .ToList();

            return pool.Count == 0 ? null : Rng.Chaotic.NextItem(pool);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>敲后 1 费 → **0 费**。</summary>
    protected override void OnUpgrade() => EnergyCost.UpgradeBy(-1);
}

/// <summary>
///     ★ **灼息**（1 费 · **无色（不变形态）** · 攻击 · 金卡 Rare · 任一敌人 · **消耗**（敲后去消耗）；
///     权威 L52-53）。
///
///     <para>权威：<i>"对指定敌人造成 3 次 2 点伤害并在每次附加 1 层【焚烧】"</i>。</para>
///
///     <para>★ 三段伤害各自独立结算（不是一次 6 点）——
///     这样每一段都会各走一遍格挡/减伤/吸血，与"3 次"的字面一致。</para>
/// </summary>
public sealed class OrcaScorchBreath : OrcaCard
{
    /// <summary>段数（权威：3 次）。</summary>
    private const int HitCount = 3;

    /// <summary>每段伤害（权威：2 点）。</summary>
    private const decimal DamagePerHit = 2m;

    /// <summary>每段附加的【焚烧】层数（权威：1 层）。</summary>
    private const int BurnPerHit = 1;

    /// <summary>★ 无色 = 不改变能量球形态。</summary>
    public override OrcaOrbForm OrbForm => OrcaOrbForm.None;

    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    public OrcaScorchBreath() : base(1, CardType.Attack, CardRarity.Rare, TargetType.AnyEnemy) { }

    protected override IEnumerable<DynamicVar> CanonicalVars =>
        new[] { new DamageVar(DamagePerHit, (ValueProp)8) };

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var target = play.Target;
        if (target == null)
        {
            Log.Warn("[Orca] 灼息：没有目标 ⇒ 本次不结算", 2);
            return;
        }

        int done = 0;
        for (int i = 0; i < HitCount; i++)
        {
            if (target.IsDead) break;

            await DamageCmd.Attack(DynamicVars.Damage.BaseValue).FromCard(this, play)
                .Targeting(target)
                .WithHitFx("vfx/vfx_attack_slash", null, null)
                .Execute(ctx);

            await PowerCmd.Apply<OrcaBurnPower>(ctx, target, BurnPerHit, Owner.Creature, this, false);
            done++;
        }

        Log.Info($"[Orca] 灼息：对 {target.Name} 共 {done} 段 × {DynamicVars.Damage.BaseValue} 点伤害，"
               + $"每段附加 {BurnPerHit} 层焚烧", 2);
    }

    /// <summary>敲后去**消耗**（伤害与层数不变 —— 权威只写了"去消耗"）。</summary>
    protected override void OnUpgrade() => CardCmd.RemoveKeyword(this, new[] { CardKeyword.Exhaust });
}

/// <summary>
///     ★ **烬章灭**（2 费 · **魔典** · 攻击 · 蓝卡 Uncommon · 全体敌人；权威 L61-62）。
///
///     <para>权威：<i>"消耗（当前敌人数）张手牌，对所有敌人造成（消耗手牌数）次 8 点伤害"</i>；
///     敲后 <b>12 点</b>。</para>
///
///     <para>★ 消耗是**自动挑**（权威没写"选择"，写的就是"消耗 N 张"）—— 从手牌最左边起，
///     排除本牌自身。实际消耗到几张，就打几次：敌人死了会提前结束循环。</para>
/// </summary>
public sealed class OrcaEmberChapter : OrcaCard
{
    /// <summary>基础伤害（权威：8 点）。</summary>
    private const decimal BaseDamage = 8m;

    /// <summary>敲后伤害（权威：12 点）。</summary>
    private const decimal UpgradedDamage = 12m;

    public override OrcaOrbForm OrbForm => OrcaOrbForm.Codex;

    public OrcaEmberChapter() : base(2, CardType.Attack, CardRarity.Uncommon, TargetType.AllEnemies) { }

    protected override IEnumerable<DynamicVar> CanonicalVars =>
        new[] { new DamageVar(BaseDamage, (ValueProp)8) };

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var me = Owner;
        var combat = me?.Creature?.CombatState;
        if (me == null || combat == null) return;

        // ① 当前敌人数
        int enemies = combat.Enemies.Count(e => !e.IsDead);

        // ② 自动消耗至多这么张手牌
        var hand = PileType.Hand.GetPile(me)?.Cards?
            .Where(c => c != null && c != play.Card)
            .Take(enemies)
            .ToList() ?? new List<CardModel>();

        int consumed = 0;
        foreach (var card in hand)
        {
            try
            {
                await CardCmd.Exhaust(ctx, card, false, false);
                consumed++;
            }
            catch (Exception ex)
            {
                Log.Warn($"[Orca] 烬章灭：消耗 {card.Id.Entry} 失败（跳过）：{ex.Message}", 2);
            }
        }

        // ③ 对全体敌人打「消耗张数」次
        int hits = 0;
        for (int i = 0; i < consumed; i++)
        {
            if (!combat.Enemies.Any(e => !e.IsDead)) break;

            await DamageCmd.Attack(DynamicVars.Damage.BaseValue).FromCard(this, play)
                .TargetingAllOpponents(combat)
                .WithHitFx("vfx/vfx_attack_slash", null, null)
                .Execute(ctx);
            hits++;
        }

        Log.Info($"[Orca] 烬章灭：敌人 {enemies} 个 ⇒ 消耗 {consumed} 张手牌 ⇒ 全体 {hits} 次 "
               + $"{DynamicVars.Damage.BaseValue} 点伤害", 2);
    }

    /// <summary>敲后：8 → **12** 点。</summary>
    protected override void OnUpgrade() => DynamicVars.Damage.UpgradeValueBy(UpgradedDamage - BaseDamage);
}

/// <summary>
///     ★ **烬典落字**（2 费 · **魔典** · 能力 · 金卡 Rare · 自己；权威 L55-56）。
///
///     <para>权威：<i>"魔典卡牌被消耗时，往手牌中加入 1 张随机品质魔典类型卡牌"</i>；
///     敲后 <i>"加入品质为消耗卡牌同种品质"</i>。</para>
///
///     <para>★ 敲后同样用**层数**当开关（2 = 敲后），不另开第二个 Power —— 理由同
///     <see cref="OrcaRewriteCodex" />。</para>
/// </summary>
public sealed class OrcaEmberInscribe : OrcaCard
{
    private const int StacksBase = 1;
    private const int StacksUpgraded = 2;

    public override OrcaOrbForm OrbForm => OrcaOrbForm.Codex;

    public OrcaEmberInscribe() : base(2, CardType.Power, CardRarity.Rare, TargetType.Self) { }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var me = Owner.Creature;
        int stacks = IsUpgraded ? StacksUpgraded : StacksBase;
        await PowerCmd.Apply<OrcaEmberInscribePower>(ctx, me, stacks, me, this, false);

        Log.Info($"[Orca] 烬典落字：魔典牌被消耗时手牌 +1"
               + $"{(IsUpgraded ? "（敲后：加入品质与被消耗牌一致）" : "")}", 2);
    }

    protected override void OnUpgrade() { /* 无独立数值：敲后由 stacks 表达 */ }
}
