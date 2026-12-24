# 仅供本机测试：把开源字体改名，让 Wine 里的界面能显示中文、排版也接近真实的 Windows。不随程序发布。
# 用法: testfonts.py Selawik目录 输出目录
import glob, sys
from fontTools.ttLib import TTCollection, TTFont

src, out = sys.argv[1:3]
# 思源黑体 → 微软雅黑 UI
for style in ("Regular", "Bold"):
    fonts = TTCollection("/usr/share/fonts/opentype/noto/NotoSansCJK-%s.ttc" % style).fonts
    f = [x for x in fonts if x["name"].getDebugName(1).startswith("Noto Sans CJK SC")][0]
    new = {1: "Microsoft YaHei UI", 16: "Microsoft YaHei UI", 2: style, 17: style,
           4: "Microsoft YaHei UI " + style, 6: "MicrosoftYaHeiUI-" + style}
    for r in list(f["name"].names):
        if r.nameID in new: f["name"].setName(new[r.nameID], r.nameID, r.platformID, r.platEncID, r.langID)
    f.save("%s/yahei-test-%s.otf" % (out, style))
# Selawik（微软开源，字宽与 Segoe UI 一致）→ Segoe UI
for p in glob.glob(src + "/**/*.ttf", recursive=True):
    f = TTFont(p)
    for r in list(f["name"].names):
        s = r.toUnicode()
        if "elawik" in s:
            f["name"].setName(s.replace("Selawik", "Segoe UI").replace("selawk", "segoeui"), r.nameID, r.platformID, r.platEncID, r.langID)
    f.save(out + "/segtest-" + p.split("/")[-1])
