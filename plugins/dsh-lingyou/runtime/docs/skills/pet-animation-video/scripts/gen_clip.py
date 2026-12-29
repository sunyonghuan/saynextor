# -*- coding: utf-8 -*-
"""调用火山方舟 Ark「首尾帧」图生视频，生成桌宠动作源视频。

为什么不用 Magpie：Magpie 的 generate_video 只暴露单张 --image（=首帧），
没有 last_frame 参数，生成的末帧姿势回不到待机 → 首尾闭环闸门反复失败。
Ark 的 content 数组支持 role=first_frame / last_frame，且「首尾帧图片可相同」，
把两张都设成待机定稿图，动作必定从待机起、回待机止。

用法:
  python gen_clip.py --image ref.png --prompt-file prompt.txt --out out.mp4
  python gen_clip.py --image ref.png --prompt "..." --out out.mp4 --seed 84130

参数:
  --image        首帧=末帧的参考图（绿幕待机定稿图，建议 720x960 或 834x1112）
  --prompt[-file]  动作提示词
  --out          输出 mp4 路径；同目录写 <out>.json 元数据（task id、seed、参数）
  --model        默认 doubao-seedance-2-0-fast-260128
  --duration     默认 6（秒）
  --ratio        默认 adaptive
  --seed         可选；不传则服务端随机
  --timeout      轮询上限秒数，默认 900

凭证：环境变量 ARK_API_KEY / ARK_BASE_URL，否则读 ~/.madorin/config.json 里
baseUrl 含 ark.cn-beijing 的 provider。
"""
import argparse, base64, json, os, sys, time, urllib.request

DEFAULT_MODEL = "doubao-seedance-2-0-fast-260128"


def creds():
    key = os.environ.get("ARK_API_KEY")
    base = os.environ.get("ARK_BASE_URL", "https://ark.cn-beijing.volces.com/api/v3")
    if key:
        return base.rstrip("/"), key
    cfg_path = os.path.join(os.path.expanduser("~"), ".madorin", "config.json")
    with open(cfg_path, encoding="utf-8") as f:
        cfg = json.load(f)
    for p in cfg.get("providers", []):
        if "ark.cn-beijing" in str(p.get("baseUrl", "")) and p.get("apiKey"):
            return p["baseUrl"].rstrip("/"), p["apiKey"]
    raise SystemExit("找不到 Ark 凭证：设置 ARK_API_KEY 或在 ~/.madorin/config.json 配置")
    return None  # pragma: no cover


def post_json(url, key, body):
    req = urllib.request.Request(url, data=json.dumps(body).encode("utf-8"),
                                 headers={"Content-Type": "application/json",
                                          "Authorization": "Bearer " + key})
    return json.loads(urllib.request.urlopen(req, timeout=120).read().decode("utf-8"))


def get_json(url, key):
    req = urllib.request.Request(url, headers={"Authorization": "Bearer " + key})
    return json.loads(urllib.request.urlopen(req, timeout=60).read().decode("utf-8"))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--image", required=True)
    ap.add_argument("--prompt")
    ap.add_argument("--prompt-file")
    ap.add_argument("--out", required=True)
    ap.add_argument("--model", default=DEFAULT_MODEL)
    ap.add_argument("--duration", type=int, default=6)
    ap.add_argument("--ratio", default="adaptive")
    ap.add_argument("--seed", type=int)
    ap.add_argument("--timeout", type=int, default=900)
    a = ap.parse_args()

    prompt = a.prompt
    if a.prompt_file:
        prompt = open(a.prompt_file, encoding="utf-8").read().strip()
    if not prompt:
        raise SystemExit("需要 --prompt 或 --prompt-file")

    base, key = creds()
    with open(a.image, "rb") as f:
        b64 = base64.b64encode(f.read()).decode("ascii")
    data_url = "data:image/png;base64," + b64

    body = {
        "model": a.model,
        "content": [
            {"type": "text", "text": prompt},
            {"type": "image_url", "image_url": {"url": data_url}, "role": "first_frame"},
            {"type": "image_url", "image_url": {"url": data_url}, "role": "last_frame"},
        ],
        "duration": a.duration,
        "ratio": a.ratio,
        "watermark": False,
    }
    if a.seed is not None:
        body["seed"] = a.seed

    j = post_json(base + "/contents/generations/tasks", key, body)
    tid = j["id"]
    print("task", tid, "model", a.model, flush=True)

    t0 = time.time()
    info = None
    while time.time() - t0 < a.timeout:
        time.sleep(10)
        info = get_json(base + "/contents/generations/tasks/" + tid, key)
        st = info.get("status")
        print("  %4ds %s" % (int(time.time() - t0), st), flush=True)
        if st in ("succeeded", "failed", "canceled"):
            break
    if not info or info.get("status") != "succeeded":
        raise SystemExit("生成失败：" + json.dumps(info, ensure_ascii=False)[:600])

    url = info["content"]["video_url"]
    os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True)
    with open(a.out, "wb") as f:
        f.write(urllib.request.urlopen(url, timeout=600).read())

    meta = {k: info.get(k) for k in ("id", "model", "seed", "resolution", "ratio",
                                     "duration", "framespersecond", "usage")}
    meta.update({"prompt": prompt, "image": os.path.basename(a.image),
                 "mode": "first_frame+last_frame (same image)"})
    with open(os.path.splitext(a.out)[0] + ".json", "w", encoding="utf-8") as f:
        json.dump(meta, f, ensure_ascii=False, indent=2)
    print("saved", a.out, os.path.getsize(a.out), "bytes; seed", info.get("seed"))


if __name__ == "__main__":
    main()
