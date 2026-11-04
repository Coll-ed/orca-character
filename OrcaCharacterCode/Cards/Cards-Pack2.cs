using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

namespace OrcaCharacter;

// ═══════════════════════════════════════════════════════════════════════
//  卡牌扩充第二版 · 第一批（设计原文见 `奥卡卡包集\卡牌包2\新建 文本文档.txt`）
//
//  ★ 用户格式约定（`奥卡卡包集\备注.txt`）：
//      名字 / 描述特性等 / 效果 / （备注代码） / "打出卡牌时需要说的话"
//  ★ **「无色」= 不改变能量球形态**（`OrcaOrbForm.None`），**不是**原版无色牌。
//  ★ 枚举值（`_api\sts2.api.txt` 实据）：
//      CardType   : Attack=1 Skill=2 Power=3
//      CardRarity : Basic=1 Common=2 Uncommon=3 Rare=4 Ancient=5
//      TargetType : Self=1 AnyEnemy=2 AllEnemies=3
// ═══════════════════════════════════════════════════════════════════════

/// <summary>
///     ★ 融血（1 费 → 敲后 **0 费** · **银龙** · 技能 · 蓝卡 Uncommon · 目标自己）。
///
///     <para>用户口径：<i>"消耗一张卡牌，获得 2 点能量"</i>。</para>
///
///     <para>实现照抄同项目的 <see cref="OrcaCodexIgnition" />（选一张手牌 → 消耗）：
///     <c>CardSelectCmd.FromHand</c> + <c>CardCmd.Exhaust</c>，再 <c>PlayerCmd.GainEnergy</c>。</para>
/// </summary>
public sealed class OrcaMeltBlood : OrcaCard
{
    /// <summary>获得能量（用户口径：2 点）。</summary>
    private const int EnergyGain = 2;

    /// <summary>★ 银龙体系（打出时能量球切回龙头）。</summary>
    public override OrcaOrbForm OrbForm => OrcaOrbForm.Dragon;

    /// <summary>1 费 · Skill · Uncommon · Self。</summary>
    public OrcaMeltBlood() : base(1, (CardType)2, (CardRarity)3, (TargetType)1) { }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var picked = await CardSelectCmd.FromHand(
            ctx,
            Owner,
            new CardSelectorPrefs(CardSelectorPrefs.ExhaustSelectionPrompt, 1)
            {
                Cancelable = true,
                PretendCardsCanBePlayed = true
            },
            c => c != play.Card,          // 不能选自己
            this);

        var card = picked?.FirstOrDefault();
        if (card == null)
        {
            Log.Info("[Orca] 融血：没有选择要消耗的牌 ⇒ 不给能量", 2);
            return;
        }

        await CardCmd.Exhaust(ctx, card, false, false);
        await PlayerCmd.GainEnergy(EnergyGain, Owner);
        Log.Info($"[Orca] 融血：消耗 {card.Id.Entry} → 获得 {EnergyGain} 点能量", 2);
    }

    /// <summary>敲后 1 费 → **0 费**。</summary>
    protected override void OnUpgrade() => EnergyCost.UpgradeBy(-1);
}

/// <summary>
///     ★ 毁烧（1 费 · **魔典** · **攻击牌** · 白卡 Common · 目标任一敌人）。
///
///     <para>用户口径：<i>"消耗 1 张牌，对一名敌人造成 9 点伤害并获得 5 格挡"</i>；
///     敲后 <i>"15 点伤 9 防"</i>。</para>
/// </summary>
public sealed class OrcaRuinBurn : OrcaCard
{
    public override OrcaOrbForm OrbForm => OrcaOrbForm.Codex;

    /// <summary>1 费 · Attack · Common · AnyEnemy。</summary>
    public OrcaRuinBurn() : base(1, (CardType)1, (CardRarity)2, (TargetType)2) { }

    protected override IEnumerable<DynamicVar> CanonicalVars => new DynamicVar[]
    {
        new DamageVar(9m, (ValueProp)8),
        new BlockVar(5m, (ValueProp)8),
    };

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        // ① 消耗 1 张手牌（不消耗自己；没选也照样打伤害/格挡）
        var picked = await CardSelectCmd.FromHand(
            ctx,
            Owner,
            new CardSelectorPrefs(CardSelectorPrefs.ExhaustSelectionPrompt, 1)
            {
                Cancelable = true,
                PretendCardsCanBePlayed = true
            },
            c => c != play.Card,
            this);

