"""
把「游戏内1.psd」里的游戏中 HUD 拆成 Unity 可用的切图 + 布局 JSON。

依赖：pip install psd-tools[composite] pillow numpy
用法：python psd_hud_export.py <游戏内1.psd> <Sprites输出目录> <布局json路径> [hud_only参考图路径]

坐标全部是 PSD 画布坐标（3840x2160，左上角为原点）。Unity 参考分辨率是 1920x1080，导入时 PPU=2，
所以 Unity 里的尺寸 = PSD 像素 / 2。
"""
import json
import os
import sys

import numpy as np
from PIL import Image
from psd_tools import PSDImage

CANVAS = (3840, 2160)


def load_main(path):
    psd = PSDImage.open(path)
    by = {i: l for i, l in enumerate(psd.descendants())}
    return psd, by


def render(psd, keep_ids, viewport):
    keep = set(keep_ids)
    img = psd.composite(
        viewport=viewport,
        layer_filter=lambda l: (l.is_group() or l.layer_id in keep) and l.is_visible(),
        force=True,
    )
    return img.convert("RGBA")


def crop_alpha(img, viewport):
    bb = img.getchannel("A").getbbox()
    if bb is None:
        raise RuntimeError("empty render")
    out = img.crop(bb)
    x = viewport[0] + bb[0]
    y = viewport[1] + bb[1]
    return out, (x, y, out.width, out.height)


