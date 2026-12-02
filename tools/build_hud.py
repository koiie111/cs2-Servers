"""Compile the Servers browser with the CS2 Resource Compiler and pack a standalone VPK."""
import argparse
import hashlib
import io
import math
from pathlib import Path
import re
import shutil
import struct
import subprocess
import tempfile
import zlib

from PIL import Image, ImageChops, ImageOps, ImageStat

ROOT = Path(__file__).resolve().parents[1]
LAYOUT = Path("panorama/layout/custom_game/servers_browser.xml")
STYLE = Path("panorama/styles/custom_game/servers_browser.css")


def map_views(image):
    return (ImageOps.fit(image, (129, 60), method=Image.Resampling.LANCZOS),
            ImageOps.fit(image, (580, 117), method=Image.Resampling.LANCZOS))


def psnr(reference, candidate):
    rms = ImageStat.Stat(ImageChops.difference(reference, candidate)).rms
    mse = sum(channel ** 2 for channel in rms) / len(rms)
    return math.inf if mse == 0 else 10 * math.log10(255 ** 2 / mse)


def compress_map(image):
    """Keep the smallest JPEG that preserves both the row and 720p detail crop."""
    original = image.convert("RGB")
    references = map_views(original)
    best = None
    for width in sorted({min(w, original.width) for w in (192, 224, 256, 288, 320, original.width)}):
        resized = original.copy()
        resized.thumbnail((width, original.height), Image.Resampling.LANCZOS)
        for quality in (55, 62, 70, 78, 86, 94):
            output = io.BytesIO()
            resized.save(output, "JPEG", quality=quality, optimize=True)
            data = output.getvalue()
            if best is not None and len(data) >= len(best):
                continue
            with Image.open(io.BytesIO(data)) as decoded:
                row, hero = map_views(decoded)
            if psnr(references[0], row) >= 35 and psnr(references[1], hero) >= 32:
                best = data
    if best is None:
        raise ValueError("No map encoding met the review crop quality targets")
    return best


def pack(resources):
    """VPK v2, embedded data section. Only inputs compiled by this run are included."""
    groups = {}
    for uri, data in sorted(resources.items()):
        path = Path(uri)
        groups.setdefault(path.suffix[1:], {}).setdefault(path.parent.as_posix(), []).append((path.stem, data))

    tree = bytearray()
    payload = bytearray()
    for extension, folders in sorted(groups.items()):
        tree.extend(extension.encode() + b"\0")
        for folder, entries in sorted(folders.items()):
            tree.extend(folder.encode() + b"\0")
            for name, data in entries:
                tree.extend(name.encode() + b"\0")
                tree.extend(struct.pack("<IHHIIH", zlib.crc32(data), 0, 0x7fff, len(payload), len(data), 0xffff))
                payload.extend(data)
            tree.append(0)
        tree.append(0)
    tree.append(0)
    header = struct.pack("<7I", 0x55aa1234, 2, len(tree), len(payload), 0, 48, 0)
    checksums = hashlib.md5(tree).digest() + hashlib.md5(b"").digest()
    prefix = header + tree + payload + checksums
    return prefix + hashlib.md5(prefix).digest()


def build(cs2, output):
    compiler = cs2 / "game/bin/win64/resourcecompiler.exe"
    if not compiler.is_file():
        raise FileNotFoundError(compiler)
    content_root = cs2 / "content/csgo_addons"
    content_root.mkdir(exist_ok=True, parents=True)
    with tempfile.TemporaryDirectory(prefix="servers_hud_", dir=content_root) as stage:
        content = Path(stage)
        game_stage = cs2 / "game/csgo_addons" / content.name
        game_stage.mkdir(parents=True, exist_ok=False)
        try:
            shutil.copytree(ROOT / "addon/panorama", content / "panorama")
            style = (content / STYLE).read_text(encoding="utf-8")
            textures = []
            for name in sorted(set(re.findall(r'file://\{images\}/servers_browser/(\w+)\.jpg', style))):
                folder = Path("panorama/images/servers_browser")
                (content / folder).mkdir(parents=True, exist_ok=True)
                with Image.open(ROOT / "docs/hud-preview/maps" / (name + ".webp")) as image:
                    (content / folder / (name + ".jpg")).write_bytes(compress_map(image))
                textures.append(folder / (name + "_jpg.vtex_c"))
            # Compiling CSS creates native Panorama JPEG resources for its file:// dependencies.
            resources = {}
            for source in (STYLE, LAYOUT):
                subprocess.run([str(compiler), "-i", str(content / source)], cwd=compiler.parent, check=True)
            for compiled in [*textures, STYLE.with_suffix(".vcss_c"), LAYOUT.with_suffix(".vxml_c")]:
                data = (game_stage / compiled).read_bytes()
                if not data:
                    raise RuntimeError(f"Empty compiled resource: {compiled}")
                resources[compiled.as_posix()] = data
            output.parent.mkdir(parents=True, exist_ok=True)
            data = pack(resources)
            with tempfile.NamedTemporaryFile(dir=output.parent, delete=False) as pending:
                pending.write(data)
            Path(pending.name).replace(output)
            print(f"{output}: {len(resources)} resources, SHA256 {hashlib.sha256(data).hexdigest()}")
        finally:
            shutil.rmtree(game_stage)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cs2", type=Path, required=True, help="Counter-Strike Global Offensive installation directory")
    parser.add_argument("--out", type=Path, default=ROOT / "addon/servers_browser/pak01.vpk")
    args = parser.parse_args()
    build(args.cs2.resolve(), args.out.resolve())
