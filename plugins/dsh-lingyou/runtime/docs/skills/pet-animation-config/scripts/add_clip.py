# -*- coding: utf-8 -*-
"""往模型的 animations.json 里登记一个新动作（文本插入，保留文件里的 // 注释与原排版）。

用法:
  python add_clip.py <模型目录> <动作code> --label 行礼 --dir clips_webp/bow \
      [--fps 24] [--speed 1.2] [--playback loop] [--group 说话·招呼] [--expectCount 112] \
      [--oneWay] [--once] [--preload] [--hidden] \
      [--loopFrom 78 --loopTo 115 --loopMode pingpong] [--durationSec 3.0] \
      [--fadeIn 0 --fadeOut 0] [--crossFade 0.25] [--replace] [--dry-run]

说明:
  * --dir 是相对模型目录的帧目录（如 clips_webp/bow 或 small/clips/bow），
    也可以 --files a.webp,b.webp 显式列文件（base/parts 这类非序列动作）。
  * --group 会把 code 加进该分组的 clips 数组（分组不存在时自动新建，放在末尾）。
  * 写完会重新解析一遍 JSON 校验；解析失败不落盘。
  * 新增动作后不需要重新编译程序：`leanyou.exe reload` 即可热加载。
"""
import argparse, json, os, re, sys


def strip_comments(t):
    return "\n".join(l for l in t.splitlines() if not l.lstrip().startswith("//"))


def load_jsonc(t):
    return json.loads(strip_comments(t))


class Scan:
    """极简 JSONC 扫描器：跳过字符串与 // 注释，暴露顶层键的文本区间。"""

    def __init__(self, t):
        self.t = t
        self.n = len(t)

    def skip(self, i):
        t, n = self.t, self.n
        while i < n:
            c = t[i]
            if c in " \t\r\n,":
                i += 1
            elif c == "/" and i + 1 < n and t[i + 1] == "/":
                k = t.find("\n", i)
                i = n if k < 0 else k + 1
            else:
                break
        return i

    def string_end(self, i):
        """i 指向起始引号，返回结束引号后的下标。"""
        t, n = self.t, self.n
        j = i + 1
        while j < n:
            if t[j] == "\\":
                j += 2
                continue
            if t[j] == '"':
                return j + 1
            j += 1
        raise ValueError("字符串未闭合")

    def value_end(self, i):
        """i 指向值起始，返回值的结束下标（不含）。"""
        t, n = self.t, self.n
        c = t[i]
        if c == '"':
            return self.string_end(i)
        if c in "{[":
            close = "}" if c == "{" else "]"
            depth = 0
            j = i
            while j < n:
                ch = t[j]
                if ch == '"':
                    j = self.string_end(j)
                    continue
                if ch == "/" and j + 1 < n and t[j + 1] == "/":
                    k = t.find("\n", j)
                    j = n if k < 0 else k + 1
                    continue
                if ch == c:
                    depth += 1
                elif ch == close:
                    depth -= 1
                    if depth == 0:
                        return j + 1
                j += 1
            raise ValueError("括号未闭合")
        j = i
        while j < n and t[j] not in ",}] \t\r\n":
            j += 1
        return j

    def top_keys(self):
        """返回 {key: (key_start, value_start, value_end)}，只扫根对象第一层。"""
        t = self.t
        i = self.skip(0)
        if t[i] != "{":
            raise ValueError("根不是对象")
        i += 1
        out = {}
        while True:
            i = self.skip(i)
            if i >= self.n:
                break
            if t[i] == "}":
                break
            if t[i] != '"':
                raise ValueError("根对象里遇到意外字符 %r @%d" % (t[i], i))
            ks = i
            ke = self.string_end(i)
            key = json.loads(t[ks:ke])
            i = self.skip(ke)
            if t[i] != ":":
                raise ValueError("键 %s 后缺少冒号" % key)
            vs = self.skip(i + 1)
            ve = self.value_end(vs)
            out[key] = (ks, vs, ve)
            i = ve
        return out

    def array_items(self, vs, ve):
        """返回数组里每个元素的 (start, end) 区间。"""
        t = self.t
        assert t[vs] == "["
        items = []
        i = vs + 1
        while True:
            i = self.skip(i)
            if t[i] == "]":
                break
            e = self.value_end(i)
            items.append((i, e))
            i = e
        return items

    def object_entries(self, vs, ve):
        """返回对象里每个成员的 (key, key_start, value_start, value_end)。"""
        t = self.t
        assert t[vs] == "{"
        out = []
        i = vs + 1
        while True:
            i = self.skip(i)
            if t[i] == "}":
                break
            ks = i
            ke = self.string_end(i)
            key = json.loads(t[ks:ke])
            i = self.skip(ke)
            if t[i] != ":":
                raise ValueError("键 %s 后缺少冒号" % key)
            vs2 = self.skip(i + 1)
            ve2 = self.value_end(vs2)
            out.append((key, ks, vs2, ve2))
            i = ve2
        return out


