#!/usr/bin/env python3
"""技能自检：front matter / 引用完整性 / 脚本语法 / 版本一致性。
用法: python validate_skill.py [--skill-dir <目录>]（默认取脚本所在技能的根）
退出码 0 通过，1 失败。发布前与修改技能后运行。
"""
import argparse
import pathlib
import py_compile
import re
import sys

passed = failed = 0


def check(ok, label, extra=""):
    global passed, failed
    print(("PASS " if ok else "FAIL ") + label + (f"  {extra}" if extra else ""))
    if ok:
        passed += 1
    else:
        failed += 1


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--skill-dir", default=None)
    args = ap.parse_args()
    root = pathlib.Path(args.skill_dir) if args.skill_dir else pathlib.Path(__file__).resolve().parent.parent
    skill = root / "SKILL.md"
    check(skill.is_file(), "SKILL.md exists", str(skill))
    if not skill.is_file():
        return 1
    text = skill.read_text(encoding="utf-8")
    check(text.startswith("---\n") or text.startswith("---\r\n"), "front matter at first line")
    m = re.match(r"^---\r?\n(.*?)\r?\n---\r?\n", text, re.S)
    check(bool(m), "front matter closed")
    if not m:
        return 1
    fm = {}
    for line in m.group(1).splitlines():
        if ":" in line:
            k, v = line.split(":", 1)
            fm[k.strip()] = v.strip()
    check(fm.get("name") == root.name, "name matches directory", fm.get("name"))
    check(bool(re.fullmatch(r"[a-z][a-z0-9-]*", fm.get("name", ""))), "name lowercase-hyphen")
    check(len(fm.get("description", "")) >= 20, "description present")
    version = fm.get("version", "")
    check(bool(re.fullmatch(r"\d+\.\d+\.\d+", version)), "version semver x.y.z", version)
    check(fm.get("user-invocable") in ("true", "false"), "user-invocable lowercase bool")
    check("license" in fm, "license present")

    refs = sorted((root / "references").glob("*.md")) if (root / "references").is_dir() else []
    check(len(refs) >= 4, "references >= 4 (rpc + 3 pipelines)", len(refs))
    for name in ("rpc.md", "animation.md", "provider.md", "tools.md"):
        check((root / "references" / name).is_file(), f"references/{name} exists")
    # SKILL.md 引用的每个 references/scripts 路径都必须存在
    for rel in re.findall(r"`((?:references|scripts)/[A-Za-z0-9_.-]+)`", text):
        if rel.startswith("scripts/") and not (root / rel).is_file():
            # 仓库级脚本（如 scripts/publish.ps1）不在技能目录内，跳过存在性检查
            continue
        check((root / rel).is_file(), f"linked path exists: {rel}")
    # 引用文档之间的交叉引用也必须存在
    for ref in refs:
        for rel in re.findall(r"`((?:references/)?[a-z]+\.md)`", ref.read_text(encoding="utf-8")):
            target = root / "references" / pathlib.Path(rel).name
            check(target.is_file(), f"{ref.name} cross-ref exists: {rel}")

    scripts = sorted((root / "scripts").glob("*.py")) if (root / "scripts").is_dir() else []
    check(len(scripts) >= 3, "scripts >= 3", len(scripts))
    for s in scripts:
        try:
            py_compile.compile(str(s), doraise=True)
            check(True, f"py_compile {s.name}")
        except py_compile.PyCompileError as e:
            check(False, f"py_compile {s.name}", str(e))

    # 管线引用中的 role 与 SKILL.md 速览表一致
    for role in ("animation", "provider", "tools"):
        ref = root / "references" / f"{role}.md"
        if ref.is_file():
            check(f"role={role}" in ref.read_text(encoding="utf-8"), f"{role}.md declares role={role}")

    print(f"\n{passed} passed, {failed} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())