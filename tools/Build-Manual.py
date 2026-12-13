"""Builds docs/Manual.pdf from docs/Manual.md.

    python tools/Build-Manual.py [--edge <msedge.exe>]

Markdown (with tables) becomes one HTML page with print styles (A4, page numbers in the
footer), which Microsoft Edge prints to PDF in headless mode. Needs the Python package
`markdown` and Edge (any recent version).
"""
import argparse
import os
import pathlib
import re
import subprocess
import sys
import tempfile

import markdown

ROOT = pathlib.Path(__file__).resolve().parent.parent
DOCS = ROOT / "docs"

CSS = """
@page { size: A4; margin: 20mm 18mm 22mm 18mm;
        @bottom-center { content: counter(page); font: 9pt 'Segoe UI', sans-serif; color: #666; }
        @bottom-left { content: 'FANACOM user manual'; font: 9pt 'Segoe UI', sans-serif; color: #888; } }
@page :first { @bottom-center { content: none; } @bottom-left { content: none; } }
html { font: 10.5pt/1.45 'Segoe UI', sans-serif; color: #1d2329; }
body { margin: 0; }
h1 { font-size: 26pt; font-weight: 600; color: #22384e; margin: 70mm 0 6mm 0; }
h1 + p { font-size: 14pt; color: #4a6886; margin: 0 0 4mm 0; }
h1 + p + p { font-size: 12pt; margin: 0; page-break-after: always; }
h2 { font-size: 16pt; font-weight: 600; color: #22384e; border-bottom: 1.5px solid #4a6886;
     padding-bottom: 2px; margin: 9mm 0 3mm 0; page-break-after: avoid; }
h2.chapter { page-break-before: always; margin-top: 0; }
h3 { font-size: 12.5pt; font-weight: 600; color: #33506c; margin: 6mm 0 2mm 0; page-break-after: avoid; }
p { margin: 0 0 2.6mm 0; }
ul, ol { margin: 0 0 2.6mm 0; padding-left: 6mm; }
li { margin: 0 0 1mm 0; }
table { border-collapse: collapse; width: 100%; margin: 1mm 0 4mm 0; font-size: 9.5pt; page-break-inside: avoid; }
th { background: #e4e9ee; text-align: left; font-weight: 600; }
th, td { border: 1px solid #c4ccd4; padding: 3px 6px; vertical-align: top; }
code { font: 9.5pt Consolas, monospace; background: #f0f2f4; padding: 0 2px; }
figure { margin: 3mm 0 5mm 0; page-break-inside: avoid; text-align: center; }
figure img { max-width: 86%; border: 1px solid #c4ccd4; }
figcaption { font-size: 9pt; color: #555; margin-top: 1.5mm; font-style: italic; }
hr { border: none; border-top: 1px solid #c4ccd4; margin: 8mm 0 3mm 0; }
hr + p { font-size: 9pt; color: #666; }
nav.toc { page-break-after: always; }
nav.toc h2 { page-break-before: avoid; }
nav.toc ul { list-style: none; padding-left: 0; }
nav.toc ul ul { padding-left: 6mm; }
nav.toc li { margin: 0.6mm 0; }
nav.toc a { color: #1d2329; text-decoration: none; }
"""


def build_html(md_text: str) -> str:
    md = markdown.Markdown(extensions=["tables", "toc"], extension_configs={"toc": {"toc_depth": "2-3"}})
    body = md.convert(md_text)
    # images alone in a paragraph become figures with their alt text as caption
    body = re.sub(r'<p><img alt="([^"]*)" src="([^"]+)" ?/?></p>',
                  r'<figure><img alt="\1" src="\2"><figcaption>\1</figcaption></figure>', body)
    # every numbered chapter (h2) starts a page, except the first one after the title page
    first = True

    def chapter(m):
        nonlocal first
        if first:
            first = False
            return m.group(0)
        return m.group(0).replace("<h2", '<h2 class="chapter"', 1)

    body = re.sub(r"<h2 id=\"\d+[^\"]*\"", chapter, body)
    # the table of contents after the title page
    toc = f'<nav class="toc"><h2>Contents</h2>{md.toc}</nav>'
    toc = re.sub(r'<li><a href="#fanacom[^"]*">[^<]*</a>\s*<ul>', "<li><ul>", toc, count=1)
    title_end = [m.end() for m in re.finditer(r"</p>", body)][1]
    body = body[:title_end] + toc + body[title_end:]
    return ("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">"
            f"<title>FANACOM user manual</title><style>{CSS}</style></head><body>{body}</body></html>")


def find_edge(given):
    for p in [given,
              os.path.expandvars(r"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe"),
              os.path.expandvars(r"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe")]:
        if p and os.path.exists(p):
            return p
    sys.exit("Microsoft Edge not found: give --edge <msedge.exe>")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--edge")
    args = ap.parse_args()
    html = build_html((DOCS / "Manual.md").read_text(encoding="utf-8"))
    page = DOCS / "_manual.html"          # beside the images, so their relative paths work
    page.write_text(html, encoding="utf-8")
    out = DOCS / "Manual.pdf"
    try:
        with tempfile.TemporaryDirectory() as profile:
            subprocess.run([find_edge(args.edge), "--headless", "--disable-gpu", "--no-pdf-header-footer",
                            f"--user-data-dir={profile}", f"--print-to-pdf={out}", page.as_uri()],
                           check=True, capture_output=True, timeout=120)
    finally:
        page.unlink(missing_ok=True)
    if not out.exists():
        sys.exit("no PDF written")
    print(f"MANUAL: wrote {out} ({out.stat().st_size / 1024:.0f} KB)")


if __name__ == "__main__":
    main()
