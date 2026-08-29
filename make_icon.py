# 生成应用图标 icon.ico：深色圆角底 + 绿色环形 + "G"
from PIL import Image, ImageDraw, ImageFont

img = Image.new("RGBA", (256, 256), (0, 0, 0, 0))
d = ImageDraw.Draw(img)
d.rounded_rectangle([8, 8, 248, 248], radius=56, fill=(27, 29, 33, 255))
d.arc([36, 36, 220, 220], start=-90, end=270, fill=(52, 211, 153, 255), width=26)
font = ImageFont.truetype("arialbd.ttf", 118)
box = d.textbbox((0, 0), "G", font=font)
d.text(((256 - box[2] + box[0]) / 2 - box[0], (256 - box[3] + box[1]) / 2 - box[1]),
       "G", font=font, fill=(255, 255, 255, 255))
img.save(r"D:\68.AIGC\xZCode\.zcode\workspace\default\glm-tray-badge\icon.ico",
         sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
print("icon.ico saved")
