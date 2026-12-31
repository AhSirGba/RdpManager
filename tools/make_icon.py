"""生成应用图标 src/RdpManager.App/Assets/app.ico（多尺寸，圆角蓝紫渐变 + 白色 R 字形）。"""
from PIL import Image, ImageDraw, ImageFont, ImageFilter
import os

OUT = os.path.join(os.path.dirname(__file__), '..', 'src', 'RdpManager.App', 'Assets')
os.makedirs(OUT, exist_ok=True)

SS = 4                 # 超采样倍数
BASE = 256             # 目标最大尺寸
S = BASE * SS

# ---- 背景：圆角方块 + 对角渐变 ----
def make_base():
    # 渐变（左上 #4C8DFF → 右下 #7C4DFF，中间经过 #6E7BFF）
    grad = Image.new('RGB', (S, S))
    px = grad.load()
    c0 = (0x4C, 0x8D, 0xFF)
    c1 = (0x7C, 0x4D, 0xFF)
    for y in range(S):
        for x in range(0, S, 4):
            t = (x + y) / (2.0 * (S - 1))
            r = int(c0[0] + (c1[0] - c0[0]) * t)
            g = int(c0[1] + (c1[1] - c0[1]) * t)
            b = int(c0[2] + (c1[2] - c0[2]) * t)
            for k in range(4):
                if x + k < S:
                    px[x + k, y] = (r, g, b)

    mask = Image.new('L', (S, S), 0)
    mdraw = ImageDraw.Draw(mask)
    margin = int(S * 0.045)
    radius = int(S * 0.235)
    mdraw.rounded_rectangle([margin, margin, S - margin, S - margin], radius=radius, fill=255)

    img = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    img.paste(grad, (0, 0), mask)

    # 顶部高光（白色半透明渐变，增加质感）
    shine = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    sdraw = ImageDraw.Draw(shine)
    for y in range(margin, S // 2):
        alpha = int(46 * (1.0 - (y - margin) / (S / 2 - margin)))
        sdraw.line([(margin, y), (S - margin, y)], fill=(255, 255, 255, alpha))
    shine.putalpha(Image.composite(shine.getchannel('A'), Image.new('L', (S, S), 0), mask))
    img = Image.alpha_composite(img, shine)

    # 内描边（浅色细边）
    edge = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    edraw = ImageDraw.Draw(edge)
    edraw.rounded_rectangle([margin, margin, S - margin - 1, S - margin - 1], radius=radius,
                            outline=(255, 255, 255, 70), width=max(2, int(S * 0.012)))
    img = Image.alpha_composite(img, edge)
    return img

# ---- 字母 R（白色粗体，带轻微阴影）----
def draw_letter(img):
    font_path = r'C:\Windows\Fonts\segoeuib.ttf'
    font = ImageFont.truetype(font_path, int(S * 0.58))
    txt = 'R'
    layer = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    # 居中：使用文本框测量
    bbox = d.textbbox((0, 0), txt, font=font)
    tw = bbox[2] - bbox[0]
    th = bbox[3] - bbox[1]
    x = (S - tw) / 2 - bbox[0]
    y = (S - th) / 2 - bbox[1] - int(S * 0.01)

    # 阴影层
    shadow = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    sd.text((x, y + int(S * 0.02)), txt, font=font, fill=(10, 20, 60, 110))
    shadow = shadow.filter(ImageFilter.GaussianBlur(int(S * 0.018)))
    layer = Image.alpha_composite(layer, shadow)

    d = ImageDraw.Draw(layer)
    d.text((x, y), txt, font=font, fill=(255, 255, 255, 255))
    return Image.alpha_composite(img, layer)

# ---- 右下角小显示器/信号点缀（表示远程桌面），在小尺寸下自动弱化 ----
def draw_monitor_dot(img):
    layer = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    # 右下角三个小点（连接状态）
    cx = int(S * 0.70)
    cy = int(S * 0.76)
    r = int(S * 0.038)
    for i in range(3):
        x = cx - i * int(S * 0.105)
        alpha = 235 - i * 55
        d.ellipse([x - r, cy - r, x + r, cy + r], fill=(255, 255, 255, alpha))
    return Image.alpha_composite(img, layer)

img = make_base()
img = draw_letter(img)
img = draw_monitor_dot(img)

final = img.resize((BASE, BASE), Image.LANCZOS)
ico_path = os.path.join(OUT, 'app.ico')
sizes = [(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)]
final.save(ico_path, format='ICO', sizes=sizes)
final.save(os.path.join(OUT, 'app.png'))
print('written', ico_path, os.path.getsize(ico_path), 'bytes')
