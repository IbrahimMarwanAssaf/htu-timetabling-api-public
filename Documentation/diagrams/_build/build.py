"""Draws every picture of Documentation/ and puts the same diagram as Mermaid text into the Markdown files.

    python Documentation/diagrams/_build/build.py [folder for PNG check pictures]

Each diagram is described once (in this folder). The script writes diagrams/<name>.svg and refreshes the Mermaid block
under the picture's line in the Markdown files. The ER diagrams are read from the EF Core model snapshot.
"""
import re
import sys
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).parent))
import data_model
import others

HERE = Path(__file__).resolve().parent
DOCS, ROOT = HERE.parent.parent, HERE.parent.parent.parent
SNAPSHOT = ROOT / "htu-timetabling-api/src/Timetabling.Infrastructure/Data/Migrations/TimetablingDbContextModelSnapshot.cs"


def main():
    diagrams = data_model.diagrams(SNAPSHOT) + others.diagrams()
    bad, text = 0, {}
    for d in diagrams:
        canvas = d.canvas() if hasattr(d, "canvas") else d.c
        for problem in canvas.check():
            bad += 1
            print(f"{d.name}: {problem}")
        svg = HERE.parent / f"{d.name}.svg"
        svg.write_text(canvas.svg(), encoding="utf-8", newline="\n")
        text[d.name] = d.mermaid()
        if len(sys.argv) > 1:
            import pymupdf
            pymupdf.open(svg)[0].get_pixmap(dpi=96).save(Path(sys.argv[1]) / f"{d.name}.png")
    used = set()
    for md in DOCS.glob("*.md"):
        old = md.read_text(encoding="utf-8")

        def block(m):
            used.add(m[2])
            return (f"{m[1]}\n\n<details>\n<summary>The same diagram as Mermaid text</summary>\n\n"
                    f"```mermaid\n{text[m[2]]}\n```\n\n</details>\n")
        new = re.sub(r"(!\[[^\]]*\]\(diagrams/([\w-]+)\.svg\))\n(?:\n<details>\n.*?</details>\n)?", block, old, flags=re.S)
        if new != old:
            md.write_text(new, encoding="utf-8", newline="\n")
    print(f"{len(diagrams)} diagrams, {bad} layout problems; not used yet: {sorted(set(text) - used)}")


main()
