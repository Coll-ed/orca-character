#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""check-icon-uids —— 校验「power 图标四件套」的 uid 链是否自洽。

## 为什么需要这个检查

加一张 buff 图标的正确顺序是：

    tools/make_icon.py  →  MegaDot --headless --import  →  （必要时）校 .tres 的 uid

中间那步是引擎重导：它会**重新分配 PNG 的 uid 并改写 .import**，
而 `make_icon` 写 `.tres` 时用的是它自己的 uid 约定
⇒ `.tres` 里的 `ext_resource uid` 会变成**陈旧值**。
陈旧 uid 在编辑器里通常还能靠 `path=` 兜底，但打进 `.pck` 后只剩 path 兜底一条路，
属于"看着能跑、坏起来没线索"的那类隐患（2026-12-09 实测踩过一次，16 个 .tres 全是陈旧 uid）。

## 它检查三件事（任一不满足即 FAIL）

1. `.tres` 里 ext_resource 的 uid == 对应 PNG `.import` 里的 uid；
2. `.import` 声明的 ctex 产物**确实存在**（在 `.godot/imported/`）；
3. （给了 `--pck` 时）包里那份 `.tres` 与工作区文件**逐字节一致** —— 证明修复真的出包了。

## 用法

    python tools/check-icon-uids.py                      # 只检查
    python tools/check-icon-uids.py --fix                # 把陈旧的 uid 就地改成实值
    python tools/check-icon-uids.py --pck "D:\\...\\mods\\奥卡角色-Orca\\OrcaCharacter.pck"

退出码：0 = 全通过，1 = 有问题（`--fix` 之后应变成 0）。

> 2026-12-09 实测：本仓库 50 个 buff 图标 `.tres` 里有 **31 个**（全是历史遗留，
> 不是我这一轮加的）uid 陈旧；补上 `--fix` 后全部对齐。
> 这也反过来说明：**陈旧 uid 在打包后并不会真的丢图**（path 兜底生效），
> 它是个"能跑但不该留着"的隐患 —— 所以本脚本的定位是防漂移，不是救火。
"""
from __future__ import annotations

import argparse
import hashlib
import os
import re
import sys

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

ROOT_DEFAULT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

ATLAS_DIR = os.path.join("images", "atlases", "power_atlas.sprites")
POWERS_DIR = os.path.join("images", "powers")
IMPORTED_DIR = os.path.join(".godot", "imported")

UID_IN_IMPORT = re.compile(r'uid="(uid://[^"]+)"')
CTEX_IN_IMPORT = re.compile(r'path="res://\.godot/imported/([^"]+)"')
# ext_resource 那一行里既取 uid 也取 path（path 决定它到底指向哪个 png）
EXT_RES = re.compile(r'\[ext_resource type="Texture2D" uid="([^"]+)" path="res://([^"]+)"')
# 只替换 ext_resource 行里的 uid 值（分组 1 = 前缀，3 = 结尾引号）
EXT_RES_UID = re.compile(r'(\[ext_resource type="Texture2D" uid=")[^"]+(")')
TRES_SELF_UID = re.compile(r'^\[gd_resource[^\]]*uid="([^"]+)"', re.MULTILINE)


def local_png_rel(res_path: str) -> str:
    """res://images/powers/x.png → images/powers/x.png（相对仓库根）。"""
    return res_path.replace("\\", "/")


def read(path: str) -> str:
    with open(path, encoding="utf-8") as f:
        return f.read()


