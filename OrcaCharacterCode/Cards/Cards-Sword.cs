using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Localization;   // ★ 卡面动态数值要用 LocString（AddExtraArgsToDescription）
using MegaCrit.Sts2.Core.Localization.DynamicVars;   // ★ 必须用 DynamicVar 注入，裸值会 No suitable Formatter
using MegaCrit.Sts2.Core.Models;

namespace OrcaCharacter;

// ═══════════════════════════════════════════════════════════════════════
//  魔剑体系（OrcaOrbForm.Sword）—— 用户口径 2026-09-16
//  血焰剑鞘 / 红莲淬 / 狂热斩击 / 嗜血魔剑
// ═══════════════════════════════════════════════════════════════════════

/// <summary>
///     ★ 血焰剑鞘（1 费 · 魔剑 · 技能 · 蓝卡 Uncommon；敲后扣除比例 20% → **30%**）。
///
///     <para>权威口径（<c>work/奥卡卡包集/卡牌包1/卡牌说明1.txt</c> L9-11）：
///     <i>"1能量，魔剑，技能牌，蓝卡，敲后变为扣除 **30%** 当前生命 /
///     消耗 **20%** 当前生命值，为【嗜血龙剑】附加（消耗生命）点伤害"</i>。</para>
///
///     <para>实现：失去生命走 <c>CreatureCmd.SetCurrentHp</c>（**绕开伤害管线**，与龙剑主动打出同一套写法
///     —— 自残不该触发受击类遗物，但**会**触发银龙血统的"当前生命变化"钩子，符合既有口径）；
///     附加直接进龙剑的 <c>_bonus</c>（<see cref="OrcaBloodSword.AddBonus" />）⇒ 与龙剑自己攒的是**同一个池子**。</para>
/// </summary>
public sealed class OrcaBloodScabbard : OrcaCard
{
    /// <summary>基础消耗比例（%）。</summary>
    private const int BasePercent = 20;      // 权威：20%（卡牌说明1.txt L11「消耗20%当前生命值」）

    /// <summary>敲后消耗比例（%）。</summary>
    private const int UpgradedPercent = 30;  // 权威：30%（卡牌说明1.txt L10「敲后变为扣除30%当前生命」）

    /// <summary>当前消耗比例（敲后 30%，否则 20%）—— 结算、卡面、日志共用此口径。</summary>
    private int CurrentPercent => IsUpgraded ? UpgradedPercent : BasePercent;

    /// <summary>
    ///     ★ 卡面格式（用户口径 2026-09-16）：**「XX%（具体数值）」** ——
    ///     百分比后面用括号带上**此刻的实际数值**（单位"血"），方便玩家直接算，例如 <c>20%（30血）</c>。
    /// </summary>
    protected override void AddExtraArgsToDescription(LocString description)
    {
        int loss = 0;
        try
        {
            var me = Owner?.Creature;
            if (me != null) loss = (int)Math.Floor(me.CurrentHp * CurrentPercent / 100.0m);
        }
        catch
        {
            // 百科 / 牌库浏览时还没有 Owner ⇒ 显示 0
        }
        // ★ 2026-10-04 修复：裸值 ⇒ `No suitable Formatter` ⇒ 整条卡面回退成原文。改为 DynamicVar。
        description.Add(new DynamicVar("HpLoss", (decimal)loss));
        // ★★ 2026-10-04 二次修复（用户实机截图：卡面显示成 `消耗{Percent:diff()}%({HpLoss:diff()}血)`）：
        //    文案用了**两个**带格式化器的占位符，而这里只注入了 `HpLoss` ⇒ 缺 `Percent`
        //    ⇒ SmartFormat 对 `{Percent:diff()}` 报 No suitable Formatter ⇒ **整条**卡面回退成原文。
        //    ⚠️ 两条教训：
        //      ① 一个键缺失就整条崩，不存在"只坏那一处"的中间状态；
        //      ② 核对必须按【本卡类自己声明了什么】，不能全工程搜字符串 ——
        //         那样会被别的卡的声明骗过（`Percent` 在栖途里声明过，于是血焰剑鞘被误判为 OK）。
        description.Add(new DynamicVar("Percent", (decimal)CurrentPercent));
    }

