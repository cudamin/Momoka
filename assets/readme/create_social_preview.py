"""Typeset the GitHub cover with Pillow and the Windows Segoe UI and YaHei fonts."""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont


ROOT = Path(__file__).resolve().parent
OUTPUT = ROOT / "social-preview.jpg"
SIZE = (1280, 640)


def main() -> None:
    with Image.open(ROOT / "social-landscape.png") as background:
        if background.size != SIZE:
            raise ValueError(f"Expected a {SIZE} landscape, got {background.size}")
        canvas = background.convert("RGB")

    # Supersample only the type. The card crops about 78 px off the top and bottom.
    layer = Image.new("RGBA", (SIZE[0] * 2, SIZE[1] * 2))
    draw = ImageDraw.Draw(layer)

    def line(text: str, face: str, size: int, x: float, baseline: int, tracking: float, color: str) -> float:
        font = ImageFont.truetype(face, size * 2)
        for letter in text:
            draw.text((round(x * 2), baseline * 2), letter, font=font, anchor="ls", fill=color)
            x += font.getlength(letter) / 2 + tracking
        return x

    line("Momoka", "segoeuib.ttf", 136, 90, 324, -3, "#f8faff")
    end = line("Windows", "seguisb.ttf", 42, 99, 398, 0.4, "#bdf7e4")
    line("媒体客户端", "msyhbd.ttc", 36, end + 15, 397, 3, "#bdf7e4")
    type_layer = layer.resize(SIZE, Image.Resampling.LANCZOS)
    canvas.paste(type_layer, mask=type_layer)
    canvas.save(OUTPUT, quality=94, subsampling=0, optimize=True, progressive=True)
    print(f"Created {OUTPUT} ({canvas.width}x{canvas.height}, {OUTPUT.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