def md5_of_file(path: str) -> str:
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", default=ROOT_DEFAULT, help="仓库根（默认脚本的上一级）")
    ap.add_argument("--pck", default=None, help="可选：部署的 .pck，用来验证包里那份 .tres")
    ap.add_argument("--fix", action="store_true", help="把陈旧的 ext uid 就地改成 .import 的真实值")
    args = ap.parse_args()

    root = args.root
    atlas_root = os.path.join(root, ATLAS_DIR)
    if not os.path.isdir(atlas_root):
        print(f"[FAIL] 找不到 {atlas_root}")
        return 1

    # 只查"指向 images/powers/*.png"的图集切片（＝我们的 buff 图标）
    targets = []
    for name in sorted(os.listdir(atlas_root)):
        if not name.endswith(".tres"):
            continue
        tres_path = os.path.join(atlas_root, name)
        text = read(tres_path)
        m = EXT_RES.search(text)
        if not m:
            continue
        ext_uid, res_path = m.group(1), m.group(2)
        if not res_path.startswith("images/powers/") or not res_path.endswith(".png"):
            continue
        targets.append((name, tres_path, ext_uid, res_path))

    if not targets:
        print("[FAIL] 一个 buff 图标 .tres 都没扫到（路径规则变了？）")
        return 1

    pck_entries = None
    pck_file = None
    if args.pck:
        if not os.path.isfile(args.pck):
            print(f"[FAIL] 找不到 pck：{args.pck}")
            return 1
        import pcktool  # 本地打包器自带读取器

        header, entries = pcktool.read_index(args.pck)
        pck_entries = {e.path: e for e in entries}
        pck_file = open(args.pck, "rb")
        print(f"[pck] {args.pck}\n      条目 {len(pck_entries)} / file_base {header['file_base']}")

    bad = 0
    shipped_bad = 0
    checked = 0
    fixed = 0

    for name, tres_path, ext_uid, res_path in targets:
        checked += 1
        imp_path = os.path.join(root, local_png_rel(res_path) + ".import")
        label = f"{name:<44}"

        if not os.path.isfile(imp_path):
            print(f"[FAIL] {label} 缺少 .import：{local_png_rel(res_path)}.import")
            bad += 1
            continue

        imp_text = read(imp_path)
        m_uid = UID_IN_IMPORT.search(imp_text)
        m_ctex = CTEX_IN_IMPORT.search(imp_text)
        if not m_uid or not m_ctex:
            print(f"[FAIL] {label} .import 里取不到 uid 或 ctex 路径")
            bad += 1
            continue

        real_uid = m_uid.group(1)
        ctex_rel = m_ctex.group(1)

        # ① uid 链
        if ext_uid != real_uid:
            if args.fix:
                text = read(tres_path)
                patched, n = EXT_RES_UID.subn(
                    lambda mm: mm.group(1) + real_uid + mm.group(2), text, count=1)
                if n == 1:
                    with open(tres_path, "w", encoding="utf-8", newline="\n") as f:
                        f.write(patched)
                    print(f"[FIX ] {label} {ext_uid} → {real_uid}")
                    fixed += 1
                    ext_uid = real_uid
                else:
                    print(f"[FAIL] {label} 想修但没匹配到 ext_resource 行")
                    bad += 1
                    continue
            else:
                print(f"[FAIL] {label} uid 陈旧：tres={ext_uid} import={real_uid}")
                bad += 1
                continue

        # ② ctex 产物存在
        ctex_path = os.path.join(root, IMPORTED_DIR, ctex_rel)
        if not os.path.isfile(ctex_path):
            print(f"[FAIL] {label} 缺产物 {IMPORTED_DIR}/{ctex_rel}")
            bad += 1
            continue

        # ③ 包里那份 .tres 与工作区一致
        if pck_entries is not None:
            entry_key = (ATLAS_DIR + "/" + name).replace("\\", "/")
            entry = pck_entries.get(entry_key)
            if entry is None:
                print(f"[FAIL] {label} 包里没有 {entry_key}")
                shipped_bad += 1
                continue
            pck_file.seek(0)
            header_base = pcktool.read_index(args.pck)[0]["file_base"]
            pck_file.seek(header_base + entry.offset)
            blob = pck_file.read(entry.size)
            if hashlib.md5(blob).hexdigest() != md5_of_file(tres_path):
                print(f"[FAIL] {label} 包里的 .tres 与工作区不一致（没出包？）")
                shipped_bad += 1
                continue

        print(f"[ OK ] {label} uid={real_uid}")

    if pck_file is not None:
        pck_file.close()

    print()
    print(f"检查 {checked} 个 buff 图标 .tres：uid 链/产物 失败 {bad}，出包一致性 失败 {shipped_bad}"
          + (f"，已修复 {fixed}" if args.fix else ""))
    return 0 if (bad == 0 and shipped_bad == 0) else 1


if __name__ == "__main__":
    raise SystemExit(main())