        var burned = picked?.FirstOrDefault();
        if (burned != null) await CardCmd.Exhaust(ctx, burned, false, false);

        // ② 对目标造成伤害
        var target = play.Target;
        if (target != null)
        {
            await DamageCmd.Attack(DynamicVars.Damage.BaseValue).FromCard(this, play)
                .Targeting(target)
                .WithHitFx("vfx/vfx_attack_slash", null, null)
                .Execute(ctx);
        }
        else
        {
            Log.Warn("[Orca] 毁烧：没有目标 ⇒ 不打伤害", 2);
        }

        // ③ 自己获得格挡
        await CreatureCmd.GainBlock(Owner.Creature, DynamicVars.Block, play, false);

        Log.Info($"[Orca] 毁烧：消耗 {burned?.Id.Entry ?? "（无）"} → "
                 + $"对 {target?.Name ?? "（无目标）"} 造成 {DynamicVars.Damage.BaseValue} 点伤害，"
                 + $"自身获得 {DynamicVars.Block.BaseValue} 点格挡", 2);
    }

    /// <summary>敲后：伤害 9 → **15**，格挡 5 → **9**。</summary>
    protected override void OnUpgrade()
    {
        DynamicVars.Damage.UpgradeValueBy(6m);
        DynamicVars.Block.UpgradeValueBy(4m);
    }
}

/// <summary>
///     ★ 卷焰斩（2 费 · **无色（不变形态）** · **攻击牌** · 白卡 Common · **全体敌人**）。
///
///     <para>权威口径（<c>work/奥卡卡包集/卡牌包2/卡牌说明2.txt</c> L20-23）：
///     <i>"2费，无色，白卡，攻击牌，敲后7攻8【焚烧】 / 对所有敌人造成 **5** 点伤害并附加 **6** 层【焚烧】 /
///     **若此牌被消耗，则立刻打出一次**"</i>。</para>
///
///     <para>「焚烧」= <see cref="OrcaBurnPower" />（敌方回合结束时炸开，波及其它带焚烧的敌人）。</para>
///
///     <para>★ "被消耗则立刻打出一次"的挂点 = <c>CardCmd.Exhaust</c> 里的
///     <c>Hook.AfterCardExhausted</c>（与战鼓 <c>DrumOfBattle</c> 同一处，反编译实据见
///     `进度-卡牌扩充第一版.md` §32）。</para>
/// </summary>
public sealed class OrcaRollingFlame : OrcaCard
{
    /// <summary>基础【焚烧】层数。</summary>
    private const int BaseBurnStacks = 6;          // 权威：6 层（卡牌说明2.txt L22「附加6层【焚烧】」）

    /// <summary>敲后【焚烧】层数。</summary>
    private const int UpgradedBurnStacks = 8;      // 权威：8 层（卡牌说明2.txt L21「敲后7攻8【焚烧】」）

    /// <summary>基础伤害。</summary>
    private const decimal BaseDamage = 5m;         // 权威：5 点（卡牌说明2.txt L22「造成5点伤害」）

    /// <summary>敲后伤害增量。</summary>
    private const decimal UpgradedDamageBonus = 2m;  // 权威：敲后 7 攻（卡牌说明2.txt L21）⇒ 5 + 2 = 7

    /// <summary>当前【焚烧】层数（敲后 8，否则 6）—— 结算、卡面、日志共用此口径。
    /// ★ 照 <see cref="OrcaHomestead" /> 的 <c>CurrentPercent</c> 写法：由 <c>IsUpgraded</c> 派生，
    /// 不再用可变字段 + <c>OnUpgrade</c> 赋值（那样同一个值有两个写入点）。</summary>
    private int Burn => IsUpgraded ? UpgradedBurnStacks : BaseBurnStacks;

    /// <summary>
    ///     ⚠️ 防重入闸门：本牌"被消耗 ⇒ 再打出一次"若不加锁，
    ///     一旦它自己也带消耗效果就会「打出→消耗→再打出→再消耗」无限递归。
    /// </summary>
    private bool _replaying;

    /// <summary>★ 无色 = **不改变**能量球形态。</summary>
    public override OrcaOrbForm OrbForm => OrcaOrbForm.None;

