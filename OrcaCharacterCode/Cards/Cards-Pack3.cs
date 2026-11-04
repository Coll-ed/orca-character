using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.ValueProps;

namespace OrcaCharacter;

// ═══════════════════════════════════════════════════════════════════════
//  卡牌扩充第三版（权威：`奥卡卡包集\卡牌包3\卡牌包3.txt`）
//  ★ 枚举值：CardType Attack=1；CardRarity Common=2；TargetType AnyEnemy=2
// ═══════════════════════════════════════════════════════════════════════

/// <summary>
///     ★ 渴血猩剑（1 费 · **魔剑** · 攻击 · 白卡 Common · 任一敌人；权威 L1-4）。
///
///     <para>效果＝选择消耗一张手牌 → 对一名敌人造成 8 点伤害（敲后 12），
///     并把**实际未被格挡伤害**的 50%（向下取整）存入【嗜血魔剑】的伤害附加。</para>
///
///     <para>★ 口径（2026-11-04 定）：
///     ① 基数是 <c>DamageResult.UnblockedDamage</c>，**不是面板伤害**（高格挡敌人不能白嫖）；
///     ② 手牌没有可消耗的牌 ⇒ 只造成伤害、不给附加，不报错；
///     ③ 未携带魔剑 ⇒ <see cref="OrcaSwordBonus.Add" /> 返回空表，只造成伤害并记日志；
///     ④ 消耗的是**手牌里的一张**，本牌自身不带 Exhaust。</para>
/// </summary>
public sealed class OrcaThirstySword : OrcaCard
{
    /// <summary>基础伤害（权威 L3：8 点）。</summary>
    private const decimal BaseDamage = 8m;

    /// <summary>敲后增量（权威 L2：敲后 12 点 ⇒ 8 + 4）。</summary>
    private const decimal UpgradedDamageBonus = 4m;

    /// <summary>伤害转附加的比例（权威 L3：50%，向下取整）。</summary>
    private const double BonusRatio = 0.5;

    /// <summary>★ 魔剑体系（打出后能量球切剑形）。</summary>
    public override OrcaOrbForm OrbForm => OrcaOrbForm.Sword;

    /// <summary>1 费 · Attack · Common · AnyEnemy。</summary>
    public OrcaThirstySword() : base(1, (CardType)1, (CardRarity)2, (TargetType)2) { }

    /// <summary>占位美术：卡图未画前先借用嗜血龙剑立绘（同为 1216×832）。卡图到位后删掉本行即可。</summary>
    public override string PortraitPath => "res://images/packed/card_portraits/orca/blood_sword.png";  // hardcode-ok: 占位美术，卡图到位即删

    protected override IEnumerable<DynamicVar> CanonicalVars => new[] { new DamageVar(BaseDamage, (ValueProp)8) };

    protected override async Task OnPlay(PlayerChoiceContext ctx, CardPlay play)
    {
        // ① 选择消耗一张手牌（不消耗自己；可取消 ⇒ 取消就只打伤害）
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
        if (burned != null)
        {
            await CardCmd.Exhaust(ctx, burned, false, false);
            Log.Info($"[Orca] 渴血猩剑：消耗手牌 {burned.Id.Entry}", 2);
        }
        else
        {
            Log.Info("[Orca] 渴血猩剑：没有可消耗的手牌 ⇒ 只造成伤害，不给附加", 2);
        }

        // ② 对目标造成伤害
        var target = play.Target;
        if (target == null)
        {
            Log.Warn("[Orca] 渴血猩剑：没有目标 ⇒ 本次不结算", 2);
            return;
        }

        var attack = DamageCmd.Attack(DynamicVars.Damage.BaseValue).FromCard(this, play)
            .Targeting(target)
            .WithHitFx("vfx/vfx_attack_slash", null, null);
        await attack.Execute(ctx);

        // ③ 实际未被格挡伤害的 50%（向下取整）存入魔剑
        int unblocked = attack.Results.SelectMany(r => r).Sum(r => r.UnblockedDamage);
        int gain = (int)Math.Floor(unblocked * BonusRatio);
        if (gain <= 0)
        {
            Log.Info($"[Orca] 渴血猩剑：未被格挡伤害 {unblocked} ⇒ 附加 +0（不生效）", 2);
            return;
        }

        // ★★ 2026-11-04 实机修正：原来写死 <c>BloodBlade</c>（魔剑），但普通局携带的是**龙剑**
        //    （魔剑要「古老牙齿」转换）⇒ Add 找不到目标、返回空 ⇒ 玩家看到"打了伤害却没加附加"。
        //    改为 <see cref="OrcaSwordBonus.OrcaSwordPick.Both" />：**有什么剑就喂什么剑**
        //    （只有龙剑 ⇒ 只喂龙剑；只有魔剑 ⇒ 只喂魔剑；两把都在 ⇒ 都加）。
        const OrcaSwordBonus.OrcaSwordPick pick = OrcaSwordBonus.OrcaSwordPick.Both;
        var hits = OrcaSwordBonus.Add(Owner, gain, pick);
        if (hits.Count == 0)
        {
            Log.Info($"[Orca] 渴血猩剑：算得附加 +{gain}，但**未携带任何剑** ⇒ 只造成伤害", 2);
            return;
        }

        Log.Info($"[Orca] 渴血猩剑：未被格挡 {unblocked} × 50% ⇒ +{gain} 存入{OrcaSwordBonus.Describe(hits, pick)}", 2);
        OrcaCardUi.Refresh(this);
    }

    /// <summary>敲后：8 → 12 点伤害。</summary>
    protected override void OnUpgrade() => DynamicVars.Damage.UpgradeValueBy(UpgradedDamageBonus);
}