    public override OrcaOrbForm OrbForm => OrcaOrbForm.Sword;

    public OrcaBloodScabbard() : base(1, (CardType)2, (CardRarity)3, (TargetType)1) { }  // 1 费 · Skill · Uncommon · Self

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var me = Owner.Creature;
        int loss = (int)Math.Floor(me.CurrentHp * CurrentPercent / 100.0m);
        if (loss <= 0)
        {
            Log.Info("[Orca] 血焰剑鞘：当前生命过低，无可消耗", 2);
            return;
        }

        await CreatureCmd.SetCurrentHp(me, me.CurrentHp - loss);
        Log.Info($"[Orca] 血焰剑鞘：失去 {loss} 点生命（{CurrentPercent}%）", 2);

        // 把失去的生命**全额**附加给战斗中的每一张【嗜血龙剑】
        var swords = Owner.PlayerCombatState?.AllCards?.OfType<OrcaBloodSword>().ToList() ?? new List<OrcaBloodSword>();
        if (swords.Count == 0)
        {
            Log.Warn("[Orca] 血焰剑鞘：战斗中没有【嗜血龙剑】，本次附加落空", 2);
            return;
        }
        foreach (var sword in swords) sword.AddBonus(loss);
        Log.Info($"[Orca] 血焰剑鞘：为 {swords.Count} 张【嗜血龙剑】各附加 +{loss} 点伤害"
                 + $"（现有附加 {swords[0].Bonus}）", 2);
    }

    // 敲后的变化（20% → 30%）由 CurrentPercent 按 IsUpgraded 派生 ⇒ 不需要额外 override。
}

/// <summary>
///     ★ 红莲淬（1 费 · **龙剑** · **技能牌 Skill** · 金卡 Rare · 消耗；敲后**去掉消耗**）。
///
///     <para>⚠️⚠️ <b>2026-10-04：本卡与权威口径不符，当前是【空卡】，待实现。</b>
///     ★ 2026-10-07：两条效果都已落地（见下方 <c>OnPlay</c>），本条警示随之关闭。</para>
///
///     <para><b>权威口径</b>（<c>work/奥卡卡包集/卡牌包1/卡牌说明1.txt</c> L19-21，2026-10-07 改版）：
///     <i>"红莲淬 / 1费，龙剑，技能牌，金卡，消耗，敲后去消耗 /
///     将当前场上所有存在的【焚烧】立刻无消耗触发一次（回合结束方式结算），
///     并且将敌人损失的生命附加到龙剑/魔剑伤害中"</i></para>
///
///     <para><b>旧实现</b>（本文件下面那个 <c>OrcaCrimsonTemperPower</c>，已按用户裁定"彻底断开"拆除）：
///     挂一个 Power，每次**消耗卡牌**累加一档，倍率 <c>1 + 0.1 × 档数</c>，由【嗜血魔剑】结算时读取并清零。
///     用户原话：<i>"红莲强化魔剑都是很久之前的初版"</i> ⇒ 该联动已从魔剑侧删除，
///     本 Power 的倍率机制随之**没有任何消费者**，故一并拆除。</para>
///
///     <para>⇒ <b>已实现（2026-10-07）</b>：① 遍历战斗中所有生物的 <see cref="OrcaBurnPower" />，
///     各**无消耗地触发一次**其回合结束伤害（不扣层数地结算一次焚烧，走
///     <c>OrcaBurnPower.TriggerAllNow</c>，与回合结束**同一段**逻辑）；
///     ② 把这一趟里**敌人实际损失的生命**全额加到**当前携带的那把剑**上
///     （<see cref="OrcaSwordBonus.Add" />，龙剑 / 魔剑都算）。
///     「消耗」「敲后去消耗」「龙剑体系」三个词条也已对齐。</para>
/// </summary>
public sealed class OrcaCrimsonTemper : OrcaCard
{
    /// <summary>
    ///     权威口径：「**无色**」。⚠️ 本模组里的"无色"**不是**原版的无色杂卡 ——
    ///     见 <c>work/奥卡卡包集/备注.txt</c>：<i>"里面的无色不是指原版的无色杂卡，而是指不会改变形态的卡牌"</i>
    ///     ★★ 2026-10-07 权威改版：体系从「无色」改成「**龙剑**」（卡牌说明1.txt L20）
    ///     ⇒ 形态标签 <see cref="OrcaOrbForm.Sword" />（打出时能量球切成剑形态）。
    /// </summary>
    public override OrcaOrbForm OrbForm => OrcaOrbForm.Sword;

