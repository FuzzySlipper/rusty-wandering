"""A contact sheet of one piece's Qwen work (#11397): its lit views over Qwen's repaints, for looking at every repaint.
usage: python3 -I authoring/tools/diggers/sheet.py WORK OUT.png"""
import json
import sys
from pathlib import Path

from PIL import Image

work, out = Path(sys.argv[1]), sys.argv[2]
cams = json.loads((work / "cameras.json").read_text())["cameras"]
cell = 360
sheet = Image.new("RGB", (cell * len(cams), cell * 2), (60, 60, 60))
for c in cams:
    i = c["index"]
    lit = Image.open(work / f"lit_{i}.png").convert("RGBA").resize((cell, cell))
    sheet.paste(lit, (i * cell, 0), lit)
    if (work / f"qwen_{i}.png").exists():
        sheet.paste(Image.open(work / f"qwen_{i}.png").convert("RGB").resize((cell, cell)), (i * cell, cell))
sheet.save(out)
