"""Convert a chosen logo concept (V1, V2, V3, F1, F2) into production assets:
  - assets/app.ico (multi-size 16, 24, 32, 48, 64, 128, 256 px Windows icon)
  - assets/logo.png (512x512 crisp preview for README / branding)
  - assets/logo.svg (copied if vector choice V1/V2/V3)
Usage: python scripts/apply_logo.py V1
"""

from __future__ import annotations

import shutil
import sys
from pathlib import Path
from PIL import Image, ImageDraw

PROJECT_ROOT = Path(__file__).resolve().parent.parent
CONCEPTS_DIR = PROJECT_ROOT / "assets" / "logo_concepts"
ASSETS_DIR = PROJECT_ROOT / "assets"

MAP = {
    "V1": "V1_pulse_cursor",
    "V2": "V2_cyber_keycap",
    "V3": "V3_hex_bolt",
    "F1": "F1_flux_obsidian_cursor",
    "F2": "F2_flux_neon_keycap",
}


def apply_rounded_squircle_mask(im: Image.Image, radius_ratio: float = 0.215) -> Image.Image:
    im = im.convert("RGBA")
    w, h = im.size
    r = int(min(w, h) * radius_ratio)
    mask = Image.new("L", (w, h), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, w - 1, h - 1], radius=r, fill=255)
    out = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    out.paste(im, (0, 0), mask)
    return out


def main() -> None:
    if len(sys.argv) < 2 or sys.argv[1].upper() not in MAP:
        print("Usage: python scripts/apply_logo.py <V1|V2|V3|F1|F2>")
        sys.exit(1)

    choice = sys.argv[1].upper()
    key = MAP[choice]
    src_png = CONCEPTS_DIR / f"{key}.png"
    if not src_png.exists():
        raise FileNotFoundError(f"Missing concept PNG: {src_png}")

    ASSETS_DIR.mkdir(parents=True, exist_ok=True)
    raw = Image.open(src_png).convert("RGBA")

    # Apply crisp transparent rounded squircle mask for icon polish
    if choice.startswith("V"):
        # Vector SVGs already sit inside [44..980] squircle on #0F121C backdrop; crop tightly to squircle and mask corners cleanly
        cropped = raw.crop((36, 36, 988, 988)).resize((512, 512), Image.Resampling.LANCZOS)
        branded = apply_rounded_squircle_mask(cropped, 0.225)
    elif choice == "F1":
        # Tight crop onto the central glossy obsidian squircle emblem so 16/32px tray icons stay bold
        cropped = raw.crop((215, 215, 809, 809)).resize((512, 512), Image.Resampling.LANCZOS)
        branded = apply_rounded_squircle_mask(cropped, 0.23)
    else:
        # F2: crop closely around the mechanical keycap & emerald ring
        cropped = raw.crop((140, 140, 884, 884)).resize((512, 512), Image.Resampling.LANCZOS)
        branded = apply_rounded_squircle_mask(cropped, 0.22)

    logo_png = ASSETS_DIR / "logo.png"
    branded.save(logo_png, "PNG")

    ico_path = ASSETS_DIR / "app.ico"
    sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
    branded.save(ico_path, format="ICO", sizes=sizes, bitmap_format="bmp")

    src_svg = CONCEPTS_DIR / f"{key}.svg"
    dst_svg = ASSETS_DIR / "logo.svg"
    if src_svg.exists():
        shutil.copy2(src_svg, dst_svg)
    elif dst_svg.exists():
        dst_svg.unlink()

    print(f"[APPLIED] {choice} ({key}) -> {ico_path} ({ico_path.stat().st_size} bytes) & {logo_png}")


if __name__ == "__main__":
    main()