    /// <summary>
    ///     权威口径：「**消耗**，敲后去消耗」。
    ///
    ///     <para>★★ 2026-10-05 修正：**不能在 <c>CanonicalKeywords</c> 里判 <c>IsUpgraded</c>**。
    ///     反编译实据（<c>CardModel.LocalKeywords</c>）：
    ///     <code>if (_keywords != null) return _keywords;
    ///     _keywords = new HashSet&lt;CardKeyword&gt;();
    ///     _keywords.UnionWith(CanonicalKeywords);   // ← 只算这一次</code>
    ///     ⇒ 关键词集**只算一次就缓存**，升级后永远不重算 ⇒ 敲后卡面**照样显示「消耗」**
    ///     （用户 2026-10-05 实机截图实锤：红莲淬+/焚卷入典+/睥睨+ 三张都还挂着「消耗」）。</para>
    ///
    ///     <para>引擎的标准做法是 <c>RemoveKeyword</c>（<c>CardModel</c> 文档原文：
    ///     "minus any removed by RemoveKeyword"）⇒ 基础集合恒为 {Exhaust}，
    ///     敲后由 <see cref="OnUpgrade" /> 移除。</para>
    /// </summary>
    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Exhaust };

    public OrcaCrimsonTemper() : base(1, CardType.Skill, CardRarity.Rare, TargetType.Self) { }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        // ★ 效果①（旧权威就有）：「将当前场上所有存在的【焚烧】立刻无消耗触发一次（回合结束方式结算）」
        //   实现走 OrcaBurnPower.TriggerAllNow —— 与回合结束的结算**共用同一段伤害逻辑**
        //   （单一来源），只差"是否扣层"一个参数；返回值里同时带回"敌人实际损失的生命"。
        var (bursts, enemyHpLost) = await OrcaBurnPower.TriggerAllNow(ctx);
        if (bursts == 0)
        {
            OrcaLog.Info("[Orca] 红莲淬：场上没有任何【焚烧】⇒ 本次无效果", 2);
            return;
        }

        // ★ 效果②（2026-10-07 新增，权威 卡牌说明1.txt L21）：
        //   「并且将敌人损失的生命附加到龙剑/魔剑伤害中」
        //   —— 用户 2026-10-07 裁定：**全额 100%**、加到你**当前携带的那把剑**（龙剑 / 魔剑），
        //      本场战斗**一直留着**（不设期限、不递减）。
        if (enemyHpLost <= 0)
        {
            OrcaLog.Info("[Orca] 红莲淬：本次焚烧没有让敌人掉血（全被格挡/护盾吃掉）⇒ 剑上没有附加", 2);
            return;
        }

        var hits = OrcaSwordBonus.Add(Owner, enemyHpLost, OrcaSwordBonus.OrcaSwordPick.Both);
        OrcaLog.Info($"[Orca] 红莲淬：敌人实际损失生命 {enemyHpLost} ⇒ 全额附加到剑上"
                   + $"（{OrcaSwordBonus.Describe(hits, OrcaSwordBonus.OrcaSwordPick.Both)}）", 2);
    }

    /// <summary>敲后**去掉【消耗】**（权威：「敲后去消耗」）。</summary>
    protected override void OnUpgrade() => CardCmd.RemoveKeyword(this, CardKeyword.Exhaust);
}

// ── 已删除：OrcaCrimsonTemperPower（红莲淬的"消耗卡牌累加倍率"记账 Power）────────────
//
//   2026-10-04 按用户裁定「彻底断开」拆除。它原本做的是：
//     · PerStack = 0.1 —— 每消耗一张牌累加一档
//     · Multiplier = 1 + 0.1 × 档数 —— 供【嗜血魔剑】狂躁结算时乘算
//     · Consume() —— 被魔剑读走之后清零
//   拆除理由（两条，任一条都足够）：
//     ① 用户原话：「红莲强化魔剑都是很久之前的初版」⇒ 魔剑侧的乘算与 Consume 调用已删除，
//        该倍率**再无任何消费者**，留着就是死代码；
//     ② 它与【权威口径】根本不是同一个效果 —— 权威写的是
//        「将当前场上所有存在的【焚烧】立刻无消耗触发一次」，与"消耗卡牌累计倍率"毫无关系。
//   ⇒ 红莲淬整张卡待按权威重写（见 OrcaCrimsonTemper 的类注释里记的"待实现"）。
//   删除方式：整类移除 + 打出时显式打 WARN 记录"尚未实现"，不留静默空卡。

