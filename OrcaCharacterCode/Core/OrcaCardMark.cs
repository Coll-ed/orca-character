using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;

namespace OrcaCharacter;

/// <summary>
///     ★★ **【印记】**（卡牌级标记，权威 `卡牌包3.txt` 的「学海为锋 / 解」两条）。
///
///     <para>权威原文：
///     <list type="bullet">
///       <item>学海为锋：<i>"将手牌中所有魔典牌与龙剑本体卡牌附加印记，带有印记的卡牌无法被打出
///         （女王的魂缚，但是美术色变为红色）"</i>；</item>
///       <item>解：<i>"所有附加印记的卡牌全部消耗"</i>。</item>
///     </list></para>
///
///     <para><b>为什么用 <c>CardKeyword.Unplayable</c> 而不是自建 Affliction</b>：
///     反编译 <c>sts2.dll</c> 的 <c>UnplayableReason</c> 枚举只有
///     <c>None / HasUnplayableKeyword / BlockedByHook / BlockedByCardLogic / 能量·星费不足 / 无存活队友</c>
///     ⇒ 「无法被打出」的唯一**原生**判据就是 <c>CardKeyword.Unplayable</c>。
///     自建 <c>AfflictionModel</c> 虽然能做红色 overlay，但它**不提供**"不可打出"的判定点
///     （<c>AfflictionModel</c> 上没有 <c>IsPlayable</c> 一类的成员），
///     ⇒ 机制必须落在关键词上，美术另说（见下方"已知缺口"）。</para>
///
///     <para>⚠️ <b>已知缺口（如实记录，不粉饰）</b>：权威括号里那句"美术色变为红色"**没有实现** ——
///     卡面上的印记目前表现为原版「不可打出」那套标记，**不是红色魂缚**。
///     要真正做到红色 overlay 需要一张 overlay 贴图 + 一个自建 affliction 的 <c>OverlayPath</c>，
///     属于美术侧工作，未在本轮范围内。</para>
///
///     <para>⚠️ <b>必须清理</b>：关键词挂在 <c>CardModel</c> 上，而卡牌模型是**跨战斗存活**的
///     （战斗结束只是把牌放回牌组）⇒ 战斗结束时不清印记，牌组里那几张牌会**永久不可打出**。
///     清理点见 <see cref="ClearAll" /> 的调用方（<see cref="OrcaBloodline" /> 的 <c>AfterCombatEnd</c>，
///     起始遗物必然存在，是全场唯一稳的收尾钩子）。</para>
/// </summary>
internal static class OrcaCardMark
{
    /// <summary>当前带印记的卡（引用相等；同一张牌不会重复入表）。</summary>
    private static readonly HashSet<CardModel> Marked = new();

    /// <summary>当前带印记的卡数量。</summary>
    internal static int Count => Marked.Count;

    /// <summary>当前带印记的卡（快照，供结算时遍历）。</summary>
    internal static IReadOnlyList<CardModel> Snapshot() => Marked.ToList();

    /// <summary>
    ///     给一张牌打上【印记】：入表 + 挂 <c>CardKeyword.Unplayable</c>。
    ///     已经带印记的牌直接返回（幂等）。
    /// </summary>
    internal static void Mark(CardModel card)
    {
        if (card == null) return;
        if (!Marked.Add(card)) return;

        try
        {
            // ★ 先挂关键词（机制：真的打不出），再盖 affliction（美术：红色魂缚）。
            //   顺序不能反 —— 反过来的话 Unplayable 是后加的，视觉与机制会不同步。
            CardCmd.ApplyKeyword(card, new[] { CardKeyword.Unplayable });
            OrcaLog.Info($"[Orca] 印记：{card.Id.Entry} 已附加（不可打出）", 2);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 印记：给 {card.Id.Entry} 挂不可打出失败：{ex.Message}");
        }

        ApplyMarkVisual(card);
    }

    /// <summary>
    ///     盖上**红色魂缚**那张美术（<see cref="OrcaMarkAffliction" />）。
    ///     ★ 整段独立 try/catch：美术挂了也绝不能影响"打不出"这条机制。
    /// </summary>
    private static void ApplyMarkVisual(CardModel card)
    {
        try
        {
            CardCmd.Afflict<OrcaMarkAffliction>(card, 1m);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 印记：{card.Id.Entry} 盖红色标记失败（机制不受影响）：{ex.Message}");
        }
    }

    /// <summary>摘掉一张牌的【印记】（入表移除 + 摘关键词）。</summary>
    internal static void Unmark(CardModel card)
    {
        if (card == null || !Marked.Remove(card)) return;

        try
        {
            CardCmd.RemoveKeyword(card, new[] { CardKeyword.Unplayable });
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 印记：摘 {card.Id.Entry} 的不可打出失败：{ex.Message}");
        }

        // ★ 红色标记一起摘（ClearAffliction 是同步的 void，内部自己兜底）
        try
        {
            CardCmd.ClearAffliction(card);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 印记：摘 {card.Id.Entry} 的红色标记失败（不影响机制）：{ex.Message}");
        }
    }

    /// <summary>
    ///     摘掉**全部**印记（战斗结束 / 新战斗开始时调用）。
    ///     这是防"牌组被永久锁死"的唯一保险，任何提前 return 都不允许。
    /// </summary>
    internal static void ClearAll(string why)
    {
        if (Marked.Count == 0) return;

        var all = Marked.ToList();
        Marked.Clear();
        foreach (var card in all) Unmark(card);

        OrcaLog.Info($"[Orca] 印记：{why} ⇒ 已清除 {all.Count} 张",
            2);
    }

    // ── 体系判定（权威里的"魔典牌 / 龙剑本体"）────────────────────────────
    //
    //  ★ 判据用**卡牌自己的体系标签**（OrcaCard.OrbForm），而不是逐张 OfType：
    //    以后往某个体系里加牌，这些判定自动跟着走，不需要回来改三处。

    /// <summary>是不是【魔典】体系的牌（OrcaCard.OrbForm == Codex）。</summary>
    internal static bool IsCodex(CardModel? card) => card is OrcaCard { OrbForm: OrcaOrbForm.Codex };

    /// <summary>
    ///     是不是**龙剑本体**（嗜血龙剑）。魔剑（先古）**不算** ——
    ///     权威凡提到"龙剑本体"都指被古老牙齿转换**之前**的那张。
    /// </summary>
    internal static bool IsBloodSword(CardModel? card) => card is OrcaBloodSword;

    /// <summary>是不是【剑】体系的牌（OrcaCard.OrbForm == Sword，含龙剑/魔剑与所有剑系卡）。</summary>
    internal static bool IsSwordFamily(CardModel? card) => card is OrcaCard { OrbForm: OrcaOrbForm.Sword };

    /// <summary>是不是【魔典】或**龙剑本体** —— 学海为锋打印记的那两类。</summary>
    internal static bool IsCodexOrBloodSword(CardModel? card) => IsCodex(card) || IsBloodSword(card);
}
