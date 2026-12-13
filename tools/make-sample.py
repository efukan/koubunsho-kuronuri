#!/usr/bin/env python3
"""Builds src/Kuronuri.App/Resources/sample.pdf, the practice document opened from the start screen
(ARCHITECTURE §11.12, M20 B6).

Everything in it is fictional. Page 1 has a text layer (the CID font HeiseiKakuGo-W5 is not embedded, so
no font file is shipped; viewers substitute a Japanese system font), a comment annotation, and values the
search presets find. Page 2 is a picture only, like a scanned memo, so it has no text at all.

Needs: Python 3, reportlab, Pillow and a Japanese TrueType font for drawing the picture page
(pass its path as the first argument; IPAGothic was used for the committed file).
Usage: python3 tools/make-sample.py /usr/share/fonts/opentype/ipafont-gothic/ipag.ttf
"""
import io
import os
import random
import sys

from PIL import Image, ImageDraw, ImageFilter, ImageFont
from reportlab.lib.pagesizes import A4
from reportlab.lib.utils import ImageReader
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.cidfonts import UnicodeCIDFont
from reportlab.pdfgen import canvas

FONT = "HeiseiKakuGo-W5"
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "Kuronuri.App", "Resources", "sample.pdf")

PAGE1 = [
    ("title", "相談対応記録"),
    ("note", "練習用のサンプルです。人物・住所・電話番号などは、すべて架空のものです。"),
    ("gap", ""),
    ("row", "受付日", "令和6年10月15日（火）"),
    ("row", "受付番号", "相-2024-0153"),
    ("row", "担当", "総務課 文書係　山田 太郎"),
    ("gap", ""),
    ("head", "相談者"),
    ("row", "氏名", "髙橋 花子（たかはし はなこ）"),
    ("row", "生年月日", "昭和45年3月12日"),
    ("row", "住所", "〒123-4567　さくら市みどり町3丁目4番5号"),
    ("row", "電話", "090-1234-5678"),
    ("row", "メール", "hanako.takahashi@example.jp"),
    ("gap", ""),
    ("head", "相談の内容"),
    ("text", "自宅前の市道の側溝のふたが壊れており、通行の妨げになっている。平成30年にも同じ箇所を"),
    ("text", "修繕してもらったが、また壊れた。近所の高橋 一郎さん（同町3丁目4番7号）も困っている。"),
    ("gap", ""),
    ("head", "対応"),
    ("text", "令和6年10月16日に道路課の佐藤が現地を確認した。修繕は11月中旬の予定であることを、"),
    ("text", "相談者に電話で伝えた。"),
    ("gap", ""),
    ("head", "内部の検討メモ"),
    ("text", "同じ箇所の修繕は3回目。業者の見積りは18万円（株式会社みどり土木）。"),
    ("text", "予算の流用は課長と協議のうえ決める。"),
]


def page1(c):
    w, h = A4
    y = h - 72
    for line in PAGE1:
        kind = line[0]
        if kind == "title":
            c.setFont(FONT, 20); c.drawString(72, y, line[1]); y -= 22
        elif kind == "note":
            c.setFont(FONT, 9); c.setFillGray(0.35); c.drawString(72, y, line[1]); c.setFillGray(0); y -= 10
        elif kind == "gap":
            y -= 10
        elif kind == "head":
            c.setFont(FONT, 12); c.drawString(72, y, "■ " + line[1]); y -= 20
        elif kind == "row":
            c.setFont(FONT, 11); c.drawString(84, y, line[1]); c.drawString(170, y, line[2]); y -= 19
        elif kind == "text":
            c.setFont(FONT, 11); c.drawString(84, y, line[1]); y -= 19
    # A sticky-note comment: its words are not in the page text, but it prints into the disclosure PDF.
    c.textAnnotation("相談者の勤務先: さくら市役所 市民課（本人から聞き取り）",
                     Rect=(470, h - 300, 490, h - 280), relative=0)


def scan_image(font_path):
    dpi = 150
    W, H = int(A4[0] / 72 * dpi), int(A4[1] / 72 * dpi)
    img = Image.new("L", (W, H), 246)
    d = ImageDraw.Draw(img)
    big = ImageFont.truetype(font_path, 40)
    f = ImageFont.truetype(font_path, 30)
    lines = [
        (big, "電話メモ"),
        (f, ""),
        (f, "10月17日 午後2時ごろ"),
        (f, "髙橋 花子さんから電話。"),
        (f, "連絡先を変えたいとのこと。"),
        (f, "新しい携帯: 080-9876-5432"),
        (f, "日中は勤務先にいるので、"),
        (f, "夕方6時以降に連絡がほしい。"),
        (f, ""),
        (f, "受けた人: 山田"),
        (f, ""),
        (f, "（この紙は手書きメモをスキャンした想定です。"),
        (f, "  文字情報がないので検索では見つかりません。）"),
    ]
    y = 170
    for font, text in lines:
        d.text((150, y), text, fill=40, font=font)
        y += 62
    d.rectangle((120, 140, W - 120, y + 20), outline=90, width=3)
    img = img.rotate(-0.8, resample=Image.BICUBIC, fillcolor=246)
    rnd = random.Random(20241217)
    px = img.load()
    for _ in range(4000):
        x, yy = rnd.randrange(W), rnd.randrange(H)
        px[x, yy] = max(0, px[x, yy] - rnd.randrange(30, 90))
    img = img.filter(ImageFilter.GaussianBlur(0.4))
    buf = io.BytesIO()
    img.save(buf, "JPEG", quality=55, optimize=True)
    buf.seek(0)
    return ImageReader(buf)


def main():
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    pdfmetrics.registerFont(UnicodeCIDFont(FONT))
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    c = canvas.Canvas(OUT, pagesize=A4, invariant=1)
    c.setTitle("練習用サンプル")
    c.setAuthor("")
    c.setCreator("")
    c.setProducer("")
    page1(c)
    c.showPage()
    c.drawImage(scan_image(sys.argv[1]), 0, 0, width=A4[0], height=A4[1])
    c.showPage()
    c.save()
    print(OUT, os.path.getsize(OUT))


if __name__ == "__main__":
    main()
