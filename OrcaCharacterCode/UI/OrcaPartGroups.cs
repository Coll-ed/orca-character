using System;

namespace OrcaCharacter;

/// <summary>
///     ★ 可调透明度的**部位分组**（面板上一行一组）。
///
///     <para>用户口径（2026-11-04）：「多加几个套件的透明度：角，衣服，装饰这类」→
///     随后修正：「**装饰整合到角那里**，然后**衣服不要和身体连在一起**」
///     ⇒ 现在是三组：纱 / 角+装饰 / 衣服；**身体件（胸/躯干）不进任何组**，保持原样。</para>
///
///     <para>部位名来自三套图集的真实 region 名（实据：`characterselect_ironclad.atlas` /
///     `ironclad.atlas` / `ironclad_shop.atlas`，槽位名与 region 名同名）。
///     ⇒ 这里是**唯一**的"哪个件属于哪一组"的映射，别在别处再抄一份。</para>
/// </summary>
internal enum OrcaPartGroup
{
    /// <summary>黑纱（婚纱外层薄纱/面纱）。</summary>
    Veil = 0,

    /// <summary>角 **+ 装饰**（带子/蝴蝶结/发饰/护甲片/袜带/剑饰 —— 用户 2026-11-04 合并）。</summary>
    Horn = 1,

    /// <summary>衣服（裙、胸甲、斗篷等；**不含身体件**）。</summary>
    Dress = 2,
}

internal static class OrcaPartGroups
{
    /// <summary>分组总数（面板按它循环建行）。</summary>
    internal const int Count = 3;

    internal static OrcaPartGroup At(int index) => (OrcaPartGroup)index;

    /// <summary>面板上显示的名字。</summary>
    internal static string Label(OrcaPartGroup g) => g switch
    {
        OrcaPartGroup.Veil => "纱透明度",
        OrcaPartGroup.Horn => "角·装饰透明度",
        OrcaPartGroup.Dress => "衣服透明度",
        _ => "透明度",
    };

    /// <summary>落盘用的键（存档里写成 <c>veil=0;horn=1;dress=1</c>）。</summary>
    internal static string Key(OrcaPartGroup g) => g switch
    {
        OrcaPartGroup.Veil => "veil",
        OrcaPartGroup.Horn => "horn",
        OrcaPartGroup.Dress => "dress",
        _ => "other",
    };

    /// <summary>
    ///     键 → 分组。<c>decor</c> 是**旧版键**（装饰曾单独一组）⇒ 归到 Horn，
    ///     这样老存档里调过的装饰值不会丢，仍作用在"角·装饰"上。
    /// </summary>
    internal static bool TryParseKey(string key, out OrcaPartGroup group)
    {
        for (int i = 0; i < Count; i++)
        {
            var g = At(i);
            if (string.Equals(Key(g), key, StringComparison.OrdinalIgnoreCase))
            {
                group = g;
                return true;
            }
        }

        if (string.Equals(key, "decor", StringComparison.OrdinalIgnoreCase))
        {
            group = OrcaPartGroup.Horn;      // ★ 旧键兼容：装饰已并入角
            return true;
        }

        group = OrcaPartGroup.Veil;
        return false;
    }

    /// <summary>
    ///     每组的目标件名（region 名 = 槽位名）。三套场景命名不同，所以同组里会同时出现
    ///     `WD_*`（婚纱）、`N_*`（便服/战斗）、`A-/B-*`（商店）。
    /// </summary>
    internal static readonly string[][] Names =
    {
        // ── Veil：薄纱 / 面纱 ─────────────────────────────────
        new[]
        {
            "WD_Skirt_inner", "WD_Dress_Middle", "B-Voile", "B-SkirtInside",
        },

        // ── Horn：角 + 装饰（用户 2026-11-04：「装饰整合到角那里」）──
        new[]
        {
            // 角
            "LeftHorn", "N_RightHorn", "WD_RightHorn",
            "WD_RightHorn_S1", "WD_RightHorn_S2", "WD_RightHorn_S3", "WD_RightHorn_S4",
            "LeftHorn0", "LeftHorn1", "RightHorn0", "RightHorn1",
            // 装饰：带子 / 发饰 / 披风 / 蝴蝶结 / 袜带 / 剑饰
            "WD_Tape1", "WD_Tape2", "WD_Tape3", "WD_Tape4",
            "N_HairScarf1", "N_HairScarf2",
            "N_Cloak1", "N_Cloak2", "N_Cloak3",
            "SP1",
            "A-Belt", "B-Belt", "B-Bow0", "B-Bow1",
            "B-strap", "B-strap2", "B-strap3", "B-strap4",
            "B-ADD-Left-bandage", "B-ADD-Right-bandage",
            "B-SwordFlower",
            "N_Body_Armor1", "N_Body_Armor2", "N_Body_Armor3", "N_Body_Armor4",
            "N_Body_ArmorUnder1", "N_Body_ArmorUnder2", "N_Body_ArmorUnder3",
        },

        // ── Dress：衣服（★ 不含身体件：WD_Body* / WD_Breast_* / B-Chest / B-Body-Lower）──
        new[]
        {
            "WD_Dress", "WD_Dress_Back", "WD_Dress_L2", "WD_Dress_L3", "WD_Dress_R2", "WD_Dress_R3",
            "N_Body_Skirt",
            "N_Clothes1", "N_Clothes2",
            "N_Skirt", "N_Skirt1", "N_Skirt2", "N_Skirt3", "N_Skirt4", "N_Skirt5", "N_Skirt6",
            "WD_Skirt1", "WD_Skirt2_Left", "WD_Skirt2_Right", "WD_Skirt3_Left", "WD_Skirt3_Right",
            "WD_Skirt_Back",
            "A-Skirt", "A-SkirtArmor0", "A-SkirtArmor1", "A-SkirtArmor2", "A-SkirtArmor3",
            "A-SkirtArmor4", "A-SkirtArmor5", "A-SkirtArmor6",
            "B-Skirt0", "B-Skirt1", "B-LeftSkirt0", "B-LeftSkirt1", "B-RightSkirt0", "B-RightSkirt1",
        },
    };

    /// <summary>名字 → 分组（找不到返回 null：表示不归我们管，保持原样 —— 身体件就走这条）。</summary>
    internal static OrcaPartGroup? GroupOf(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;

        for (int i = 0; i < Count; i++)
        {
            var list = Names[i];
            for (int k = 0; k < list.Length; k++)
            {
                if (string.Equals(list[k], name, StringComparison.Ordinal)) return At(i);
            }
        }
        return null;
    }
}