def nine_slice(img, left, right, top, bottom, mid=4):
    """把大图压成小图：四角原样保留，中间取中心一小条，供 Unity Sliced 拉伸。
    某个方向 border 为 0 表示该方向不切片，保持原尺寸。"""
    w, h = img.size
    if left or right:
        cols = [(0, left), ((w - mid) // 2, (w - mid) // 2 + mid), (w - right, w)]
        cols = [c for c in cols if c[1] > c[0]]
    else:
        cols = [(0, w)]
    if top or bottom:
        rows = [(0, top), ((h - mid) // 2, (h - mid) // 2 + mid), (h - bottom, h)]
        rows = [r for r in rows if r[1] > r[0]]
    else:
        rows = [(0, h)]
    ow = sum(c[1] - c[0] for c in cols)
    oh = sum(r[1] - r[0] for r in rows)
    out = Image.new("RGBA", (ow, oh))
    oy = 0
    for r in rows:
        ox = 0
        for c in cols:
            out.paste(img.crop((c[0], r[0], c[1], r[1])), (ox, oy))
            ox += c[1] - c[0]
        oy += r[1] - r[0]
    return out


def boost_alpha(img, factor):
    r, g, b, a = img.split()
    return Image.merge("RGBA", (r, g, b, a.point(lambda v: min(255, int(v * factor)))))


def type_info(layer):
    ed = layer.engine_dict
    rs = ed["StyleRun"]["RunArray"][0]["StyleSheet"]["StyleSheetData"]
    fill = rs.get("FillColor", {}).get("Values", [1, 1, 1, 1])
    color = "#%02X%02X%02X" % tuple(int(round(v * 255)) for v in fill[1:4])
    just = ed["ParagraphRun"]["RunArray"][0]["ParagraphSheet"]["Properties"].get("Justification", 0)
    font = str(layer.resource_dict["FontSet"][rs["Font"]]["Name"]).strip("'")
    return {
        "text": layer.text,
        # 图层自带缩放（transform.yy），实际字号 = 样式字号 x 缩放
        "fontSize": round(float(rs.get("FontSize", 0)) * abs(float(layer.transform[3])), 2),
        "color": color,
        "font": font,
        "align": {0: "left", 1: "right", 2: "center"}.get(int(just), "left"),
        "tracking": int(rs.get("Tracking", 0) or 0),
        "bbox": list(layer.bbox),
    }


def main():
    psd_path, sprite_dir, layout_path = sys.argv[1], sys.argv[2], sys.argv[3]
    ref_path = sys.argv[4] if len(sys.argv) > 4 else None
    os.makedirs(sprite_dir, exist_ok=True)
    os.makedirs(os.path.dirname(layout_path), exist_ok=True)

    psd, by = load_main(psd_path)
    layout = {"canvas": list(CANVAS), "sprites": {}, "texts": {}}

    # name: (主文档图层序号列表, 视口, 切片(l,r,t,b)或 None)
    pieces = {
        "hud_top_band": ([13], (0, 0, 3840, 215), (8, 8, 0, 0)),
        "hud_bezel": ([14], (0, 195, 3840, 2160), (64, 64, 64, 64)),
        "hud_center": ([26, 27, 28, 29, 30, 31, 32], (1450, 0, 2400, 270), None),
        "hud_flag_red": ([43, 44, 45], (40, 20, 400, 260), None),
        "hud_flag_blue": ([49, 50, 51], (3480, 20, 3840, 260), None),
        "hud_taskbar": ([64], (1500, 160, 2340, 260), (60, 60, 0, 0)),
        "hud_task_icon": ([67], (1500, 160, 2340, 260), None),
        "hud_bottom_bg": ([156], (0, 1840, 3840, 2160), (80, 80, 80, 20)),
        "hud_bottom_frame": ([200], (0, 1840, 3840, 2160), (80, 80, 80, 20)),
        "hud_card_bg_red": ([159], (40, 1895, 380, 2125), (40, 40, 40, 40)),
        "hud_card_border_red": ([160], (40, 1895, 380, 2125), (40, 40, 40, 40)),
        "hud_card_badge_red": ([161], (40, 1895, 380, 2125), (40, 40, 30, 30)),
        "hud_card_bg_blue": ([175], (2090, 1895, 2430, 2125), (40, 40, 40, 40)),
        "hud_card_border_blue": ([176], (2090, 1895, 2430, 2125), (40, 40, 40, 40)),
        "hud_card_badge_blue": ([177], (2090, 1895, 2430, 2125), (40, 40, 30, 30)),
    }
    for name, (ids, vp, sl) in pieces.items():
        img = render(psd, [by[i].layer_id for i in ids], vp)
        crop, rect = crop_alpha(img, vp)
        entry = {"x": rect[0], "y": rect[1], "w": rect[2], "h": rect[3]}
        if sl is not None and any(sl):
            small = nine_slice(crop, *sl)
            small.save(os.path.join(sprite_dir, name + ".png"))
            entry["slice"] = list(sl)
        else:
            crop.save(os.path.join(sprite_dir, name + ".png"))
        entry["file"] = name + ".png"
        layout["sprites"][name] = entry
        print(name, rect, "slice" if "slice" in entry else "")

    # 比分条不导出切图（用 ScoreCardUnity 的特效比分条），只记下 PSD 里红蓝条的占位，用来定位和缩放
    bar_img = render(psd, [by[i].layer_id for i in (18, 19, 21, 22)], (0, 0, 3840, 270))
    _, bar_rect = crop_alpha(bar_img, (0, 0, 3840, 270))
    layout["score_bar"] = {"x": bar_rect[0], "y": bar_rect[1], "w": bar_rect[2], "h": bar_rect[3]}
    print("score_bar", bar_rect)

    # 头像不再导出：头像框、默认头像、圆形遮罩沿用 ScoreCardUnity 的素材，PSD 里的头像只用来定位（81x81）

    import io
    from psd_tools import PSDImage as P

    # 头顶标牌：内嵌 PSB「顶部」，PSB 坐标系，原点为 PSB 左上角
    tag_smart = None
    for l in psd.descendants():
        if l.kind == "smartobject" and l.name == "顶部" and l.visible:
            tag_smart = l
            break
    tag_psd = P.open(io.BytesIO(tag_smart.smart_object.data))
    tby = {l.layer_id: l for l in tag_psd.descendants()}
    layout["tag"] = {"size": [tag_psd.width, tag_psd.height], "sprites": {}, "texts": {}}
    tag_pieces = {
        "hud_tag_bg": ([612], (24, 24, 24, 24)),
        "hud_tag_border": ([613], (24, 24, 24, 24)),
        "hud_tag_hp_track": ([615], (8, 8, 0, 0)),
        "hud_tag_hp_fill": ([616], (14, 8, 0, 0)),
        "hud_tag_badge": ([618], (24, 24, 0, 0)),
    }
    vp = (0, 0, tag_psd.width, tag_psd.height)
    for name, (ids, sl) in tag_pieces.items():
        keep = set(ids)
        img = tag_psd.composite(
            viewport=vp,
            layer_filter=lambda l: (l.is_group() or l.layer_id in keep) and l.is_visible(),
            force=True,
        ).convert("RGBA")
        crop, rect = crop_alpha(img, vp)
        if name == "hud_tag_bg":
            # PSD 里标牌底板下面有背景模糊压暗，切图本身只剩 30% 透明度，叠到深色地图上偏淡，补到 51% 接近设计稿观感
            crop = boost_alpha(crop, 1.7)
        entry = {"x": rect[0], "y": rect[1], "w": rect[2], "h": rect[3], "file": name + ".png"}
        if sl and any(sl):
            nine_slice(crop, *sl).save(os.path.join(sprite_dir, name + ".png"))
            entry["slice"] = list(sl)
        else:
            crop.save(os.path.join(sprite_dir, name + ".png"))
        layout["tag"]["sprites"][name] = entry
        print("tag", name, rect)
    # 头像在标牌里的位置
    avl = tby[617]
    layout["tag"]["avatar"] = {"x": avl.bbox[0], "y": avl.bbox[1], "w": avl.bbox[2] - avl.bbox[0], "h": avl.bbox[3] - avl.bbox[1]}
    # 标牌里的文字
    tag_scale = 1.0
    for l in tag_psd.descendants():
        if l.kind == "type":
            info = type_info(l)
            info["fontSize"] = round(info["fontSize"] * tag_scale, 2)
            key = "name" if l.layer_id == 614 else "number"
            layout["tag"]["texts"][key] = info

    # 主文档文字
    text_ids = {
        "score_label": 34, "timer": 35, "mode_label": 36,
        "red_score_label": 37, "red_score": 38, "blue_score_label": 39, "blue_score": 40,
        "red_flag_number": 46, "red_flag_label": 47, "blue_flag_number": 52, "blue_flag_label": 53,
        "task_title": 65, "task_body": 66, "task_icon": 68,
        "card_kill_label": 162, "card_name": 163, "card_number": 164, "card_kills": 165,
        "card_death_label": 166, "card_deaths": 167,
        "card_kill_label_blue": 178, "card_name_blue": 179, "card_number_blue": 180,
        "card_kills_blue": 181, "card_death_label_blue": 182, "card_deaths_blue": 183,
    }
    for key, i in text_ids.items():
        layout["texts"][key] = type_info(by[i])

    # 卡片槽位：每队 5 张，原点取边框左上角
    layout["card"] = {
        "red_origin": [53, 1910], "blue_origin": [2104, 1910], "step": 340, "count": 5,
        "avatar": {"x": 67, "y": 1946, "w": 81, "h": 81},
    }

    def as_list(d, key_name):
        return [dict({key_name: k}, **v) for k, v in d.items()]

    def fix_slice(items):
        for it in items:
            it.setdefault("slice", [0, 0, 0, 0])
        return items

    # Unity 的 JsonUtility 不支持字典，统一转成数组
    layout["sprites"] = fix_slice(as_list(layout["sprites"], "name"))
    layout["texts"] = as_list(layout["texts"], "key")
    layout["tag"]["sprites"] = fix_slice(as_list(layout["tag"]["sprites"], "name"))
    layout["tag"]["texts"] = as_list(layout["tag"]["texts"], "key")
    with open(layout_path, "w", encoding="utf-8") as f:
        json.dump(layout, f, ensure_ascii=False, indent=1)
    print("layout ->", layout_path)

    if ref_path:
        hide = {by[i].layer_id for i in (0, 2, 3, 4, 5)}
        ref = psd.composite(layer_filter=lambda l: l.layer_id not in hide and l.is_visible(), force=True)
        ref.save(ref_path)
        print("reference ->", ref_path)


if __name__ == "__main__":
    main()