    /// <summary>2 费 · Attack · Common · AllEnemies　（按卡牌说明2.txt：2费）。</summary>
    public OrcaRollingFlame() : base(2, (CardType)1, (CardRarity)2, (TargetType)3) { }

    protected override IEnumerable<DynamicVar> CanonicalVars => new[] { new DamageVar(BaseDamage, (ValueProp)8) };

    /// <summary>焚烧层数由 <c>IsUpgraded</c> 派生 ⇒ 注入成动态变量，卡面才会跟着升级变。
    /// ★ 2026-10-04 修复：原用裸值 ⇒ `No suitable Formatter` ⇒ 整条卡面回退成原文。</summary>
    protected override void AddExtraArgsToDescription(LocString description) =>
        description.Add(new DynamicVar("Burn", (decimal)Burn));

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var combat = Owner.Creature.CombatState;
        if (combat == null)
        {
            Log.Warn("[Orca] 卷焰斩：不在战斗中，本次不结算", 2);
            return;
        }

        // ① 全体伤害
        await DamageCmd.Attack(DynamicVars.Damage.BaseValue).FromCard(this, play)
            .TargetingAllOpponents(combat)
            .WithHitFx("vfx/vfx_attack_slash", null, null)
            .Execute(ctx);

        // ② 给每个存活敌人挂焚烧
        int hit = 0;
        foreach (var enemy in combat.Enemies.Where(e => !e.IsDead).ToList())
        {
            await PowerCmd.Apply<OrcaBurnPower>(ctx, enemy, Burn, Owner.Creature, this);
            hit++;
        }

        Log.Info($"[Orca] 卷焰斩：对 {hit} 个敌人各造成 {DynamicVars.Damage.BaseValue} 点伤害 + {Burn} 层焚烧", 2);
    }

    /// <summary>
    ///     ★ **若此牌被消耗 ⇒ 立刻打出一次**（权威：卡牌说明2.txt L23）。
    ///     挂点与狂躁的兜底钩子相同：<c>CardCmd.Exhaust</c> 里的 <c>Hook.AfterCardExhausted</c>。
    /// </summary>
    public override async Task AfterCardExhausted(
        PlayerChoiceContext choiceContext,
        CardModel card,
        bool causedByEthereal)
    {
        if (!ReferenceEquals(card, this) || CombatState == null || _replaying) return;

        try
        {
            _replaying = true;
            Log.Info("[Orca] 卷焰斩：被消耗 ⇒ 立刻再打出一次", 2);
            await CardCmd.AutoPlay(choiceContext, this, null);

            // ★★ 用户裁定（2026-11-04；权威 卡包3.txt L3）：「立刻打出一次**后进入消耗牌堆**」。
            //    AutoPlay 结束时会按正常出场规则把牌送进**弃牌堆**（它没有 Exhaust 词条）
            //    ⇒ 必须再显式消耗一次，否则会留在弃牌堆里被反复抽到。
            //    ⚠️ 这里仍在 _replaying == true 的保护期内 ⇒ 重入本钩子会被上面的守卫挡掉，不会递归。
            await CardCmd.Exhaust(choiceContext, this, false, false);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Orca] 卷焰斩·被消耗再打出失败：{ex.Message}", 2);
        }
        finally
        {
            _replaying = false;
        }
    }

    /// <summary>敲后：伤害 5 → **7**（见 <c>UpgradedDamageBonus</c>）。
    /// 焚烧 6 → **8** 层由 <c>Burn</c> 按 <c>IsUpgraded</c> 自动派生 ⇒ 此处不再赋值。</summary>
    protected override void OnUpgrade() => DynamicVars.Damage.UpgradeValueBy(UpgradedDamageBonus);
}

/// <summary>
///     ★ 飞火披肩（1 费 · **无色（不变形态）** · 技能 · 蓝卡 Uncommon · 目标自己）。
///
///     <para>用户口径：<i>"获得 10 点格挡，场上每存在 1 点【焚烧】额外获得 1 点格挡"</i>；
///     敲后 <i>"获得 13 格挡"</i>。</para>
///
///     <para>⇒ 实际格挡 = <c>基础值（10/13） + 场上所有敌人的焚烧层数之和</c>。
///     基础值走 <c>DynamicVars.Block</c>（这样卡面的 `{Block}` 会跟着升级变）。</para>
/// </summary>
public sealed class OrcaFireCloak : OrcaCard
{
    /// <summary>★ 无色 = 不改变能量球形态。</summary>
    public override OrcaOrbForm OrbForm => OrcaOrbForm.None;

