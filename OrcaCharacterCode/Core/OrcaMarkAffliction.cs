using System;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;

namespace OrcaCharacter;

/// <summary>
///     ★★ **【印记】的卡面美术**（权威 `卡牌包3.txt` L11：
///     <i>"带有印记的卡牌无法被打出（女王的魂缚，但是美术色变为红色）"</i>）。
///
///     <para><b>做法（用户 2026-12-09 裁定："用工作区里面那套染色流程"）</b>：
///     <list type="number">
///       <item>底图 = 官方 pck 里的 <c>ui_card_bound_main.png</c>（就是「女王的魂缚」那张铁链，
///         1024×1024，WebP 格式可解码）—— 用 <c>tools/pcktool.py</c> 取出、<c>tools/ctex.py</c> 解码；</item>
///       <item>染色 = 工作区的 <c>tools/recolor.py</c>（保亮度双色调 <c>out = dark + lum*(light-dark)</c>），
///         端点抄 <c>tools/palette.json</c> 的 **plate 主题红**（mid #520C0E → 提亮到 #C42028）；</item>
///       <item>入库 = <c>tools/make_icon.py</c>（四件套：png + .import + ctex + .tres，
///         region 严格等于真实尺寸 1024×1024），随后让 MegaDot <c>--headless --import</c> 接管 .import；</item>
///       <item>显示 = 本 <see cref="AfflictionModel" /> + 手写场景
///         <c>scenes/cards/overlays/afflictions/orca_mark_affliction.tscn</c>
///         （一个 Control + TextureRect，铺满卡面）。</item>
///     </list></para>
///
///     <para>⚠️ <b>为什么必须自建场景而不是覆写 <c>OverlayPath</c></b>：反射实测
///     <c>AfflictionModel.OverlayPath</c> / <c>CreateOverlay</c> / <c>HasOverlay</c>
///     **都不是 virtual** ⇒ 子类改不了；<c>OverlayPath</c> 的取值是按 Id 约定拼出来的
///     （官方 <c>Bound</c> → <c>res://scenes/cards/overlays/afflictions/bound.tscn</c>，
///     而那个场景内部实例化的是 <c>scenes/vfx/ui/card/afflictions/bound/…tscn</c> 动画 VFX）。
///     ⇒ 我们的类名定为 <c>OrcaMarkAffliction</c>（Id <c>ORCA_MARK_AFFLICTION</c>），
///     对应场景名 <c>orca_mark_affliction.tscn</c>，由我们自己的 pck 提供（静态图，不做动画）。</para>
///
///     <para>⚠️ <b>与「无法被打出」的分工</b>：不可打出**不是**这个 affliction 给的
///     （<c>AfflictionModel</c> 上没有任何 IsPlayable 类成员），而是
///     <see cref="OrcaCardMark" /> 挂的 <c>CardKeyword.Unplayable</c>。
///     本类**只负责美术与浮窗文案** ⇒ 即使它哪天加载失败，印记的机制照旧生效。</para>
/// </summary>
public sealed class OrcaMarkAffliction : AfflictionModel
{
    /// <summary>任意卡牌类型都可以盖章（印记会落在技能/攻击/能力上）。</summary>
    public override bool CanAfflictCardType(CardType cardType) => true;

    /// <summary>
    ///     ★ 必须为 true：印记的施加顺序是"先挂 <c>Unplayable</c>、再盖章"（见
    ///     <see cref="OrcaCardMark.Mark" />），原版默认会拒绝给"已经不可打出"的牌施加 affliction
    ///     ⇒ 不开这个开关，红链子一张都贴不上。
    /// </summary>
    public override bool CanAfflictUnplayableCards => true;

    /// <summary>不叠层：一张牌只有一个印记。</summary>
    public override bool IsStackable => false;

    /// <summary>施加成功时记一条日志（便于实机排查"红链子有没有真的贴上"）。</summary>
    public override void AfterApplied()
    {
        try
        {
            OrcaLog.Info($"[Orca] 印记：{Card?.Id.Entry} 已盖上红色魂缚标记", 2);
        }
        catch (Exception ex)
        {
            OrcaLog.Warn($"[Orca] 印记：盖章日志失败（不影响机制）：{ex.Message}");
        }
    }
}
