"""
把 PSD 拆成 AI 好读的素材：
  composite.png   整图（Photoshop 自带的合成预览，最接近设计稿）
  layers.json     图层树：名称/类型/坐标/可见性/文字内容/字号/颜色
  layers/*.png    每个可见叶子图层的透明 PNG（文字图层也导出，便于对照）
  groups/*.png    每个顶层分组合成图（按模块看）
  overview.png    整图 + 顶层分组框线编号，一眼看出模块划分

用法：
  python psd_export.py <xxx.psd> <输出目录>
依赖：pip install psd-tools pillow
"""
import json
import re
import sys
from pathlib import Path

from PIL import Image, ImageDraw
from psd_tools import PSDImage


def safe(name: str) -> str:
    name = re.sub(r'[\\/:*?"<>|\r\n\t]+', "_", name).strip()
    return name[:60] or "layer"


def text_info(layer):
    info = {}
    try:
        info["text"] = layer.text
    except Exception:
        return info
    try:
        runs = layer.engine_dict["StyleRun"]["RunArray"]
        style = runs[0]["StyleSheet"]["StyleSheetData"]
        info["fontSize"] = round(float(style.get("FontSize", 0)), 1)
        fill = style.get("FillColor", {}).get("Values")
        if fill and len(fill) == 4:
            info["color"] = "#%02X%02X%02X" % tuple(int(round(v * 255)) for v in fill[1:])
        fonts = layer.resource_dict.get("FontSet")
        if fonts:
            idx = style.get("Font", 0)
            info["font"] = str(fonts[idx].get("Name", ""))
    except Exception:
        pass
    return info


def render(layer):
    try:
        img = layer.topil()
        if img is not None:
            return img
    except Exception:
        pass
    try:
        return layer.composite()
    except Exception:
        return None


def walk(layer, out_dir, counter, path):
    node = {
        "id": counter[0],
        "name": layer.name,
        "kind": layer.kind,
        "visible": layer.visible,
        "bbox": list(layer.bbox),
        "opacity": round(layer.opacity / 255, 3),
    }
    counter[0] += 1
    if layer.kind == "type":
        node.update(text_info(layer))
    if layer.is_group():
        node["children"] = [
            walk(c, out_dir, counter, path + [layer.name]) for c in layer
        ]
        return node

    if layer.visible and layer.width > 0 and layer.height > 0:
        img = render(layer)
        if img is not None:
            file = f'{node["id"]:03d}_{safe(layer.name)}.png'
            img.save(out_dir / "layers" / file)
            node["file"] = f"layers/{file}"
    return node


def main():
    src = Path(sys.argv[1])
    out = Path(sys.argv[2])
    (out / "layers").mkdir(parents=True, exist_ok=True)
    (out / "groups").mkdir(parents=True, exist_ok=True)

    psd = PSDImage.open(src)
    comp = psd.topil()
    comp.save(out / "composite.png")

    counter = [0]
    tree = [walk(l, out, counter, []) for l in psd]

    overview = comp.convert("RGB").copy()
    draw = ImageDraw.Draw(overview)
    index = 0
    for layer in psd:
        if not layer.is_group() or not layer.visible or layer.width <= 0:
            continue
        index += 1
        x0, y0, x1, y1 = layer.bbox
        draw.rectangle((x0, y0, x1, y1), outline=(255, 0, 0), width=3)
        draw.text((x0 + 6, y0 + 4), f"{index}:{layer.name}", fill=(255, 255, 0))
        try:
            g = layer.composite()
            if g is not None:
                g.save(out / "groups" / f"{index:02d}_{safe(layer.name)}.png")
        except Exception:
            pass
    overview.save(out / "overview.png")

    meta = {
        "source": src.name,
        "size": list(psd.size),
        "layers": tree,
    }
    (out / "layers.json").write_text(
        json.dumps(meta, ensure_ascii=False, indent=1), encoding="utf-8"
    )
    print(f"{src.name}: {counter[0]} layers -> {out}")


if __name__ == "__main__":
    main()
