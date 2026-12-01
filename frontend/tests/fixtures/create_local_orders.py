"""Generate fictitious PDF orders for local acceptance. Requires reportlab and Pillow."""
from pathlib import Path
import sys

from PIL import Image, ImageDraw, ImageFont
from reportlab.lib import colors
from reportlab.lib.pagesizes import A4
from reportlab.lib.utils import ImageReader
from reportlab.pdfgen import canvas

BUYER = "Kuzeyiz E-Ticaret Lojistik Ltd. Şti."
CARTON = "Çift Oluklu Koli 40×30×30 cm"
TAPE = "Şeffaf Koli Bandı 45 mm × 100 m"

FONT = Path("C:/Windows/Fonts/arial.ttf")
if not FONT.exists():
    FONT = Path("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf")


def text_lines(reference, lines):
    return [
        "SENTETİK MÜŞTERİ SİPARİŞİ",
        f"Sipariş referansı: {reference}",
        f"Müşteri: {BUYER}",
        "Para birimi: USD",
        "",
        *[
            f"Ürün: {product} | Miktar: {quantity} | Birim fiyat: {price:.2f} USD"
            for product, quantity, price in lines
        ],
        "",
        "Teslim yeri: Tuzla, İstanbul",
        "Yalnızca DemoERP kabul testlerinde kullanım içindir.",
    ]


def write_pdf(destination, rows, raster=False):
    document = canvas.Canvas(str(destination), pagesize=A4, invariant=1)
    document.setTitle("DemoERP synthetic order")
    if raster:
        scale = 2
        image = Image.new("RGB", (1190, 1684), "white")
        draw = ImageDraw.Draw(image)
        font = ImageFont.truetype(str(FONT), 12 * scale)
        for index, line in enumerate(rows):
            draw.text((54 * scale, (80 + index * 24) * scale), line, fill="#132f26", font=font)
        document.drawImage(ImageReader(image), 0, 0, width=A4[0], height=A4[1])
    else:
        from reportlab.pdfbase import pdfmetrics
        from reportlab.pdfbase.ttfonts import TTFont

        pdfmetrics.registerFont(TTFont("Fixture", str(FONT)))
        document.setFillColor(colors.HexColor("#132f26"))
        for index, line in enumerate(rows):
            document.setFont("Fixture", 17 if index == 0 else 11)
            document.drawString(48, 770 - index * 24, line)
    document.showPage()
    document.save()


if __name__ == "__main__":
    target = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parent / "orders"
    target.mkdir(exist_ok=True, parents=True)
    cases = [
        ("single", "KZ-2026-001", [(CARTON, 3, 38.50)], False),
        ("multiple", "KZ-2026-002", [(CARTON, 7, 37.85), (TAPE, 5, 47.50)], False),
        ("unknown-product", "KZ-2026-003", [("Eksik ERP kodu TEST-X991", 2, 10.00)], False),
        ("scan", "KZ-2026-004", [(CARTON, 3, 38.50)], True),
    ]
    for name, reference, products, raster in cases:
        write_pdf(target / (name + ".pdf"), text_lines(reference, products), raster)