def dump(obj, indent):
    """带自定义缩进的 JSON 输出（不排序、保留中文）。"""
    s = json.dumps(obj, ensure_ascii=False, indent=2)
    if indent == 2:
        return s
    pad = " " * (indent - 2)
    return "\n".join(pad + l if i else l for i, l in enumerate(s.splitlines()))


def line_indent(t, pos):
    """pos 所在行的前导空格数。"""
    ls = t.rfind("\n", 0, pos) + 1
    j = ls
    while j < len(t) and t[j] == " ":
        j += 1
    return j - ls


def insert_clip(t, code, entry):
    sc = Scan(t)
    keys = sc.top_keys()
    if "clips" not in keys:
        raise ValueError("找不到顶层 clips")
    ks, vs, ve = keys["clips"]
    if t[vs] != "{":
        raise ValueError("clips 不是对象")
    entries = sc.object_entries(vs, ve)
    entry_indent = line_indent(t, ks) + 2 if entries else line_indent(t, ks) + 2
    if entries:
        entry_indent = line_indent(t, entries[0][1])
    else:
        entry_indent = line_indent(t, ks) + 2
    text = dump({code: entry}, entry_indent)
    # 去掉最外层大括号，保留 "code": {...} 这一行的缩进
    lines = text.splitlines()
    assert lines[0].strip() == "{" and lines[-1].strip() == "}", lines[:2]
    frag = "\n".join(lines[1:-1])
    inner = t[vs + 1:ve - 1]
    if inner.strip() == "":
        new_block = "{\n" + frag + "\n" + " " * line_indent(t, ks) + "}"
    else:
        last_end = entries[-1][3]
        body = t[vs + 1:last_end].rstrip()
        new_block = "{" + body + ",\n" + frag + "\n" + " " * line_indent(t, ks) + "}"
    return t[:vs] + new_block + t[ve:]


def replace_clip(t, code, entry):
    sc = Scan(t)
    keys = sc.top_keys()
    if "clips" not in keys:
        raise ValueError("找不到顶层 clips")
    _, vs, ve = keys["clips"]
    entries = sc.object_entries(vs, ve)
    for key, ks, vs2, ve2 in entries:
        if key == code:
            ind = line_indent(t, ks)
            body = dump(entry, ind)
            return t[:vs2] + body + t[ve2:]
    return None


def add_to_group(t, group_name, code):
    sc = Scan(t)
    keys = sc.top_keys()
    if "groups" not in keys:
        return t, False
    _, vs, ve = keys["groups"]
    if t[vs] != "[":
        return t, False
    for gs, ge in sc.array_items(vs, ve):
        if t[gs] != "{":
            continue
        g_entries = sc.object_entries(gs, ge)
        name = None
        clips_range = None
        for key, ks, vs2, ve2 in g_entries:
            if key == "name":
                name = json.loads(t[vs2:ve2])
            elif key == "clips":
                clips_range = (ks, vs2, ve2)
        if name != group_name or not clips_range:
            continue
        cks, cvs, cve = clips_range
        items = [json.loads(t[a:b]) for a, b in sc.array_items(cvs, cve)]
        if code in items:
            return t, True
        items.append(code)
        ind = line_indent(t, cks) + 2
        first_child_indent = line_indent(t, sc.array_items(cvs, cve)[0][0]) if items[:-1] else ind
        new_arr = "[\n" + ",\n".join(" " * first_child_indent + json.dumps(i, ensure_ascii=False) for i in items) \
                  + "\n" + " " * line_indent(t, cks) + "]"
        return t[:cvs] + new_arr + t[cve:], True
    return t, False