/// <summary>
///     ★ 狂热斩击（**1 费** · 魔剑 · 攻击 · 蓝卡 Uncommon；**未升级时带虚无**，敲后去掉）。
///
///     <para><b>2026-11-04 改版（用户新口径）</b>：1 费；**不再消耗手牌中的攻击牌**；
///     以狂躁方式打出所携带的那把剑，且**这一斩同时扫过场上所有人（包括奥卡自己）**；
///     自伤会致死时，本牌显示"禁止打出"，强制路径（狂躁 / 龙族魔典）同样不生效。</para>
///
///     <para>历史口径（保留备查）：<i>"将当前手牌中的攻击牌消耗，打出卡组中狂躁的【嗜血魔剑】"</i>，
///     参考储君的【征召上前】：<i>"召唤到手里来，以狂躁的方式直接打出"</i>。</para>
///
///     <para>
///     实现照抄原版 <c>SummonForth</c>（反编译实据）：
///     <code>
///     Owner.PlayerCombatState.AllCards.OfType&lt;SovereignBlade&gt;()
///          .Where(c =&gt; c.Pile == null || c.Pile.Type != PileType.Hand)
///     → await CardPileCmd.Add(cards, PileType.Hand);
///     </code>
///     —— <c>PlayerCombatState.AllCards</c> 就是"不论何处"（抽牌堆 / 弃牌堆 / 消耗堆都会覆盖到）。
///     </para>
///
///     <para>
///     ★ "以**狂躁**的方式打出"＝ 直接走 <c>CardCmd.AutoPlay</c>：它会把 <c>IsAutoPlay</c> 置 true，
///     而龙剑/魔剑的 <c>OnPlay</c> 正是按 <c>IsAutoPlay &amp;&amp; !viaCodex</c> 分流到狂躁那条（全体伤害）
///     ⇒ 不需要任何特判，天然就是"狂躁方式"。
///     </para>
/// </summary>
public sealed class OrcaFrenzySlash : OrcaCard
{
    public override OrcaOrbForm OrbForm => OrcaOrbForm.Sword;

    public OrcaFrenzySlash() : base(1, (CardType)1, (CardRarity)3, (TargetType)1) { }  // 1 费 · Attack · Uncommon · Self　（2026-11-04 改版：2→1 费）

    /// <summary>★ 未升级时带**虚无**（用户口径）；敲后由 <see cref="OnUpgrade" /> 去掉。</summary>
    public override IEnumerable<CardKeyword> CanonicalKeywords => new[] { CardKeyword.Ethereal };

    /// <summary>
    ///     能不能打出：**这一斩扫到奥卡自己的那一下不能把她打死**（至少留 1 点有效生命）。
    ///     <para>★ 2026-11-04 用户裁定：「斩击把自己打死会和龙剑一样有一个禁止打出的提示」。
    ///     判定用"当前生命 + 格挡"（伤害会先被格挡吃掉），与 <c>OnPlay</c> 里的拒绝口径**同源**。</para>
    /// </summary>
    protected override bool IsPlayable
    {
        get
        {
            try
            {
                var me = Owner?.Creature;
                if (me == null) return true;                       // 取不到就不拦
                var sword = FindSwords().FirstOrDefault();
                if (sword == null) return true;                    // 没剑可打 ⇒ 不因自伤拦
                return SelfHitOf(sword) < me.CurrentHp + me.Block;
            }
            catch
            {
                return true;                                       // 判定失败不拦牌
            }
        }
    }

    /// <summary>这一斩会对奥卡自己造成多少点：等于所携带那把剑的伤害附加。</summary>
    private static int SelfHitOf(CardModel sword) => sword switch
    {
        OrcaBloodSword s => s.Bonus,
        OrcaBloodBlade b => b.Bonus,
        _ => 0,
    };

