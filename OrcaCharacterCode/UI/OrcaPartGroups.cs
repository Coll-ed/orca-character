using System;

namespace OrcaCharacter;

/// <summary>
///     ★ 可调透明度的**部位分组**（面板上一行一组；用户 2026-11-04：「多加几个套件的透明度：角，衣服，装饰这类」）。
///
///     <para>部位名来自三套图集的真实 region 名（实据：`characterselect_ironclad.atlas` /
///     `ironclad.atlas` / `ironclad_shop.atlas`，槽位名与 region 名同名）。
///     ⇒ 这里是**唯一**的"哪个件属于哪一组"的映射，别在别处再抄一份。</para>
/// </summary>
internal enum OrcaPartGroup
{
    /// <summary>黑纱（既有的那一组：婚纱外层薄纱/面纱）。</summary>
    Veil = 0,

    /// <summary>角。</summary>
    Horn = 1,

    /// <summary>衣服（裙、胸甲、斗篷等）。</summary>
    Dress = 2,

    /// <summary>装饰（带子、蝴蝶结、发饰、护甲片、袜带等）。</summary>
    Decor = 3,
}

internal static class OrcaPartGroups
{
    /// <summary>分组总数（面板按它循环建行）。</summary>
    internal const int Count = 4;

    internal static OrcaPartGroup At(int index) => (OrcaPartGroup)index;

    /// <summary>面板上显示的名字。</summary>
    internal static string Label(OrcaPartGroup g) => g switch
    {
        OrcaPartGroup.Veil => "纱透明度",
        OrcaPartGroup.Horn => "角透明度",
        OrcaPartGroup.Dress => "衣服透明度",
        OrcaPartGroup.Decor => "装饰透明度",
        _ => "透明度",
    };

    /// <summary>落盘用的键（存档里写成 <c>veil=0;horn=1;dress=1;decor=1</c>）。</summary>
    internal static string Key(OrcaPartGroup g) => g switch
    {
        OrcaPartGroup.Veil => "veil",
        OrcaPartGroup.Horn => "horn",
        OrcaPartGroup.Dress => "dress",
        OrcaPartGroup.Decor => "decor",
        _ => "other",
    };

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
        group = OrcaPartGroup.Veil;
        return false;
    }

    /// <summary>
    ///     每组的目标件名（region 名 = 槽位名）。**三套场景各有一部分**，所以同一个组里会同时有
    ///     `WD_*`（婚纱）、`N_*`（便服/战斗）、`A-/B-*`（商店）三类前缀。
    /// </summary>
    internal static readonly string[][] Names =
    {
        // Veil —— 既有的薄纱/面纱（战斗 WD_Skirt_inner / 选人 WD_Dress_Middle / 商店 B-Voile、B-SkirtInside）
        new[]
        {
            "WD_Skirt_inner", "WD_Dress_Middle", "B-Voile", "B-SkirtInside",
        },

        // Horn —— 角（战斗/选人/商店三套命名都不同）
        new[]
        {
            "LeftHorn", "N_RightHorn", "WD_RightHorn",
            "WD_RightHorn_S1", "WD_RightHorn_S2", "WD_RightHorn_S3", "WD_RightHorn_S4",
            "LeftHorn0", "LeftHorn1", "RightHorn0", "RightHorn1",
        },

        // Dress —— 衣服（裙 / 胸 / 披风）
        new[]
        {
            "WD_Dress", "WD_Dress_Back", "WD_Dress_L2", "WD_Dress_L3", "WD_Dress_R2", "WD_Dress_R3",
            "N_Body_Skirt", "N_Clothes1", "N_Clothes2",
            "N_Skirt", "N_Skirt1", "N_Skirt2", "N_Skirt3", "N_Skirt4", "N_Skirt5", "N_Skirt6",
            "WD_Skirt1", "WD_Skirt2_Left", "WD_Skirt2_Right", "WD_Skirt3_Left", "WD_Skirt3_Right",
            "WD_Skirt_Back", "WD_Body", "WD_Body_Back", "WD_Breast_L", "WD_Breast_R",
            "A-Skirt", "A-SkirtArmor0", "A-SkirtArmor1", "A-SkirtArmor2", "A-SkirtArmor3",
            "A-SkirtArmor4", "A-SkirtArmor5", "A-SkirtArmor6",
            "B-Skirt0", "B-Skirt1", "B-LeftSkirt0", "B-LeftSkirt1", "B-RightSkirt0", "B-RightSkirt1",
            "B-Chest", "B-Body-Lower",
        },

        // Decor —— 装饰（带子 / 蝴蝶结 / 发饰 / 护甲片 / 袜带 / 剑饰）
        new[]
        {
            "WD_Tape1", "WD_Tape2", "WD_Tape3", "WD_Tape4",
            "N_HairScarf1", "N_HairScarf2",
            "N_Cloak1", "N_Cloak2", "N_Cloak3",
            "SP1",
            "A-Belt", "B-Belt", "B-Bow0", "B-Bow1",
            "B-strap", "B-strap2", "B-strap3", "B-strap4",
            "B-ADD-Left-bandage", "B-ADD-Right-bandage",
            "B-SwordFlower", "N_Body_Armor1", "N_Body_Armor2", "N_Body_Armor3", "N_Body_Armor4",
            "N_Body_ArmorUnder1", "N_Body_ArmorUnder2", "N_Body_ArmorUnder3",
        },
    };

    /// <summary>名字 → 分组（找不到返回 null：表示不归我们管，保持原样）。</summary>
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