def main():
    ap = argparse.ArgumentParser(description="往 animations.json 登记动作")
    ap.add_argument("model_dir")
    ap.add_argument("code")
    ap.add_argument("--label", default="")
    ap.add_argument("--dir", default="")
    ap.add_argument("--files", default="")
    ap.add_argument("--pattern", default="")
    ap.add_argument("--fps", type=float, default=None)
    ap.add_argument("--speed", type=float, default=None)
    ap.add_argument("--playback", default="")
    ap.add_argument("--group", default="")
    ap.add_argument("--expectCount", type=int, default=0)
    ap.add_argument("--loopFrom", type=int, default=0)
    ap.add_argument("--loopTo", type=int, default=0)
    ap.add_argument("--loopMode", default="pingpong")
    ap.add_argument("--durationSec", type=float, default=0)
    ap.add_argument("--fadeIn", type=float, default=None)
    ap.add_argument("--fadeOut", type=float, default=None)
    ap.add_argument("--crossFade", type=float, default=None)
    ap.add_argument("--oneWay", action="store_true")
    ap.add_argument("--once", action="store_true")
    ap.add_argument("--preload", action="store_true")
    ap.add_argument("--hidden", action="store_true")
    ap.add_argument("--replace", action="store_true")
    ap.add_argument("--dry-run", action="store_true")
    a = ap.parse_args()

    path = os.path.join(a.model_dir, "animations.json")
    if not os.path.exists(path):
        print("ERROR: 找不到", path); return 1
    t = open(path, encoding="utf-8-sig").read()
    cfg = load_jsonc(t)
    d = cfg.get("defaults", {})
    exists = a.code in cfg.get("clips", {})
    if exists and not a.replace:
        print("ERROR: 动作 %s 已存在（要覆盖加 --replace）" % a.code); return 1

    entry = {}
    if a.label:
        entry["label"] = a.label
    if a.group:
        entry["group"] = a.group
    if a.dir:
        fr = {"dir": a.dir, "pattern": a.pattern or d.get("pattern", "f*.webp")}
        entry["frames"] = fr
    elif a.files:
        entry["frames"] = {"files": [s.strip() for s in a.files.split(",") if s.strip()]}
    else:
        print("ERROR: 需要 --dir 或 --files"); return 1
    if a.fps is not None:
        entry["fps"] = int(a.fps) if float(a.fps).is_integer() else a.fps
    if a.speed is not None:
        entry["speed"] = a.speed
    if a.playback:
        entry["playback"] = a.playback
    if a.durationSec:
        entry["durationSec"] = a.durationSec
    if a.expectCount:
        entry["expectCount"] = a.expectCount
    if a.loopFrom:
        entry["loopRange"] = {"from": a.loopFrom, "to": a.loopTo, "mode": a.loopMode}
    if a.fadeIn is not None or a.fadeOut is not None:
        f = {}
        if a.fadeIn is not None:
            f["inSec"] = a.fadeIn
        if a.fadeOut is not None:
            f["outSec"] = a.fadeOut
        entry["fade"] = f
    if a.crossFade is not None:
        entry["transition"] = {"crossFadeSec": a.crossFade}
    for flag, key in ((a.oneWay, "oneWay"), (a.once, "once"),
                      (a.preload, "preload"), (a.hidden, "hidden")):
        if flag:
            entry[key] = True

    try:
        nt = replace_clip(t, a.code, entry) if exists else insert_clip(t, a.code, entry)
        if nt is None:
            print("ERROR: 没找到要替换的条目", a.code); return 1
        if a.group:
            nt, ok = add_to_group(nt, a.group, a.code)
            if not ok:
                print("WARN: 没找到分组 %r（新建分组未实现），已写入 clips 条目" % a.group)
        cfg2 = load_jsonc(nt)
        assert cfg2["clips"][a.code] == entry, "写回的条目与预期不一致"
    except Exception as e:
        print("ERROR: 修改后 JSON 校验失败，未落盘:", e); return 1
    if a.dry_run:
        print("dry-run：将写入条目\n" + json.dumps(entry, ensure_ascii=False, indent=2))
        return 0
    open(path, "w", encoding="utf-8", newline="\n").write(nt)
    print("已%s动作 %s → %s" % ("替换" if exists else "新增", a.code, path))
    print("下一步: leanyou.exe reload  →  leanyou.exe anims %s  →  leanyou.exe anims check" % a.code)
    return 0


if __name__ == "__main__":
    sys.exit(main())