    /// <summary>牌堆里（抽牌堆 / 弃牌堆 / 消耗堆，任一非手牌位置）携带的那把剑。</summary>
    private List<CardModel> FindSwords()
    {
        var state = Owner.PlayerCombatState;
        if (state == null) return new List<CardModel>();
        return state.AllCards
            .Where(c => c is OrcaBloodSword or OrcaBloodBlade)
            .ToList();
    }

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        var state = Owner.PlayerCombatState;
        if (state == null) return;

        // ① 改版（2026-11-04）：**不再消耗手牌中的攻击牌**（用户新口径）。
        //    改为"禁止打出"闸门：这一斩自伤会致死 ⇒ 拒绝（含强制路径：狂躁 / 龙族魔典）。
        //    与 IsPlayable 同源判据：自伤 < 当前生命 + 格挡。
        var me = Owner.Creature;
        var carried = FindSwords();
        foreach (var s in carried)
        {
            int selfHitProbe = SelfHitOf(s);
            if (selfHitProbe >= me.CurrentHp + me.Block)
            {
                Log.Info($"[Orca] 狂热斩击：自伤 {selfHitProbe} ≥ 有效生命 {me.CurrentHp}+{me.Block}"
                       + " ⇒ **拒绝**（强制打出同样不生效）", 2);
                return;
            }
        }

        // ② 拿**所有**剑：已在手牌的那把不需要召唤（★ 用户实测 2026-11-04：
        //    「龙剑与狂热斩击同时在手牌时，打出狂热斩击后什么都发生不了」——
        //    根因就是旧代码把"已在手牌"的剑过滤掉 ⇒ swords 为空 ⇒ 本牌直接 return）。
        var swords = FindSwords();
        if (swords.Count == 0)
        {
            Log.Warn("[Orca] 狂热斩击：牌堆里没有【嗜血龙剑】/【嗜血魔剑】", 2);
            return;
        }

        var toSummon = swords.Where(c => c.Pile == null || c.Pile.Type != PileType.Hand).ToList();
        if (toSummon.Count > 0)
        {
            await CardPileCmd.Add(toSummon, PileType.Hand);
            Log.Info($"[Orca] 狂热斩击：召唤 {toSummon.Count} 张剑到手牌"
                   + $"（{string.Join("、", toSummon.Select(s => s.Id.Entry))}）", 2);
        }

        // ③ 以**狂躁方式**打出**每一把**剑（含原本就在手牌里的那本）
        foreach (var sword in swords)
        {
            Log.Info($"[Orca] 狂热斩击·诊断：{sword.Id.Entry} pile={sword.Pile?.Type} "
                   + $"bonus={SelfHitOf(sword)} 奥卡 {me.CurrentHp}/{me.MaxHp} 格挡 {me.Block}", 2);

            if (sword.Pile?.Type != PileType.Hand)
            {
                Log.Warn($"[Orca] 狂热斩击：{sword.Id.Entry} 不在手牌（当前 {sword.Pile?.Type}）⇒ 跳过", 2);
                continue;
            }

            int selfHit = SelfHitOf(sword);                        // ★ 先取附加（打完后数字不变，但读在前面更直观）
            await CardCmd.AutoPlay(ctx, sword, null);
            Log.Info($"[Orca] 狂热斩击：以狂躁方式打出【{sword.Id.Entry}】", 2);

            // ★★ 2026-11-04 改版：**这一斩同时扫到场上所有人（包括奥卡自己）**。
            //    走伤害管线（不是卖血）⇒ 格挡先吃、易伤会放大、银龙血统计入"受到伤害"。
            if (selfHit > 0)
            {
                await DamageCmd.Attack(selfHit).FromCard(this, play).Targeting(me)
                    .WithHitFx("vfx/vfx_attack_slash", null, null)
                    .Execute(ctx);
                Log.Info($"[Orca] 狂热斩击：同一斩扫到奥卡自己 {selfHit} 点（当前 {me.CurrentHp}/{me.MaxHp}，格挡 {me.Block}）", 2);
            }
        }
    }

    /// <summary>敲后**去除虚无**。</summary>
    protected override void OnUpgrade() => CardCmd.RemoveKeyword(this, CardKeyword.Ethereal);
}