    /// <summary>1 费 · Skill · Uncommon · Self。</summary>
    public OrcaFireCloak() : base(1, (CardType)2, (CardRarity)3, (TargetType)1) { }

    /// <summary>
    ///     基础：每 1 点【焚烧】额外获得的格挡。
    /// </summary>
    private const int BaseBlockPerBurn = 1;

    /// <summary>
    ///     敲后：每 1 点【焚烧】额外获得的格挡。
    ///
    ///     <para>★★ <b>2026-10-05 用户裁定（第二次澄清，推翻了上一版实现）</b>：
    ///     权威 <c>work/奥卡卡包集/卡牌包2/卡牌说明2.txt</c> 那句「敲后**额外**获得2点格挡」
    ///     指的是**这个换算率变成 2**（1 点焚烧 → 2 点格挡），
    ///     <b>不是</b>"基础格挡 +2"。用户原话：
    ///     <i>"敲后1：2，你把我那个敲后额外获得2点格挡理解为多得到2点格挡了"</i>。</para>
    ///
    ///     <para>⇒ 基础格挡两版**都是 10**（不随升级变），变的只有换算率。
    ///     上一版把它当成"基础 +2 ⇒ 12"（<c>UpgradeBlockStep</c>）是理解错误，已撤。</para>
    /// </summary>
    private const int UpgradedBlockPerBurn = 2;

    /// <summary>当前换算率（由 <c>IsUpgraded</c> 派生 ⇒ 只有一个写入点，照 <c>OrcaHomestead.CurrentPercent</c> 的写法）。</summary>
    private int BlockPerBurn => IsUpgraded ? UpgradedBlockPerBurn : BaseBlockPerBurn;

    protected override IEnumerable<DynamicVar> CanonicalVars => new[] { new BlockVar(10m, (ValueProp)8) };

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var combat = Owner.Creature.CombatState;

        // ① 场上所有存活敌人的焚烧层数之和
        int burnTotal = 0;
        if (combat != null)
        {
            foreach (var enemy in combat.Enemies.Where(e => !e.IsDead))
            {
                burnTotal += (int)(enemy.GetPower<OrcaBurnPower>()?.Amount ?? 0);
            }
        }

        // ② 基础 + 焚烧 × 换算率（换算率 1 或 2，由 IsUpgraded 派生；基础格挡恒为 10）
        int total = (int)DynamicVars.Block.BaseValue + burnTotal * BlockPerBurn;
        await CreatureCmd.GainBlock(Owner.Creature, (decimal)total, (ValueProp)8, play, false);

        Log.Info($"[Orca] 飞火披肩：基础 {DynamicVars.Block.BaseValue} + 场上焚烧 {burnTotal} × {BlockPerBurn} "
                 + $"= 获得 {total} 点格挡", 2);
    }

    /// <summary>
    ///     ★ 把**换算率**注进卡面（<c>ORCA_FIRE_CLOAK.description</c> 里的 <c>{BlockPerBurn:diff()}</c>）。
    ///
    ///     <para>为什么要注入：文案写死的数字**升级前后一模一样**，而本牌的升级恰恰只改这个换算率
    ///     （1 → 2）⇒ 不注入的话敲后卡面会继续写"1 点格挡"，与实际结算脱钩。
    ///     数值取自 <see cref="BlockPerBurn" />（结算用的同一个属性）⇒ 卡面与结算**不可能脱钩**
    ///     （单一来源）。</para>
    ///
    ///     <para>⚠️ 必须用 <c>DynamicVar</c>：带格式化器 <c>diff()</c> 的占位符若给裸 decimal，
    ///     SmartFormat 会报 <c>No suitable Formatter</c> ⇒ 整条卡面回退成原文。</para>
    /// </summary>
    protected override void AddExtraArgsToDescription(LocString description)
        => description.Add(new DynamicVar("BlockPerBurn", (decimal)BlockPerBurn));

    /// <summary>敲后不再改数值 —— 换算是 <see cref="BlockPerBurn" /> 按 <c>IsUpgraded</c> 派生的（照 <c>OrcaVoidReturn</c> 的写法）。</summary>
    protected override void OnUpgrade() { }
}
