#!/usr/bin/env python3
"""
Generates the 100% original 'Orbit Glass' icon pack inside Icons_merlin/.
All geometry, gradients, glyphs and micro-monograms are parametrically authored
for Orbit File Browser (no third-party SVG paths reused).

Outputs:
  - index.theme
  - places/64/*.svg
  - mimetypes/64/*.svg
  - compare.html   (side-by-side comparison against ~/.local/share/icons/merlin_new)
  - README.md
"""
from __future__ import annotations
import base64
import html
import json
import pathlib
from typing import Dict, List, Tuple

OUT = pathlib.Path(__file__).resolve().parent
CURRENT_THEME = pathlib.Path.home() / ".local/share/icons/merlin_new"

# ---------------------------------------------------------------------------
# Cohesive Orbit Glass color palettes (3-stop diagonal neon gradients)
# ---------------------------------------------------------------------------
PAL: Dict[str, Tuple[str, str, str]] = {
    "orbit":    ("#38BDF8", "#6366F1", "#A855F7"),  # default folder: cyan -> indigo -> violet
    "home":     ("#22D3EE", "#60A5FA", "#818CF8"),  # sky -> blue -> periwinkle
    "download": ("#C084FC", "#8B5CF6", "#38BDF8"),  # orchid -> violet -> cyan
    "docs":     ("#FDE047", "#FB923C", "#C084FC"),  # gold -> amber -> orchid
    "word":     ("#38BDF8", "#3B82F6", "#6366F1"),  # sapphire blue
    "sheet":    ("#4ADE80", "#10B981", "#06B6D4"),  # emerald -> teal
    "slides":   ("#FB7185", "#F97316", "#FBBF24"),  # coral -> orange -> gold
    "images":   ("#F472B6", "#C084FC", "#60A5FA"),  # magenta -> violet -> sky
    "audio":    ("#F0ABFC", "#C084FC", "#6366F1"),  # neon fuchsia -> amethyst
    "video":    ("#2DD4BF", "#22D3EE", "#3B82F6"),  # aqua mint -> cyan -> blue
    "desktop":  ("#34D399", "#38BDF8", "#818CF8"),  # aurora mint -> sky -> indigo
    "trash":    ("#FDA4AF", "#FB7185", "#E11D48"),  # coral rose
    "code":     ("#34D399", "#22D3EE", "#6366F1"),  # emerald -> cyan -> indigo
    "js":       ("#FDE047", "#FBBF24", "#F97316"),  # warm amber-gold
    "ts":       ("#60A5FA", "#3B82F6", "#6366F1"),  # crisp typescript blue
    "py":       ("#FDE047", "#38BDF8", "#6366F1"),  # python yellow -> sky
    "rust":     ("#FDBA74", "#F97316", "#F43F5E"),  # rust copper -> coral
    "go":       ("#67E8F9", "#22D3EE", "#3B82F6"),  # cyan
    "ruby":     ("#FDA4AF", "#F43F5E", "#BE123C"),  # ruby crimson
    "pdf":      ("#FDA4AF", "#FB7185", "#F43F5E"),  # crisp modern rose-red
    "archive":  ("#FDE68A", "#FBBF24", "#F59E0B"),  # honey gold -> amber
    "security": ("#5EEAD4", "#14B8A6", "#0EA5E9"),  # teal -> cyan
    "lock":     ("#FCA5A5", "#FB7185", "#A855F7"),  # locked rose -> violet
    "android":  ("#BEF264", "#4ADE80", "#10B981"),  # modern lime -> emerald
    "exe":      ("#CBD5E1", "#60A5FA", "#818CF8"),  # cool steel -> blue
    "cad":      ("#22D3EE", "#818CF8", "#E879F9"),  # electric cyan -> indigo -> pink
    "db":       ("#7DD3FC", "#0EA5E9", "#6366F1"),  # sky -> azure -> indigo
    "docker":   ("#7DD3FC", "#38BDF8", "#2563EB"),  # docker blue
    "git":      ("#FDBA74", "#FB7185", "#A855F7"),  # warm coral -> orchid
    "json":     ("#E879F9", "#A855F7", "#60A5FA"),  # orchid -> violet -> blue
    "shell":    ("#6EE7B7", "#34D399", "#0EA5E9"),  # mint -> emerald -> sky
    "html":     ("#FDBA74", "#F97316", "#EC4899"),  # orange -> pink
    "css":      ("#67E8F9", "#3B82F6", "#8B5CF6"),  # sky -> blue -> violet
    "vue":      ("#6EE7B7", "#10B981", "#0EA5E9"),  # vue emerald
    "php":      ("#C4B5FD", "#818CF8", "#6366F1"),  # soft indigo
    "swift":    ("#FDBA74", "#FB7185", "#F43F5E"),  # sunset orange-rose
    "kotlin":   ("#C084FC", "#F472B6", "#FB923C"),  # kotlin violet -> pink -> orange
    "neutral":  ("#CBD5E1", "#94A3B8", "#64748B"),  # sleek frosted slate
    "cloud":    ("#67E8F9", "#60A5FA", "#A78BFA"),  # cloud sky -> indigo
    "game":     ("#E879F9", "#8B5CF6", "#22D3EE"),  # gaming neon
    "font":     ("#E2E8F0", "#A78BFA", "#60A5FA"),  # typography slate -> iris
}

# ---------------------------------------------------------------------------
# Crisp font-independent geometric vector glyphs (4x6 grid strokes)
# Used for tiny pill monograms inside file cards so Svg.Skia renders identically
# on every OS with zero system font dependency.
# ---------------------------------------------------------------------------
FONT_STROKES: Dict[str, str] = {
    "A": "M0,6 L2,0 L4,6 M0.8,4 L3.2,4",
    "B": "M0,0 L0,6 L2.6,6 C3.6,6 4,5.4 4,4.5 C4,3.6 3.5,3 2.5,3 L0,3 M0,0 L2.3,0 C3.3,0 3.7,0.6 3.7,1.5 C3.7,2.4 3.3,3 2.3,3",
    "C": "M3.8,1.1 C3.4,0.4 2.8,0 2,0 C0.8,0 0,1.2 0,3 C0,4.8 0.8,6 2,6 C2.8,6 3.4,5.6 3.8,4.9",
    "D": "M0,0 L0,6 L1.8,6 C3.2,6 4,4.8 4,3 C4,1.2 3.2,0 1.8,0 Z",
    "E": "M3.8,0 L0,0 L0,6 L3.8,6 M0,3 L3.1,3",
    "F": "M3.8,0 L0,0 L0,6 M0,3 L3.0,3",
    "G": "M3.8,1.2 C3.4,0.4 2.8,0 2,0 C0.8,0 0,1.2 0,3 C0,4.8 0.8,6 2,6 C3.1,6 3.8,5.2 3.8,3.6 L2.2,3.6",
    "H": "M0,0 L0,6 M4,0 L4,6 M0,3 L4,3",
    "I": "M0.8,0 L3.2,0 M2,0 L2,6 M0.8,6 L3.2,6",
    "J": "M3.6,0 L3.6,4.2 C3.6,5.3 2.8,6 1.8,6 C0.9,6 0.3,5.5 0.1,4.8",
    "K": "M0,0 L0,6 M3.8,0 L0,3.2 L3.8,6",
    "L": "M0,0 L0,6 L3.8,6",
    "M": "M0,6 L0,0 L2,3.6 L4,0 L4,6",
    "N": "M0,6 L0,0 L4,6 L4,0",
    "O": "M2,0 C0.8,0 0,1.2 0,3 C0,4.8 0.8,6 2,6 C3.2,6 4,4.8 4,3 C4,1.2 3.2,0 2,0 Z",
    "P": "M0,6 L0,0 L2.3,0 C3.4,0 4,0.7 4,1.8 C4,2.9 3.4,3.5 2.3,3.5 L0,3.5",
    "Q": "M2,0 C0.8,0 0,1.2 0,3 C0,4.8 0.8,6 2,6 C3.2,6 4,4.8 4,3 C4,1.2 3.2,0 2,0 Z M2.5,4.4 L4.1,6.2",
    "R": "M0,6 L0,0 L2.3,0 C3.4,0 4,0.7 4,1.8 C4,2.8 3.4,3.4 2.3,3.4 L0,3.4 M2.2,3.4 L3.9,6",
    "S": "M3.7,1.1 C3.3,0.4 2.7,0 1.9,0 C0.8,0 0.2,0.6 0.2,1.5 C0.2,2.4 0.9,2.7 2,3 C3.1,3.3 3.8,3.6 3.8,4.6 C3.8,5.4 3.1,6 2,6 C1.1,6 0.4,5.6 0.1,4.8",
    "T": "M0,0 L4,0 M2,0 L2,6",
    "U": "M0,0 L0,4 C0,5.2 0.8,6 2,6 C3.2,6 4,5.2 4,4 L4,0",
    "V": "M0,0 L2,6 L4,0",
    "W": "M0,0 L0.9,6 L2,2.5 L3.1,6 L4,0",
    "X": "M0,0 L4,6 M4,0 L0,6",
    "Y": "M0,0 L2,3.1 L4,0 M2,3.1 L2,6",
    "Z": "M0,0 L4,0 L0,6 L4,6",
    "0": "M2,0 C0.8,0 0,1.2 0,3 C0,4.8 0.8,6 2,6 C3.2,6 4,4.8 4,3 C4,1.2 3.2,0 2,0 Z M0.7,4.8 L3.3,1.2",
    "1": "M1,1.3 L2.2,0 L2.2,6 M0.8,6 L3.4,6",
    "2": "M0.2,1.5 C0.4,0.5 1.1,0 2,0 C3.1,0 3.8,0.7 3.8,1.7 C3.8,2.6 3.1,3.3 1.9,4.2 L0,6 L4,6",
    "3": "M0.2,1 C0.5,0.4 1.2,0 2,0 C3.1,0 3.8,0.6 3.8,1.5 C3.8,2.4 3.1,2.9 2,2.9 M2,2.9 C3.2,2.9 3.9,3.5 3.9,4.5 C3.9,5.4 3.1,6 2,6 C1.1,6 0.4,5.6 0.1,4.9",
    "4": "M3,6 L3,0 L0,4.2 L4.1,4.2",
    "5": "M3.7,0 L0.5,0 L0.3,2.7 C0.8,2.4 1.4,2.2 2,2.2 C3.1,2.2 3.9,3 3.9,4.1 C3.9,5.3 3.1,6 1.9,6 C1,6 0.3,5.6 0.1,4.9",
    "6": "M3.5,0.8 C3.1,0.3 2.6,0 2,0 C0.8,0 0,1.2 0,3.2 C0,5 0.8,6 2,6 C3.2,6 4,5.2 4,4 C4,2.9 3.2,2.2 2.1,2.2 C1.1,2.2 0.4,2.7 0.1,3.5",
    "7": "M0,0 L4,0 L1.3,6",
    "8": "M2,2.8 C1,2.8 0.4,2.2 0.4,1.4 C0.4,0.6 1.1,0 2,0 C2.9,0 3.6,0.6 3.6,1.4 C3.6,2.2 3,2.8 2,2.8 Z M2,2.8 C0.9,2.8 0.1,3.5 0.1,4.4 C0.1,5.3 0.9,6 2,6 C3.1,6 3.9,5.3 3.9,4.4 C3.9,3.5 3.1,2.8 2,2.8 Z",
    "9": "M0.5,5.2 C0.9,5.7 1.4,6 2,6 C3.2,6 4,4.8 4,2.8 C4,1 3.2,0 2,0 C0.8,0 0,0.8 0,2 C0,3.1 0.8,3.8 1.9,3.8 C2.9,3.8 3.6,3.3 3.9,2.5",
    "+": "M0.2,3 L3.8,3 M2,1.2 L2,4.8",
    "#": "M1.3,0.4 L0.7,5.6 M3.3,0.4 L2.7,5.6 M0.1,2.1 L3.9,2.1 M0.1,3.9 L3.9,3.9",
    ".": "M1.9,5.5 L2.1,5.5",
    "-": "M0.5,3 L3.5,3",
}


def render_tag(text: str, cx: float = 32, cy: float = 47.5, scale: float = 1.0,
               color: str = "#F1F5F9") -> str:
    """Draws a crisp centered geometric monogram pill label inside a file card."""
    text = text.upper()[:4]
    char_w = 4.0
    gap = 2.0
    n = len(text)
    total_w = n * char_w + max(0, n - 1) * gap
    # Adjust pill width cleanly to label length
    pill_w = max(24.0, total_w * scale + 10.5)
    pill_x = cx - pill_w / 2
    pill_y = cy - 5.0
    parts = [
        f'<rect x="{pill_x:.1f}" y="{pill_y:.1f}" width="{pill_w:.1f}" height="10" rx="5" '
        f'fill="url(#g)" fill-opacity="0.20" stroke="url(#g)" stroke-opacity="0.58" stroke-width="1"/>'
    ]
    start_x = cx - (total_w * scale) / 2
    ty = cy - 3.0 * scale
    for i, ch in enumerate(text):
        d = FONT_STROKES.get(ch)
        if not d:
            continue
        tx = start_x + i * (char_w + gap) * scale
        parts.append(
            f'<path d="{d}" transform="translate({tx:.2f} {ty:.2f}) scale({scale:.3f})" '
            f'fill="none" stroke="{color}" stroke-width="{1.25 / scale:.2f}" '
            f'stroke-linecap="round" stroke-linejoin="round"/>'
        )
    return "\n  ".join(parts)


# ---------------------------------------------------------------------------
# Original vector emblems (drawn in a 24x24 local box, centered at (0,0) -> [-12..12])
# All strokes use url(#g) with optional subtle tinted fill.
# ---------------------------------------------------------------------------
def _g(d: str, fill_op: float = 0.16, sw: float = 2.0, close: bool = False) -> str:
    f = f'fill="url(#g)" fill-opacity="{fill_op}"' if fill_op > 0 else 'fill="none"'
    return f'<path d="{d}" {f} stroke="url(#g)" stroke-width="{sw}" stroke-linecap="round" stroke-linejoin="round"/>'


def _c(cx: float, cy: float, r: float, fill_op: float = 0.16, sw: float = 2.0) -> str:
    f = f'fill="url(#g)" fill-opacity="{fill_op}"' if fill_op > 0 else 'fill="none"'
    return f'<circle cx="{cx}" cy="{cy}" r="{r}" {f} stroke="url(#g)" stroke-width="{sw}"/>'


def _dot(cx: float, cy: float, r: float, op: float = 0.95) -> str:
    return f'<circle cx="{cx}" cy="{cy}" r="{r}" fill="url(#g)" fill-opacity="{op}"/>'


def _r(x: float, y: float, w: float, h: float, rx: float, fill_op: float = 0.16, sw: float = 2.0) -> str:
    f = f'fill="url(#g)" fill-opacity="{fill_op}"' if fill_op > 0 else 'fill="none"'
    return f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="{rx}" {f} stroke="url(#g)" stroke-width="{sw}"/>'


EMBLEMS: Dict[str, str] = {
    "orbit_mark": (
        '<path d="M-10,4 C-5.2,-2.2 4.4,-4.6 10.5,-1.8" fill="none" stroke="url(#g)" stroke-opacity="0.72" stroke-width="2.0" stroke-linecap="round"/>'
        + _c(3.8, -1.9, 2.6, 0.35, 1.8)
        + _dot(3.8, -1.9, 1.0, 0.95)
    ),
    "home": _g("M-8.5,0 L0,-8 L8.5,0", 0.0, 2.1) + _g("M-6,-0.5 L-6,7.5 L-2,7.5 L-2,3 L2,3 L2,7.5 L6,7.5 L6,-0.5", 0.18, 1.9),
    "download": _g("M0,-7.5 L0,3 M-4.5,-1 L0,3.5 L4.5,-1", 0.0, 2.2) + _g("M-7.5,3.5 L-7.5,6 C-7.5,7.1 -6.6,8 -5.5,8 L5.5,8 C6.6,8 7.5,7.1 7.5,6 L7.5,3.5", 0.0, 2.0),
    "upload": _g("M0,3 L0,-7.5 M-4.5,-3 L0,-7.5 L4.5,-3", 0.0, 2.2) + _g("M-7.5,3.5 L-7.5,6 C-7.5,7.1 -6.6,8 -5.5,8 L5.5,8 C6.6,8 7.5,7.1 7.5,6 L7.5,3.5", 0.0, 2.0),
    "docs": _g("M-5.5,-7.5 L2,-7.5 L6,-3.5 L6,7.5 L-5.5,7.5 Z", 0.16, 1.9) + _g("M-2.5,-0.5 L3,-0.5 M-2.5,3 L2,3 M1.8,-7.3 L1.8,-3.5 L5.6,-3.5", 0.0, 1.7),
    "images": _r(-8.5, -6.5, 17, 13, 3, 0.15, 1.9) + _dot(-3.8, -2.2, 1.8, 0.92) + _g("M-7.8,4.8 L-2.6,-0.3 L1.2,3.4 L4.2,0.5 L7.8,4.8", 0.22, 1.8),
    "music": _g("M-2.5,5.2 L-2.5,-5.8 L6.5,-7.8 L6.5,3.2", 0.0, 2.0) + _c(-4.8, 5.2, 2.6, 0.35, 1.8) + _c(4.2, 3.2, 2.6, 0.35, 1.8),
    "video": _r(-8.5, -6.2, 17, 12.4, 3, 0.15, 1.9) + _g("M-2,-3.2 L4,0 L-2,3.2 Z", 0.42, 1.7),
    "desktop": _r(-8.5, -6.5, 17, 11, 2.6, 0.16, 1.9) + _g("M0,4.5 L0,7.5 M-4.2,7.5 L4.2,7.5", 0.0, 2.0),
    "trash": _g("M-6.8,-4.2 L6.8,-4.2 M-2.8,-4.2 L-2.2,-7 L2.2,-7 L2.8,-4.2", 0.0, 1.9) + _g("M-5.2,-4.2 L-4.4,6.4 C-4.3,7.3 -3.5,8 -2.6,8 L2.6,8 C3.5,8 4.3,7.3 4.4,6.4 L5.2,-4.2", 0.18, 1.9) + _g("M-1.8,-0.8 L-1.6,4.6 M1.8,-0.8 L1.6,4.6", 0.0, 1.6),
    "code": _g("M-3.8,-4.6 L-8.5,0 L-3.8,4.6 M3.8,-4.6 L8.5,0 L3.8,4.6 M1.5,-6 L-1.5,6", 0.0, 2.0),
    "terminal": _r(-8.5, -6.5, 17, 13, 2.8, 0.14, 1.8) + _g("M-4.6,-2.8 L-1.2,0 L-4.6,2.8 M0.5,3 L4.6,3", 0.0, 1.9),
    "public": _c(0, 0, 7.6, 0.14, 1.8) + _g("M-7.4,0 L7.4,0 M0,-7.6 C-3.2,-4 -3.2,4 0,7.6 M0,-7.6 C3.2,-4 3.2,4 0,7.6", 0.0, 1.5),
    "template": _r(-7.5, -7, 15, 14, 2.5, 0.14, 1.8) + _g("M-7.5,-2 L7.5,-2 M-1.5,-2 L-1.5,7", 0.0, 1.7),
    "temp": _c(0, 0.5, 7.2, 0.14, 1.9) + _g("M0,-3.5 L0,0.8 L3.2,2.6 M-2.6,-8 L2.6,-8", 0.0, 1.9),
    "git": _c(-4.5, -4.8, 2.2, 0.30, 1.8) + _c(-4.5, 4.8, 2.2, 0.30, 1.8) + _c(4.5, -0.5, 2.2, 0.30, 1.8) + _g("M-4.5,-2.6 L-4.5,2.6 M2.3,-0.5 C-1.2,-0.5 -4.5,0.6 -4.5,2.6", 0.0, 1.8),
    "github": _c(0, 0, 7.8, 0.16, 1.8) + _g("M-2.8,7.2 L-2.8,4.6 C-5.5,5.1 -5.8,2.8 -5.8,2.8 M2.8,7.2 L2.8,4.6 C2.8,3.6 2.4,3 1.9,2.6 C3.9,2.4 5,1.2 5,-0.8 C5,-1.8 4.6,-2.6 4,-3.2 L4.2,-5.4 L2.1,-4.2 C1.4,-4.4 0.7,-4.5 0,-4.5 C-0.7,-4.5 -1.4,-4.4 -2.1,-4.2 L-4.2,-5.4 L-4,-3.2 C-4.6,-2.6 -5,-1.8 -5,-0.8 C-5,1.2 -3.9,2.4 -1.9,2.6", 0.0, 1.5),
    "gitlab": _g("M-7.5,0.6 L0,7.2 L7.5,0.6 L5,-6.8 L2.8,0 L-2.8,0 L-5,-6.8 Z", 0.22, 1.8),
    "node": _g("M0,-7.8 L6.8,-3.9 L6.8,3.9 L0,7.8 L-6.8,3.9 L-6.8,-3.9 Z", 0.18, 1.9) + _dot(0, 0, 2.2, 0.7),
    "config": _c(0, 0, 3.0, 0.22, 1.9) + _g("M0,-7.8 L0,-5.3 M0,5.3 L0,7.8 M-7.8,0 L-5.3,0 M5.3,0 L7.8,0 M-5.5,-5.5 L-3.8,-3.8 M3.8,3.8 L5.5,5.5 M5.5,-5.5 L3.8,-3.8 M-3.8,3.8 L-5.5,5.5", 0.0, 2.0),
    "build": _g("M-6.8,5.8 L3.2,-4.2 M1,-6.8 L6.8,-1 L4.4,1.4 L-1.4,-4.4 Z M-7.2,6.2 L-4.6,3.6", 0.2, 1.9) + _dot(-5.2, 5.2, 1.4, 0.8),
    "archive": _r(-6.8, -6.8, 13.6, 13.6, 2.8, 0.15, 1.9) + _g("M0,-6.8 L0,2.5 M-2.2,-4.5 L0,-4.5 M0,-2.2 L2.2,-2.2 M-2.2,0 L0,0 M-2.1,2.5 L2.1,2.5 L2.1,5.2 L-2.1,5.2 Z", 0.24, 1.7),
    "backup": _g("M-6.6,-1.6 A7,7 0 1 1 -5.2,4.4 M-7.2,-5.6 L-6.6,-1.5 L-2.5,-2.2 M0,-3.2 L0,0.8 L2.8,2.5", 0.0, 1.9),
    "key": _c(-3.2, -2, 3.4, 0.18, 1.9) + _g("M-0.7,0.5 L6.5,7.2 M3.2,4.2 L5.4,2.0 M5.1,5.9 L7.1,3.9", 0.0, 2.0),
    "lock": _r(-5.8, -1.2, 11.6, 8.8, 2.4, 0.22, 1.9) + _g("M-3.5,-1.2 L-3.5,-4 C-3.5,-6.1 -2,-7.6 0,-7.6 C2,-7.6 3.5,-6.1 3.5,-4 L3.5,-1.2", 0.0, 2.0) + _dot(0, 3.2, 1.3, 0.9),
    "private": _g("M-7.8,0.5 C-5.4,-3.8 -2.8,-5.4 0,-5.4 C2.8,-5.4 5.4,-3.8 7.8,0.5 C5.4,4.8 2.8,6.4 0,6.4 C-2.8,6.4 -5.4,4.8 -7.8,0.5 Z", 0.14, 1.8) + _c(0, 0.5, 2.2, 0.3, 1.7) + _g("M-6.5,-5.8 L6.5,6.8", 0.0, 1.9),
    "font": _g("M-5.5,6.8 L0,-7 L5.5,6.8 M-3.4,2 L3.4,2", 0.0, 2.1),
    "link": _g("M-2.2,2.2 L2.2,-2.2 M-0.5,-3.6 L1.6,-5.7 C3.1,-7.2 5.4,-7.2 6.8,-5.7 C8.2,-4.3 8.2,-2 6.8,-0.5 L4.7,1.6 M0.5,3.6 L-1.6,5.7 C-3.1,7.2 -5.4,7.2 -6.8,5.7 C-8.2,4.3 -8.2,2 -6.8,0.5 L-4.7,-1.6", 0.0, 1.9),
    "star": _g("M0,-7.8 L2.3,-2.6 L8,-2 L3.7,1.9 L4.9,7.5 L0,4.5 L-4.9,7.5 L-3.7,1.9 L-8,-2 L-2.3,-2.6 Z", 0.24, 1.8),
    "project": _g("M0,-7.8 L7.4,-3.6 L7.4,4.2 L0,8 L-7.4,4.2 L-7.4,-3.6 Z M-7.4,-3.6 L0,0.4 L7.4,-3.6 M0,0.4 L0,8", 0.16, 1.8),
    "package": _g("M0,-7.8 L7.4,-3.6 L7.4,4.2 L0,8 L-7.4,4.2 L-7.4,-3.6 Z M-7.4,-3.6 L0,0.4 L7.4,-3.6 M0,0.4 L0,8 M-3.7,-5.7 L3.7,-1.5", 0.16, 1.75),
    "mail": _r(-8.2, -5.6, 16.4, 11.2, 2.4, 0.16, 1.9) + _g("M-7.5,-4.4 L0,1.2 L7.5,-4.4", 0.0, 1.85),
    "apps": _r(-7.2, -7.2, 5.8, 5.8, 1.8, 0.26, 1.7) + _r(1.4, -7.2, 5.8, 5.8, 1.8, 0.14, 1.7) + _r(-7.2, 1.4, 5.8, 5.8, 1.8, 0.14, 1.7) + _r(1.4, 1.4, 5.8, 5.8, 1.8, 0.26, 1.7),
    "games": _g("M-5,-4.5 L5,-4.5 C7.5,-4.5 9,-2 8.4,1.8 L7.8,4.6 C7.4,6.4 5.3,7 4.2,5.6 L2.4,3.4 L-2.4,3.4 L-4.2,5.6 C-5.3,7 -7.4,6.4 -7.8,4.6 L-8.4,1.8 C-9,-2 -7.5,-4.5 -5,-4.5 Z", 0.18, 1.8) + _g("M-4.6,-0.5 L-2,-0.5 M-3.3,-1.8 L-3.3,0.8", 0.0, 1.7) + _dot(3.4, -1.2, 1.0, 0.9) + _dot(5.0, 0.5, 1.0, 0.9),
    "network": _c(0, -4.5, 2.3, 0.25, 1.8) + _c(-5.5, 4.5, 2.3, 0.25, 1.8) + _c(5.5, 4.5, 2.3, 0.25, 1.8) + _g("M-1.2,-2.6 L-4.3,2.6 M1.2,-2.6 L4.3,2.6 M-3.2,4.5 L3.2,4.5", 0.0, 1.8),
    "database": '<ellipse cx="0" cy="-4.6" rx="6.8" ry="2.6" fill="url(#g)" fill-opacity="0.22" stroke="url(#g)" stroke-width="1.85"/>' + _g("M-6.8,-4.6 L-6.8,4.6 C-6.8,6 -3.8,7.2 0,7.2 C3.8,7.2 6.8,6 6.8,4.6 L6.8,-4.6 M-6.8,0 C-6.8,1.4 -3.8,2.6 0,2.6 C3.8,2.6 6.8,1.4 6.8,0", 0.12, 1.85),
    "docker": _r(-6.8, -0.2, 3.8, 3.2, 0.7, 0.26, 1.5) + _r(-2.2, -0.2, 3.8, 3.2, 0.7, 0.26, 1.5) + _r(2.4, -0.2, 3.8, 3.2, 0.7, 0.26, 1.5) + _r(-2.2, -4.2, 3.8, 3.2, 0.7, 0.20, 1.5) + _g("M-8.5,3.2 L7.8,3.2 C7.2,6.4 4.2,7.8 0,7.8 C-4.8,7.8 -7.8,6 -8.5,3.2 Z", 0.18, 1.7),
    "android": _g("M-6,2.2 C-6,-1.6 -3.3,-4.2 0,-4.2 C3.3,-4.2 6,-1.6 6,2.2 Z", 0.22, 1.85) + _g("M-3.5,-3.6 L-5.2,-6.5 M3.5,-3.6 L5.2,-6.5 M-5.2,2.2 L-5.2,5.8 C-5.2,6.6 -4.5,7.2 -3.7,7.2 L3.7,7.2 C4.5,7.2 5.2,6.6 5.2,5.8 L5.2,2.2", 0.0, 1.8) + _dot(-2.2, -0.8, 0.9, 0.95) + _dot(2.2, -0.8, 0.9, 0.95),
    "windows": _g("M-7,-5.8 L-0.8,-6.6 L-0.8,-0.8 L-7,-0.8 Z M0.8,-6.8 L7,-7.6 L7,-0.8 L0.8,-0.8 Z M-7,0.8 L-0.8,0.8 L-0.8,6.6 L-7,5.8 Z M0.8,0.8 L7,0.8 L7,7.6 L0.8,6.8 Z", 0.22, 1.5),
    "test": _g("M-2.6,-7.2 L2.6,-7.2 M-2,-7.2 L-2,-2.2 L-6.2,5.2 C-6.9,6.5 -6,7.8 -4.5,7.8 L4.5,7.8 C6,7.8 6.9,6.5 6.2,5.2 L2,-2.2 L2,-7.2", 0.18, 1.85) + _g("M-4.2,3 L4.2,3", 0.0, 1.6),
    "log": _r(-6.8, -7, 13.6, 14, 2.4, 0.14, 1.8) + _g("M-3.6,-3.2 L3.6,-3.2 M-3.6,0.2 L3.6,0.2 M-3.6,3.6 L1.4,3.6", 0.0, 1.8),
    "tools": _g("M-6.2,6.2 L1.4,-1.4 C0.4,-3.8 1.5,-6.4 3.9,-7.1 C4.9,-7.4 5.9,-7.3 6.8,-6.8 L4.3,-4.3 L5.6,-3 L8.1,-5.5 C8.6,-4.6 8.7,-3.6 8.4,-2.6 C7.7,-0.2 5.1,0.9 2.7,-0.1 L-4.9,7.5 Z", 0.18, 1.75),
    "cloud": _g("M-4.6,5.8 L5,5.8 C7.1,5.8 8.6,4.2 8.6,2.2 C8.6,0.3 7.2,-1.2 5.4,-1.4 C4.9,-4.4 2.4,-6.4 -0.6,-6.4 C-3.6,-6.4 -6.1,-4.2 -6.5,-1.2 C-8,-0.6 -8.8,0.8 -8.8,2.4 C-8.8,4.3 -7,5.8 -4.6,5.8 Z", 0.2, 1.85),
    "pdf": _g("M-5.5,5.2 C-3.2,0.5 -0.8,-5.2 0,-7.0 C0.8,-5.2 3.2,0.5 5.5,5.2 M-6.8,2.6 C-3.0,0.4 3.0,0.4 6.8,2.6", 0.0, 1.9) + _dot(-5.5, 5.2, 1.15, 0.85) + _dot(5.5, 5.2, 1.15, 0.85),
    "sheet": _r(-7.5, -6.5, 15, 13, 2.2, 0.15, 1.8) + _g("M-7.5,-1.8 L7.5,-1.8 M-7.5,2.4 L7.5,2.4 M-1.8,-6.5 L-1.8,6.5", 0.0, 1.6),
    "slides": _r(-8.2, -6.6, 16.4, 11.2, 2.4, 0.15, 1.8) + _g("M0,4.6 L0,7.8 M-3.6,7.8 L3.6,7.8 M-4.2,-2.2 L-1.2,0.8 L1.8,-2.8 L4.4,-0.2", 0.0, 1.8),
    "book": _g("M0,-5.5 C-2,-6.8 -5,-6.8 -7.5,-5.8 L-7.5,5.8 C-5,4.8 -2,4.8 0,6.2 C2,4.8 5,4.8 7.5,5.8 L7.5,-5.8 C5,-6.8 2,-6.8 0,-5.5 Z M0,-5.5 L0,6.2", 0.18, 1.8),
    "subtitle": _r(-8.2, -5.8, 16.4, 11.6, 2.6, 0.15, 1.8) + _g("M-4.6,0.2 L-1.4,0.2 M1.0,0.2 L4.6,0.2 M-4.6,3.1 L1.8,3.1", 0.0, 1.8),
    "waveform": _g("M-7.5,0 L-7.5,0.1 M-4.5,-3.6 L-4.5,3.6 M-1.5,-7 L-1.5,7 M1.5,-4.8 L1.5,4.8 M4.5,-6.2 L4.5,6.2 M7.5,-2.5 L7.5,2.5", 0.0, 2.2),
    "cube": _g("M0,-8 L7.6,-3.7 L7.6,4.2 L0,8.2 L-7.6,4.2 L-7.6,-3.7 Z M-7.6,-3.7 L0,0.4 L7.6,-3.7 M0,0.4 L0,8.2", 0.2, 1.85),
    "vector": _g("M-6.8,5.8 L0,-6.5 L6.8,5.8", 0.0, 1.8) + _g("M-6.2,-2.2 L6.2,-2.2", 0.0, 1.5) + _c(0, -6.5, 2.0, 0.4, 1.7) + _c(-6.8, 5.8, 1.8, 0.4, 1.7) + _c(6.8, 5.8, 1.8, 0.4, 1.7),
    "disc": _c(0, 0, 7.8, 0.16, 1.9) + _c(0, 0, 2.5, 0.28, 1.7) + _g("M-5.2,-2.5 L-2.8,-1.1 M2.8,1.1 L5.2,2.5", 0.0, 1.6),
    "exe": _r(-7.8, -6.2, 15.6, 12.4, 2.6, 0.16, 1.85) + _g("M-7.8,-2.2 L7.8,-2.2 M-2.2,2.2 L0,4.2 L2.2,2.2 M0,0 L0,4.2", 0.0, 1.7) + _dot(-4.8, -4.2, 0.75, 0.9) + _dot(-2.5, -4.2, 0.75, 0.9),
    "shield": _g("M0,-8 L6.8,-5 L6.8,0.6 C6.8,4.6 3.9,7.4 0,8.6 C-3.9,7.4 -6.8,4.6 -6.8,0.6 L-6.8,-5 Z", 0.2, 1.85) + _g("M-2.8,0.2 L-0.7,2.4 L3.2,-2", 0.0, 1.9),
    "spark": _g("M0,-7.8 L2.1,-2.1 L7.8,0 L2.1,2.1 L0,7.8 L-2.1,2.1 L-7.8,0 L-2.1,-2.1 Z", 0.28, 1.8),
    "braces": _g("M-3.4,-6.8 C-5.4,-6.8 -5.4,-4.5 -5.4,-2.4 C-5.4,-0.8 -6.6,-0.2 -7.6,0 C-6.6,0.2 -5.4,0.8 -5.4,2.4 C-5.4,4.5 -5.4,6.8 -3.4,6.8 M3.4,-6.8 C5.4,-6.8 5.4,-4.5 5.4,-2.4 C5.4,-0.8 6.6,-0.2 7.6,0 C6.6,0.2 5.4,0.8 5.4,2.4 C5.4,4.5 5.4,6.8 3.4,6.8", 0.0, 1.9),
    "markdown": _g("M-7.2,4.8 L-7.2,-4.6 L-3.6,0.2 L0,-4.6 L0,4.8 M5.6,-4.6 L5.6,4.2 M3.2,1.6 L5.6,4.4 L8,1.6", 0.0, 1.9),
    "diff": _g("M-4,-6.5 L-4,-1.5 M-6.5,-4 L-1.5,-4 M-6.5,4 L-1.5,4 M1.5,-4 L6.5,-4 M1.5,0 L6.5,0 M1.5,4 L6.5,4", 0.0, 1.85),
    "graph": _c(-5.2, -3.6, 2.0, 0.3, 1.7) + _c(5.2, -3.6, 2.0, 0.3, 1.7) + _c(0, 5.2, 2.0, 0.3, 1.7) + _g("M-3.4,-3.6 L3.4,-3.6 M-4.2,-1.9 L-1.0,3.5 M4.2,-1.9 L1.0,3.5", 0.0, 1.7),
    "text": _g("M-6,-5.2 L6,-5.2 M-6,-1.6 L6,-1.6 M-6,2 L6,2 M-6,5.6 L1.8,5.6", 0.0, 2.0),
    "info": _c(0, 0, 7.6, 0.16, 1.9) + _g("M0,-0.4 L0,4.2", 0.0, 2.0) + _dot(0, -3.4, 1.15, 0.95),
    "check": _c(0, 0, 7.6, 0.16, 1.9) + _g("M-3.4,0.2 L-0.9,2.8 L3.8,-2.4", 0.0, 2.1),
    "sliders": _g("M-6.8,-4.2 L6.8,-4.2 M-6.8,0 L6.8,0 M-6.8,4.2 L6.8,4.2", 0.0, 1.7) + _c(-2.6, -4.2, 1.8, 0.9, 1.6) + _c(2.8, 0, 1.8, 0.9, 1.6) + _c(-1.0, 4.2, 1.8, 0.9, 1.6),
    "dll": _g("M-3.5,-6.5 L3.5,-6.5 L3.5,-2.5 C5.4,-2.5 5.4,1.2 3.5,1.2 L3.5,5.5 L-3.5,5.5 L-3.5,1.2 C-5.4,1.2 -5.4,-2.5 -3.5,-2.5 Z", 0.2, 1.8),
    "component": _g("M0,-7.2 L3.2,-4 L0,-0.8 L-3.2,-4 Z M-4.2,-2.2 L-1,1 L-4.2,4.2 L-7.4,1 Z M4.2,-2.2 L7.4,1 L4.2,4.2 L1,1 Z M0,1.4 L3.2,4.6 L0,7.8 L-3.2,4.6 Z", 0.2, 1.6),
    "layers": _g("M0,-6.6 L7.6,-2.4 L0,1.8 L-7.6,-2.4 Z M-7.6,1.6 L0,5.8 L7.6,1.6 M-7.6,5.0 L0,9.0 L7.6,5.0", 0.16, 1.8),
    "globe": _c(0, 0, 7.6, 0.14, 1.8) + _g("M-7.6,0 L7.6,0 M0,-7.6 C-3,-3.6 -3,3.6 0,7.6 M0,-7.6 C3,-3.6 3,3.6 0,7.6", 0.0, 1.5),
    "filter": _g("M-7.2,-5.8 L7.2,-5.8 L1.8,0.8 L1.8,6.6 L-1.8,4.6 L-1.8,0.8 Z", 0.2, 1.8),
    "api": _g("M-7,2 L-3,-2 L-7,-6 M-1,4 L2,-6 M7,2 L3,-2 L7,-6", 0.0, 1.85),
    "apple": _c(0, 1.4, 5.8, 0.2, 1.85) + _g("M0,-4.4 C0.4,-6.8 2,-8 4,-8", 0.0, 1.8),
}


def folder_svg(palette_key: str, emblem_key: str) -> str:
    c1, c2, c3 = PAL[palette_key]
    emb = EMBLEMS[emblem_key]
    # Special full-silhouette Trash icon? No, keep consistent Orbit folder card OR standalone modern trash bin?
    # Trash stands out much better in Orbit sidebar/folders as a sleek glowing glass bin!
    if emblem_key == "trash":
        return f'''<svg xmlns="http://www.w3.org/2000/svg" width="64" height="64" viewBox="0 0 64 64">
  <defs>
    <linearGradient id="g" gradientUnits="userSpaceOnUse" x1="12" y1="8" x2="52" y2="56">
      <stop offset="0%" stop-color="{c1}"/>
      <stop offset="52%" stop-color="{c2}"/>
      <stop offset="100%" stop-color="{c3}"/>
    </linearGradient>
    <linearGradient id="bg" gradientUnits="userSpaceOnUse" x1="12" y1="8" x2="52" y2="56">
      <stop offset="0%" stop-color="#252942"/>
      <stop offset="100%" stop-color="#131628"/>
    </linearGradient>
  </defs>
  <path d="M23.5,14 L25,9.8 C25.6,8.4 27,7.5 28.5,7.5 L35.5,7.5 C37,7.5 38.4,8.4 39,9.8 L40.5,14" fill="none" stroke="url(#g)" stroke-width="2.4" stroke-linecap="round"/>
  <rect x="12" y="14" width="40" height="5.5" rx="2.75" fill="url(#bg)" stroke="url(#g)" stroke-width="2.2"/>
  <path d="M16.5,22 L47.5,22 L44.7,49.8 C44.3,53.6 41.1,56.5 37.3,56.5 L26.7,56.5 C22.9,56.5 19.7,53.6 19.3,49.8 Z" fill="url(#bg)" stroke="url(#g)" stroke-width="2.3" stroke-linejoin="round"/>
  <path d="M16.5,22 L47.5,22 L44.7,49.8 C44.3,53.6 41.1,56.5 37.3,56.5 L26.7,56.5 C22.9,56.5 19.7,53.6 19.3,49.8 Z" fill="url(#g)" fill-opacity="0.12"/>
  <path d="M26,29.5 L27,48.5 M32,29.5 L32,48.5 M38,29.5 L37,48.5" fill="none" stroke="url(#g)" stroke-width="2.4" stroke-linecap="round"/>
  <path d="M21,24.2 L43,24.2" fill="none" stroke="#FFFFFF" stroke-opacity="0.16" stroke-width="1" stroke-linecap="round"/>
</svg>
'''

    return f'''<svg xmlns="http://www.w3.org/2000/svg" width="64" height="64" viewBox="0 0 64 64">
  <defs>
    <linearGradient id="g" gradientUnits="userSpaceOnUse" x1="7" y1="11" x2="57" y2="55">
      <stop offset="0%" stop-color="{c1}"/>
      <stop offset="50%" stop-color="{c2}"/>
      <stop offset="100%" stop-color="{c3}"/>
    </linearGradient>
    <linearGradient id="ge" gradientUnits="userSpaceOnUse" x1="-9" y1="-9" x2="9" y2="9">
      <stop offset="0%" stop-color="{c1}"/>
      <stop offset="50%" stop-color="{c2}"/>
      <stop offset="100%" stop-color="{c3}"/>
    </linearGradient>
    <linearGradient id="bk" x1="0%" y1="0%" x2="100%" y2="100%">
      <stop offset="0%" stop-color="#2B3050"/>
      <stop offset="100%" stop-color="#171B30"/>
    </linearGradient>
    <linearGradient id="fr" x1="0%" y1="0%" x2="100%" y2="100%">
      <stop offset="0%" stop-color="#212640"/>
      <stop offset="100%" stop-color="#111424"/>
    </linearGradient>
  </defs>
  <path d="M7,19 C7,14.2 10.6,11 15.2,11 L23.8,11 C26.4,11 28.6,12.2 30.1,14.3 L31.7,16.5 C32.6,17.8 34.1,18.5 35.7,18.5 L50.4,18.5 C54.4,18.5 57,21.2 57,25.2 L57,47.2 C57,51.8 53.5,55 48.9,55 L15.1,55 C10.5,55 7,51.8 7,47.2 Z" fill="url(#bk)" stroke="url(#g)" stroke-opacity="0.55" stroke-width="1.6" stroke-linejoin="round"/>
  <path d="M11,22 C11,19.8 12.8,18.5 15,18.5 L49,18.5 C51.2,18.5 53,19.8 53,22 L53,24.5 L11,24.5 Z" fill="url(#g)" fill-opacity="0.24"/>
  <path d="M6.5,28.5 C6.5,24.3 9.7,21.5 13.9,21.5 L50.1,21.5 C54.3,21.5 57.5,24.3 57.5,28.5 L57.5,47.4 C57.5,52 54,55.2 49.4,55.2 L14.6,55.2 C10,55.2 6.5,52 6.5,47.4 Z" fill="url(#fr)"/>
  <path d="M6.5,28.5 C6.5,24.3 9.7,21.5 13.9,21.5 L50.1,21.5 C54.3,21.5 57.5,24.3 57.5,28.5 L57.5,47.4 C57.5,52 54,55.2 49.4,55.2 L14.6,55.2 C10,55.2 6.5,52 6.5,47.4 Z" fill="url(#g)" fill-opacity="0.10" stroke="url(#g)" stroke-width="2.2" stroke-linejoin="round"/>
  <path d="M14.5,23.2 L49.5,23.2" fill="none" stroke="#FFFFFF" stroke-opacity="0.15" stroke-width="1" stroke-linecap="round"/>
  <rect x="13.5" y="27.5" width="11" height="3.2" rx="1.6" fill="url(#g)" fill-opacity="0.82"/>
  <g transform="translate(40.5 39.8) scale(1.02)">
    {emb.replace("url(#g)", "url(#ge)")}
  </g>
</svg>
'''


def file_svg(palette_key: str, emblem_key: str, tag: str = "") -> str:
    c1, c2, c3 = PAL[palette_key]
    emb = EMBLEMS[emblem_key]
    emb_local = emb.replace("url(#g)", "url(#ge)")
    if tag:
        emb_g = f'<g transform="translate(32 28.5) scale(1.06)">\n    {emb_local}\n  </g>'
        scale = 0.88 if len(tag) >= 4 else 0.96
        tag_svg = f'\n  {render_tag(tag, 32, 47.2, scale)}'
    else:
        emb_g = f'<g transform="translate(32 34.5) scale(1.28)">\n    {emb_local}\n  </g>'
        tag_svg = ""

    return f'''<svg xmlns="http://www.w3.org/2000/svg" width="64" height="64" viewBox="0 0 64 64">
  <defs>
    <linearGradient id="g" gradientUnits="userSpaceOnUse" x1="12" y1="7" x2="52" y2="57">
      <stop offset="0%" stop-color="{c1}"/>
      <stop offset="50%" stop-color="{c2}"/>
      <stop offset="100%" stop-color="{c3}"/>
    </linearGradient>
    <linearGradient id="ge" gradientUnits="userSpaceOnUse" x1="-9" y1="-9" x2="9" y2="9">
      <stop offset="0%" stop-color="{c1}"/>
      <stop offset="50%" stop-color="{c2}"/>
      <stop offset="100%" stop-color="{c3}"/>
    </linearGradient>
    <linearGradient id="fr" x1="0%" y1="0%" x2="100%" y2="100%">
      <stop offset="0%" stop-color="#222742"/>
      <stop offset="100%" stop-color="#111424"/>
    </linearGradient>
  </defs>
  <path d="M19,6.5 L39,6.5 C40.6,6.5 42.1,7.1 43.2,8.2 L50.8,15.8 C51.9,16.9 52.5,18.4 52.5,20 L52.5,50 C52.5,54.2 49.3,57.5 45.1,57.5 L18.9,57.5 C14.7,57.5 11.5,54.2 11.5,50 L11.5,14 C11.5,9.8 14.8,6.5 19,6.5 Z" fill="url(#fr)"/>
  <path d="M19,6.5 L39,6.5 C40.6,6.5 42.1,7.1 43.2,8.2 L50.8,15.8 C51.9,16.9 52.5,18.4 52.5,20 L52.5,50 C52.5,54.2 49.3,57.5 45.1,57.5 L18.9,57.5 C14.7,57.5 11.5,54.2 11.5,50 L11.5,14 C11.5,9.8 14.8,6.5 19,6.5 Z" fill="url(#g)" fill-opacity="0.11" stroke="url(#g)" stroke-width="2.2" stroke-linejoin="round"/>
  <path d="M40.2,6.8 L40.2,15.2 C40.2,17.3 41.9,19 44,19 L52.2,19 Z" fill="url(#g)" fill-opacity="0.22"/>
  <path d="M40.2,6.8 L40.2,15.2 C40.2,17.3 41.9,19 44,19 L52.2,19" fill="none" stroke="url(#g)" stroke-opacity="0.72" stroke-width="1.6" stroke-linejoin="round"/>
  <path d="M18.8,8.2 L38,8.2" fill="none" stroke="#FFFFFF" stroke-opacity="0.14" stroke-width="1" stroke-linecap="round"/>
  {emb_g}{tag_svg}
</svg>
'''


# ---------------------------------------------------------------------------
# Complete icon catalog matching Freedesktop.Map + Orbit extras
# Tuple: (freedesktop_filename_stem, palette_key, emblem_key, [tag], display_label)
# ---------------------------------------------------------------------------
FOLDERS: List[Tuple[str, str, str, str]] = [
    ("folder", "orbit", "orbit_mark", "Ordner (Standard)"),
    ("user-home", "home", "home", "Home"),
    ("user-desktop", "desktop", "desktop", "Schreibtisch"),
    ("folder-download", "download", "download", "Downloads"),
    ("folder-documents", "docs", "docs", "Dokumente"),
    ("folder-pictures", "images", "images", "Bilder"),
    ("folder-music", "audio", "music", "Musik"),
    ("folder-videos", "video", "video", "Videos"),
    ("user-trash", "trash", "trash", "Papierkorb"),
    ("folder-development", "code", "code", "Entwicklung"),
    ("folder-script", "shell", "terminal", "Skripte"),
    ("folder-publicshare", "cloud", "public", "Öffentlich"),
    ("folder-templates", "docs", "template", "Vorlagen"),
    ("folder-temp", "neutral", "temp", "Temp"),
    ("folder-git", "git", "git", "Git"),
    ("folder-github", "neutral", "github", "GitHub"),
    ("folder-gitlab", "rust", "gitlab", "GitLab"),
    ("folder-node", "sheet", "node", "Node.js"),
    ("folder-vscode", "ts", "code", "VS Code"),
    ("folder-config", "neutral", "config", "Config"),
    ("folder-build", "js", "build", "Build / Dist"),
    ("folder-archive", "archive", "archive", "Archiv"),
    ("folder-backup", "security", "backup", "Backup"),
    ("folder-keys", "security", "key", "Schlüssel"),
    ("folder-private", "lock", "private", "Privat"),
    ("folder-lock", "lock", "lock", "Gesperrt"),
    ("folder-fonts", "font", "font", "Schriften"),
    ("folder-link", "cloud", "link", "Verknüpfungen"),
    ("folder-favorites", "js", "star", "Favoriten / Geteilt"),
    ("folder-projects", "orbit", "project", "Projekte"),
    ("folder-packages", "archive", "package", "Pakete"),
    ("folder-mail", "home", "mail", "Mail"),
    ("folder-applications", "cad", "apps", "Apps"),
    ("folder-games", "game", "games", "Spiele"),
    ("folder-network", "cloud", "network", "Netzwerk / Server"),
    ("folder-database", "db", "database", "Datenbank"),
    ("folder-docker", "docker", "docker", "Docker"),
    ("folder-android", "android", "android", "Android"),
    ("folder-windows", "ts", "windows", "Windows"),
    ("folder-test", "sheet", "test", "Tests"),
    ("folder-log", "neutral", "log", "Logs"),
    ("folder-tools", "rust", "tools", "Tools"),
    ("folder-upload", "download", "upload", "Uploads"),
    # Bonus folder-* auto-loaded via Freedesktop.Load passthrough
    ("folder-cloud", "cloud", "cloud", "Cloud"),
    ("folder-blender", "rust", "cube", "Blender / 3D"),
    ("folder-api", "code", "api", "API"),
    ("folder-components", "vue", "component", "Components"),
    ("folder-theme", "images", "layers", "Themes"),
    ("folder-utils", "neutral", "sliders", "Utils"),
    ("folder-rust", "rust", "config", "Rust"),
    ("folder-python", "py", "code", "Python"),
    ("folder-lib", "php", "layers", "Lib"),
    ("folder-resource", "images", "package", "Resources"),
    ("folder-target", "rust", "build", "Target"),
    ("folder-ios", "neutral", "apple", "iOS"),
    ("folder-helper", "security", "tools", "Helper"),
    ("folder-filter", "orbit", "filter", "Filter"),
    ("folder-claude", "slides", "spark", "Claude / AI"),
    ("folder-cursor", "cad", "spark", "Cursor / AI"),
]

# Tuple: (stem, palette, emblem, tag, category, label)
FILES: List[Tuple[str, str, str, str, str, str]] = [
    # Documents & Office
    ("text-x-generic", "neutral", "text", "", "docs", "Dokument (Standard)"),
    ("text-x-readme", "home", "info", "INFO", "docs", "README"),
    ("text-x-copying", "docs", "check", "LIC", "docs", "Lizenz"),
    ("text-x-changelog", "security", "log", "LOG", "docs", "Changelog"),
    ("text-markdown", "home", "markdown", "MD", "docs", "Markdown / MDX"),
    ("text-x-log", "neutral", "log", "LOG", "docs", "Logdatei"),
    ("application-pdf", "pdf", "pdf", "PDF", "docs", "PDF"),
    ("x-office-document", "word", "text", "DOC", "docs", "Word / Dokument"),
    ("x-office-spreadsheet", "sheet", "sheet", "XLS", "docs", "Tabelle"),
    ("x-office-presentation", "slides", "slides", "PPT", "docs", "Präsentation"),
    ("application-epub+zip", "docs", "book", "EPUB", "docs", "E-Book (EPUB)"),
    ("message-rfc822", "home", "mail", "MAIL", "docs", "E-Mail"),
    ("application-x-subrip", "video", "subtitle", "SUB", "docs", "Untertitel"),
    ("font-x-generic", "font", "font", "FONT", "docs", "Schriftart"),

    # Code & Config
    ("application-javascript", "js", "braces", "JS", "code", "JavaScript"),
    ("text-x-javascript", "go", "spark", "JSX", "code", "React (JSX)"),
    ("application-typescript", "ts", "braces", "TS", "code", "TypeScript"),
    ("text-x-typescript", "ts", "spark", "TSX", "code", "React (TSX)"),
    ("text-x-python", "py", "code", "PY", "code", "Python"),
    ("application-x-ipynb+json", "slides", "spark", "IPY", "code", "Jupyter Notebook"),
    ("text-x-csharp", "php", "code", "C#", "code", "C# / Visual Studio"),
    ("text-x-c++src", "ts", "code", "C++", "code", "C++"),
    ("text-x-csrc", "home", "code", "C", "code", "C"),
    ("text-x-chdr", "cloud", "code", "H", "code", "C Header"),
    ("text-x-c++hdr", "php", "code", "HPP", "code", "C++ Header"),
    ("text-x-java", "rust", "code", "JAVA", "code", "Java"),
    ("application-x-java-archive", "rust", "archive", "JAR", "code", "Java JAR"),
    ("application-x-java", "rust", "code", "CLS", "code", "Java Class"),
    ("text-x-go", "go", "code", "GO", "code", "Go"),
    ("text-rust", "rust", "config", "RS", "code", "Rust"),
    ("application-x-ruby", "ruby", "spark", "RB", "code", "Ruby"),
    ("application-x-php", "php", "braces", "PHP", "code", "PHP"),
    ("text-x-swift", "swift", "spark", "SWF", "code", "Swift"),
    ("text-x-kotlin", "kotlin", "code", "KT", "code", "Kotlin"),
    ("text-x-dart", "go", "code", "DART", "code", "Dart"),
    ("text-x-lua", "ts", "code", "LUA", "code", "Lua"),
    ("text-x-r", "home", "slides", "R", "code", "R"),
    ("text-x-scala", "ruby", "layers", "SCAL", "code", "Scala"),
    ("text-x-zig", "js", "spark", "ZIG", "code", "Zig"),
    ("application-x-shellscript", "shell", "terminal", "SH", "code", "Shell-Skript"),
    ("application-x-powershell", "ts", "terminal", "PS1", "code", "PowerShell"),
    ("text-html", "html", "code", "HTML", "code", "HTML / HTTP"),
    ("text-css", "css", "layers", "CSS", "code", "CSS"),
    ("text-x-scss", "images", "layers", "SCSS", "code", "Sass / SCSS"),
    ("text-x-less", "ts", "layers", "LESS", "code", "Less"),
    ("text-x-vue", "vue", "component", "VUE", "code", "Vue"),
    ("text-x-svelte", "rust", "component", "SVT", "code", "Svelte"),
    ("application-json", "json", "braces", "JSON", "code", "JSON / Config"),
    ("application-xml", "html", "code", "XML", "code", "XML"),
    ("application-x-yaml", "pdf", "log", "YAML", "code", "YAML"),
    ("application-toml", "rust", "sliders", "TOML", "code", "TOML"),
    ("text-x-ini", "neutral", "sliders", "INI", "code", "Einstellungen / INI"),
    ("text-x-makefile", "docs", "build", "MAKE", "code", "Makefile"),
    ("text-dockerfile", "docker", "docker", "DOCK", "code", "Dockerfile"),
    ("text-x-git", "git", "git", "GIT", "code", "Git"),
    ("text-x-patch", "sheet", "diff", "DIFF", "code", "Diff / Patch"),
    ("application-sql", "db", "database", "SQL", "code", "SQL"),
    ("application-x-sqlite3", "db", "database", "DB", "code", "SQLite / Datenbank"),
    ("application-graphql", "images", "graph", "GQL", "code", "GraphQL"),
    ("text-x-protobuf", "cloud", "api", "PB", "code", "Protobuf"),
    ("text-x-gradle", "security", "build", "GRDL", "code", "Gradle"),
    ("text-x-terraform", "php", "layers", "TF", "code", "Terraform"),
    ("text-x-nix", "home", "spark", "NIX", "code", "Nix"),
    ("application-x-mswinurl", "cloud", "link", "URL", "code", "Web-Link"),

    # Media & 3D
    ("image-x-generic", "images", "images", "", "media", "Bild (PNG/JPG/WebP)"),
    ("image-svg+xml", "slides", "vector", "SVG", "media", "SVG-Vektor"),
    ("image-vnd.adobe.photoshop", "ts", "layers", "PSD", "media", "Photoshop (PSD)"),
    ("application-illustrator", "rust", "vector", "AI", "media", "Illustrator (AI)"),
    ("application-x-blender", "rust", "cube", "BLD", "media", "Blender"),
    ("model", "cad", "cube", "3D", "media", "3D-Modell"),
    ("video-x-generic", "video", "video", "", "media", "Video"),
    ("audio-x-generic", "audio", "waveform", "", "media", "Audio / MP3"),

    # Archives, System & Security
    ("application-zip", "archive", "archive", "ZIP", "system", "Archiv (ZIP/TAR/7Z)"),
    ("application-x-cd-image", "cloud", "disc", "ISO", "system", "Abbild (ISO)"),
    ("application-x-ms-dos-executable", "exe", "exe", "APP", "system", "Programm / AppImage"),
    ("application-x-sharedlib", "neutral", "dll", "LIB", "system", "Bibliothek (SO/DLL)"),
    ("application-pgp-keys", "security", "key", "KEY", "system", "Schlüssel"),
    ("application-certificate", "security", "shield", "CERT", "system", "Zertifikat"),
    ("application-pgp-encrypted", "lock", "lock", "LOCK", "system", "Verschlüsselt / Lock"),
    ("application-x-bittorrent", "download", "download", "TOR", "system", "Torrent"),
    ("application-x-executable", "orbit", "apps", "BIN", "system", "Ausführbar / Unity"),

    # Bonus files (ready for Orbit integration: APK, STEP, STL, 3MF)
    ("application-vnd.android.package-archive", "android", "android", "APK", "system", "Android APK"),
    ("model-step", "cad", "cube", "STEP", "media", "CAD STEP"),
    ("model-stl", "cad", "cube", "STL", "media", "3D STL"),
    ("model-3mf", "cad", "cube", "3MF", "media", "3D 3MF"),
]


def find_current_svg(sub: str, stem: str) -> pathlib.Path | None:
    candidates = [
        CURRENT_THEME / sub / "64" / f"{stem}.svg",
        CURRENT_THEME / sub / "48" / f"{stem}.svg",
        CURRENT_THEME / sub / "32" / f"{stem}.svg",
        CURRENT_THEME / sub / "scalable" / f"{stem}.svg",
        CURRENT_THEME / sub / "24" / f"{stem}.svg",
        CURRENT_THEME / sub / "16" / f"{stem}.svg",
    ]
    for p in candidates:
        if p.exists():
            return p
    return None


def svg_data_uri(path: pathlib.Path | None) -> str:
    if path is None or not path.exists():
        return ""
    raw = path.read_bytes()
    if len(raw) > 80_000:
        return ""
    return "data:image/svg+xml;base64," + base64.b64encode(raw).decode("ascii")


def write_index_theme() -> None:
    content = """[Icon Theme]
Name=Icons_merlin
Comment=Original Orbit Glass icon theme built for Orbit File Browser
DisplayDepth=32
Example=folder
FollowsColorScheme=false

Directories=places/64,mimetypes/64

[places/64]
Context=Places
Size=64
Type=Scalable
MinSize=16
MaxSize=256

[mimetypes/64]
Context=MimeTypes
Size=64
Type=Scalable
MinSize=16
MaxSize=256
"""
    (OUT / "index.theme").write_text(content, encoding="utf-8")


def write_readme(n_folders: int, n_files: int) -> None:
    (OUT / "README.md").write_text(
        f"""# Icons_merlin — Orbit Glass Icon Pack

100 % eigenständig generiertes Icon-Paket für **Orbit File Browser** (ohne Fremd-SVGs oder kopierte Pfade).

- **Ordner (`places/64/`):** {n_folders} SVG-Icons
- **Dateitypen (`mimetypes/64/`):** {n_files} SVG-Icons
- **Generator:** [generate_icons.py](./generate_icons.py) (parametrisch, jederzeit anpassbar)
- **Gegenüberstellung:** [compare.html](./compare.html) (Aktuell `merlin_new` vs. Neu `Icons_merlin`)
- **Lizenz:** Eigene Erstellung für Orbit (MIT-kompatibel)

## Neu generieren
```bash
python3 Icons_merlin/generate_icons.py
```

## Direkt in Orbit testen
Einstellungen → Icons → Eigenes Icon-Theme → `Icons_merlin` auswählen.
""",
        encoding="utf-8",
    )


def build_compare_html(items: List[dict]) -> None:
    data_json = json.dumps(items, ensure_ascii=False)
    doc = f"""<!doctype html>
<html lang="de">
<head>
<meta charset="utf-8"/>
<meta name="viewport" content="width=device-width,initial-scale=1"/>
<title>Icons_merlin — Vergleich (merlin_new vs. Orbit Glass)</title>
<style>
  :root {{
    --bg: #1e1e2e;
    --panel: #181825;
    --card: #24263a;
    --line: #343752;
    --text: #cdd6f4;
    --muted: #9399b2;
    --accent: #a6adc8;
    --purple: #cba6f7;
    --ok: #a6e3a1;
    --fix: #f38ba8;
    --icon-size: 64px;
  }}
  body.light {{
    --bg: #eef1f7;
    --panel: #ffffff;
    --card: #e5e9f2;
    --line: #cbd2e1;
    --text: #1e2436;
    --muted: #5b647d;
    --purple: #6366f1;
    --ok: #15803d;
    --fix: #be123c;
  }}
  * {{ box-sizing: border-box; }}
  body {{
    margin: 0; font-family: Inter, system-ui, -apple-system, sans-serif;
    background: var(--bg); color: var(--text); padding: 20px 24px 60px;
  }}
  header {{
    position: sticky; top: 0; z-index: 10;
    background: color-mix(in srgb, var(--panel) 92%, transparent);
    backdrop-filter: blur(10px);
    border: 1px solid var(--line); border-radius: 14px;
    padding: 14px 18px; margin-bottom: 18px;
    display: flex; flex-wrap: wrap; gap: 12px; align-items: center; justify-content: space-between;
  }}
  .title h1 {{ margin: 0; font-size: 18px; font-weight: 650; }}
  .title p {{ margin: 3px 0 0; font-size: 12.5px; color: var(--muted); }}
  .controls {{ display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }}
  .group {{
    display: inline-flex; background: var(--bg); border: 1px solid var(--line);
    border-radius: 9px; padding: 2px; gap: 2px;
  }}
  button, input {{
    font: inherit; font-size: 12.5px; color: var(--text);
    background: transparent; border: 0; border-radius: 7px; padding: 6px 10px;
    cursor: pointer;
  }}
  button:hover {{ background: color-mix(in srgb, var(--line) 55%, transparent); }}
  button.active {{ background: var(--purple); color: #11111b; font-weight: 600; }}
  input.search {{
    background: var(--bg); border: 1px solid var(--line); border-radius: 9px;
    padding: 6px 11px; width: 190px; cursor: text;
  }}
  .copy-btn {{
    background: color-mix(in srgb, var(--purple) 20%, var(--bg));
    border: 1px solid color-mix(in srgb, var(--purple) 55%, transparent);
    border-radius: 9px; padding: 6px 12px; font-weight: 600;
  }}
  .stats {{ font-size: 12px; color: var(--muted); margin-bottom: 12px; display: flex; gap: 14px; flex-wrap: wrap; }}
  .grid {{
    display: grid; grid-template-columns: repeat(auto-fill, minmax(272px, 1fr)); gap: 12px;
  }}
  .card {{
    background: var(--panel); border: 1px solid var(--line); border-radius: 12px;
    padding: 12px; display: flex; flex-direction: column; gap: 10px;
    transition: border-color .15s;
  }}
  .card.rated-ok {{ border-color: color-mix(in srgb, var(--ok) 65%, transparent); }}
  .card.rated-fix {{ border-color: color-mix(in srgb, var(--fix) 75%, transparent); }}
  .meta {{ display: flex; justify-content: space-between; align-items: baseline; gap: 8px; }}
  .meta .name {{ font-weight: 600; font-size: 13px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }}
  .meta .stem {{ font-size: 10.5px; color: var(--muted); font-family: ui-monospace, monospace; }}
  .pair {{
    display: grid; grid-template-columns: 1fr 1fr; gap: 8px;
  }}
  .slot {{
    background: var(--bg); border: 1px solid color-mix(in srgb, var(--line) 75%, transparent);
    border-radius: 10px; padding: 12px 6px 8px;
    display: flex; flex-direction: column; align-items: center; gap: 8px;
    min-height: calc(var(--icon-size) + 46px); justify-content: center;
  }}
  .slot img {{
    width: var(--icon-size); height: var(--icon-size); object-fit: contain;
    display: block;
  }}
  .slot .lbl {{ font-size: 10.5px; color: var(--muted); letter-spacing: .02em; }}
  .slot .missing {{
    width: var(--icon-size); height: var(--icon-size);
    display: flex; align-items: center; justify-content: center;
    font-size: 10.5px; color: var(--muted); border: 1px dashed var(--line); border-radius: 8px;
  }}
  .actions {{ display: grid; grid-template-columns: 1fr 1fr; gap: 6px; }}
  .actions button {{
    background: var(--card); border: 1px solid var(--line); border-radius: 8px;
    padding: 5px 8px; font-size: 12px;
  }}
  .actions button.ok.on {{ background: color-mix(in srgb, var(--ok) 22%, transparent); border-color: var(--ok); color: var(--ok); font-weight: 600; }}
  .actions button.fix.on {{ background: color-mix(in srgb, var(--fix) 22%, transparent); border-color: var(--fix); color: var(--fix); font-weight: 600; }}
</style>
</head>
<body>
<header>
  <div class="title">
    <h1>Icons_merlin — Gegenüberstellung</h1>
    <p>Links: aktuell (<code>merlin_new</code>) · Rechts: 100 % neu designt (<strong>Orbit Glass</strong>, eigenständig)</p>
  </div>
  <div class="controls">
    <input class="search" id="q" placeholder="Icon suchen…"/>
    <div class="group" id="cats">
      <button data-cat="all" class="active">Alle</button>
      <button data-cat="folder">Ordner</button>
      <button data-cat="docs">Dokumente</button>
      <button data-cat="code">Code</button>
      <button data-cat="media">Medien &amp; 3D</button>
      <button data-cat="system">Archive &amp; System</button>
    </div>
    <div class="group" id="sizes">
      <button data-sz="16">16</button>
      <button data-sz="32">32</button>
      <button data-sz="64" class="active">64</button>
      <button data-sz="96">96</button>
    </div>
    <button class="copy-btn" id="themeBtn">Hell/Dunkel</button>
    <button class="copy-btn" id="copyBtn">Feedback kopieren</button>
  </div>
</header>
<div class="stats" id="stats"></div>
<div class="grid" id="grid"></div>
<script>
const ITEMS = {data_json};
const STORE = 'orbit_glass_review_v1';
let votes = {{}};
try {{ votes = JSON.parse(localStorage.getItem(STORE) || '{{}}'); }} catch {{}}
let cat = 'all', query = '';
const grid = document.getElementById('grid');
const stats = document.getElementById('stats');

function save() {{ try {{ localStorage.setItem(STORE, JSON.stringify(votes)); }} catch {{}} }}
function renderStats() {{
  const ok = ITEMS.filter(i => votes[i.key] === 'ok').length;
  const fix = ITEMS.filter(i => votes[i.key] === 'fix').length;
  const missing = ITEMS.filter(i => !i.oldUri).length;
  stats.textContent = `${{ITEMS.length}} Icons gesamt · ${{missing}} bisher ohne Vorlage in merlin_new · Bewertet: ${{ok}} Gut, ${{fix}} Nachbessern`;
}}
function render() {{
  grid.innerHTML = '';
  const list = ITEMS.filter(i =>
    (cat === 'all' || i.cat === cat) &&
    (!query || i.label.toLowerCase().includes(query) || i.stem.toLowerCase().includes(query))
  );
  for (const it of list) {{
    const v = votes[it.key];
    const card = document.createElement('div');
    card.className = 'card' + (v === 'ok' ? ' rated-ok' : v === 'fix' ? ' rated-fix' : '');
    const oldEl = it.oldUri ? `<img src="${{it.oldUri}}" alt="alt"/>` : `<div class="missing">fehlt</div>`;
    card.innerHTML = `
      <div>
        <div class="meta"><span class="name">${{it.label}}</span></div>
        <div class="stem">${{it.sub}}/${{it.stem}}.svg</div>
      </div>
      <div class="pair">
        <div class="slot">${{oldEl}}<span class="lbl">Aktuell</span></div>
        <div class="slot"><img src="${{it.newUri}}" alt="neu"/><span class="lbl">Neu</span></div>
      </div>
      <div class="actions">
        <button class="ok ${{v==='ok'?'on':''}}">👍 Gut</button>
        <button class="fix ${{v==='fix'?'on':''}}">🔧 Besser</button>
      </div>`;
    card.querySelector('.ok').onclick = () => {{ votes[it.key] = v === 'ok' ? undefined : 'ok'; save(); render(); }};
    card.querySelector('.fix').onclick = () => {{ votes[it.key] = v === 'fix' ? undefined : 'fix'; save(); render(); }};
    grid.appendChild(card);
  }}
  renderStats();
}}
document.getElementById('cats').onclick = e => {{
  if (!e.target.dataset.cat) return;
  cat = e.target.dataset.cat;
  document.querySelectorAll('#cats button').forEach(b => b.classList.toggle('active', b === e.target));
  render();
}};
document.getElementById('sizes').onclick = e => {{
  if (!e.target.dataset.sz) return;
  document.documentElement.style.setProperty('--icon-size', e.target.dataset.sz + 'px');
  document.querySelectorAll('#sizes button').forEach(b => b.classList.toggle('active', b === e.target));
}};
document.getElementById('q').oninput = e => {{ query = e.target.value.trim().toLowerCase(); render(); }};
document.getElementById('themeBtn').onclick = () => document.body.classList.toggle('light');
document.getElementById('copyBtn').onclick = async () => {{
  const ok = ITEMS.filter(i => votes[i.key] === 'ok').map(i => `${{i.sub}}/${{i.stem}}`);
  const fix = ITEMS.filter(i => votes[i.key] === 'fix').map(i => `${{i.sub}}/${{i.stem}} (${{i.label}})`);
  const txt = `Orbit Glass Feedback:\\nNachbessern (${{fix.length}}): ${{fix.join(', ') || 'keine'}}\\nGut (${{ok.length}}): ${{ok.join(', ') || 'keine'}}`;
  try {{ await navigator.clipboard.writeText(txt); alert('Feedback kopiert!'); }} catch {{ prompt('Kopieren:', txt); }}
}};
render();
</script>
</body>
</html>
"""
    (OUT / "compare.html").write_text(doc, encoding="utf-8")


def write_orbit_pack_json() -> int:
    """Writes Assets/icons/merlin.json with every logical key Orbit's IconPack/Freedesktop maps use."""
    logical_to_file: Dict[str, Tuple[str, str]] = {
        # Folders (all 44 Freedesktop.Map keys + 13 IconPack extras)
        "folder-base": ("places", "folder"),
        "folder-desktop": ("places", "user-desktop"),
        "folder-download": ("places", "folder-download"),
        "folder-docs": ("places", "folder-documents"),
        "folder-images": ("places", "folder-pictures"),
        "folder-audio": ("places", "folder-music"),
        "folder-video": ("places", "folder-videos"),
        "folder-home": ("places", "user-home"),
        "folder-trash": ("places", "user-trash"),
        "folder-src": ("places", "folder-development"),
        "folder-scripts": ("places", "folder-script"),
        "folder-public": ("places", "folder-publicshare"),
        "folder-template": ("places", "folder-templates"),
        "folder-temp": ("places", "folder-temp"),
        "folder-git": ("places", "folder-git"),
        "folder-github": ("places", "folder-github"),
        "folder-gitlab": ("places", "folder-gitlab"),
        "folder-node": ("places", "folder-node"),
        "folder-vscode": ("places", "folder-vscode"),
        "folder-config": ("places", "folder-config"),
        "folder-dist": ("places", "folder-build"),
        "folder-archive": ("places", "folder-archive"),
        "folder-backup": ("places", "folder-backup"),
        "folder-keys": ("places", "folder-keys"),
        "folder-private": ("places", "folder-private"),
        "folder-secure": ("places", "folder-lock"),
        "folder-font": ("places", "folder-fonts"),
        "folder-link": ("places", "folder-link"),
        "folder-shared": ("places", "folder-favorites"),
        "folder-project": ("places", "folder-projects"),
        "folder-packages": ("places", "folder-packages"),
        "folder-mail": ("places", "folder-mail"),
        "folder-app": ("places", "folder-applications"),
        "folder-games": ("places", "folder-games"),
        "folder-server": ("places", "folder-network"),
        "folder-database": ("places", "folder-database"),
        "folder-docker": ("places", "folder-docker"),
        "folder-android": ("places", "folder-android"),
        "folder-windows": ("places", "folder-windows"),
        "folder-test": ("places", "folder-test"),
        "folder-log": ("places", "folder-log"),
        "folder-tools": ("places", "folder-tools"),
        "folder-upload": ("places", "folder-upload"),
        "folder-other": ("places", "folder"),
        # Extra folder-* keys used by IconPack.FolderNames
        "folder-cloud": ("places", "folder-cloud"),
        "folder-blender": ("places", "folder-blender"),
        "folder-api": ("places", "folder-api"),
        "folder-components": ("places", "folder-components"),
        "folder-theme": ("places", "folder-theme"),
        "folder-utils": ("places", "folder-utils"),
        "folder-rust": ("places", "folder-rust"),
        "folder-python": ("places", "folder-python"),
        "folder-lib": ("places", "folder-lib"),
        "folder-resource": ("places", "folder-resource"),
        "folder-target": ("places", "folder-target"),
        "folder-ios": ("places", "folder-ios"),
        "folder-helper": ("places", "folder-helper"),
        "folder-filter": ("places", "folder-filter"),
        "folder-claude": ("places", "folder-claude"),
        "folder-cursor": ("places", "folder-cursor"),

        # Documents & text
        "document": ("mimetypes", "text-x-generic"),
        "readme": ("mimetypes", "text-x-readme"),
        "license": ("mimetypes", "text-x-copying"),
        "changelog": ("mimetypes", "text-x-changelog"),
        "markdown": ("mimetypes", "text-markdown"),
        "mdx": ("mimetypes", "text-markdown"),
        "log": ("mimetypes", "text-x-log"),
        "todo": ("mimetypes", "text-x-generic"),
        "pdf": ("mimetypes", "application-pdf"),
        "word": ("mimetypes", "x-office-document"),
        "table": ("mimetypes", "x-office-spreadsheet"),
        "powerpoint": ("mimetypes", "x-office-presentation"),
        "epub": ("mimetypes", "application-epub+zip"),
        "email": ("mimetypes", "message-rfc822"),
        "subtitles": ("mimetypes", "application-x-subrip"),
        "font": ("mimetypes", "font-x-generic"),

        # Code & config
        "javascript": ("mimetypes", "application-javascript"),
        "typescript": ("mimetypes", "application-typescript"),
        "typescript-def": ("mimetypes", "application-typescript"),
        "react": ("mimetypes", "text-x-javascript"),
        "react-ts": ("mimetypes", "text-x-typescript"),
        "python": ("mimetypes", "text-x-python"),
        "jupyter": ("mimetypes", "application-x-ipynb+json"),
        "csharp": ("mimetypes", "text-x-csharp"),
        "visualstudio": ("mimetypes", "text-x-csharp"),
        "cpp": ("mimetypes", "text-x-c++src"),
        "c": ("mimetypes", "text-x-csrc"),
        "h": ("mimetypes", "text-x-chdr"),
        "hpp": ("mimetypes", "text-x-c++hdr"),
        "java": ("mimetypes", "text-x-java"),
        "jar": ("mimetypes", "application-x-java-archive"),
        "javaclass": ("mimetypes", "application-x-java"),
        "go": ("mimetypes", "text-x-go"),
        "go-mod": ("mimetypes", "text-x-go"),
        "rust": ("mimetypes", "text-rust"),
        "ruby": ("mimetypes", "application-x-ruby"),
        "php": ("mimetypes", "application-x-php"),
        "swift": ("mimetypes", "text-x-swift"),
        "kotlin": ("mimetypes", "text-x-kotlin"),
        "dart": ("mimetypes", "text-x-dart"),
        "lua": ("mimetypes", "text-x-lua"),
        "r": ("mimetypes", "text-x-r"),
        "scala": ("mimetypes", "text-x-scala"),
        "zig": ("mimetypes", "text-x-zig"),
        "console": ("mimetypes", "application-x-shellscript"),
        "powershell": ("mimetypes", "application-x-powershell"),
        "html": ("mimetypes", "text-html"),
        "css": ("mimetypes", "text-css"),
        "sass": ("mimetypes", "text-x-scss"),
        "less": ("mimetypes", "text-x-less"),
        "vue": ("mimetypes", "text-x-vue"),
        "svelte": ("mimetypes", "text-x-svelte"),
        "json": ("mimetypes", "application-json"),
        "xml": ("mimetypes", "application-xml"),
        "yaml": ("mimetypes", "application-x-yaml"),
        "toml": ("mimetypes", "application-toml"),
        "settings": ("mimetypes", "text-x-ini"),
        "tune": ("mimetypes", "text-x-ini"),
        "editorconfig": ("mimetypes", "text-x-ini"),
        "tsconfig": ("mimetypes", "application-json"),
        "jsconfig": ("mimetypes", "application-json"),
        "nodejs": ("mimetypes", "application-json"),
        "npm": ("mimetypes", "application-json"),
        "makefile": ("mimetypes", "text-x-makefile"),
        "docker": ("mimetypes", "text-dockerfile"),
        "git": ("mimetypes", "text-x-git"),
        "diff": ("mimetypes", "text-x-patch"),
        "sql": ("mimetypes", "application-sql"),
        "database": ("mimetypes", "application-x-sqlite3"),
        "graphql": ("mimetypes", "application-graphql"),
        "proto": ("mimetypes", "text-x-protobuf"),
        "gradle": ("mimetypes", "text-x-gradle"),
        "terraform": ("mimetypes", "text-x-terraform"),
        "nix": ("mimetypes", "text-x-nix"),
        "http": ("mimetypes", "text-html"),
        "url": ("mimetypes", "application-x-mswinurl"),
        "hosts": ("mimetypes", "text-x-generic"),
        "claude": ("mimetypes", "text-markdown"),
        "contributing": ("mimetypes", "text-markdown"),

        # Media & 3D
        "image": ("mimetypes", "image-x-generic"),
        "svg": ("mimetypes", "image-svg+xml"),
        "adobe-photoshop": ("mimetypes", "image-vnd.adobe.photoshop"),
        "adobe-illustrator": ("mimetypes", "application-illustrator"),
        "figma": ("mimetypes", "image-x-generic"),
        "blender": ("mimetypes", "application-x-blender"),
        "3d": ("mimetypes", "model"),
        "video": ("mimetypes", "video-x-generic"),
        "audio": ("mimetypes", "audio-x-generic"),

        # Archives, system, security & bonus direct-extension icons
        "zip": ("mimetypes", "application-zip"),
        "disc": ("mimetypes", "application-x-cd-image"),
        "exe": ("mimetypes", "application-x-ms-dos-executable"),
        "dll": ("mimetypes", "application-x-sharedlib"),
        "regedit": ("mimetypes", "text-x-ini"),
        "key": ("mimetypes", "application-pgp-keys"),
        "certificate": ("mimetypes", "application-certificate"),
        "lock": ("mimetypes", "application-pgp-encrypted"),
        "download": ("mimetypes", "application-x-bittorrent"),
        "unity": ("mimetypes", "application-x-executable"),
        "apk": ("mimetypes", "application-vnd.android.package-archive"),
        "step": ("mimetypes", "model-step"),
        "stp": ("mimetypes", "model-step"),
        "3mf": ("mimetypes", "model-3mf"),
    }
    icons: Dict[str, str] = {}
    for logical, (sub, stem) in logical_to_file.items():
        p = OUT / sub / "64" / f"{stem}.svg"
        assert p.exists(), f"Missing SVG for {logical}: {p}"
        icons[logical] = p.read_text(encoding="utf-8")
    pack_path = OUT.parent / "Assets" / "icons" / "merlin.json"
    pack_path.parent.mkdir(parents=True, exist_ok=True)
    payload = {
        "name": "Merlin",
        "credit": "Orbit Glass — original icons for Orbit File Browser (MIT)",
        "icons": icons,
    }
    pack_path.write_text(json.dumps(payload, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    return len(icons)


def main() -> None:
    places_dir = OUT / "places" / "64"
    mimes_dir = OUT / "mimetypes" / "64"
    places_dir.mkdir(parents=True, exist_ok=True)
    mimes_dir.mkdir(parents=True, exist_ok=True)

    compare_items: List[dict] = []

    for stem, pal, emb, label in FOLDERS:
        svg = folder_svg(pal, emb)
        p = places_dir / f"{stem}.svg"
        p.write_text(svg, encoding="utf-8")
        assert len(svg.encode("utf-8")) < 64_000, f"{stem} too large"
        compare_items.append({
            "key": f"places/{stem}",
            "sub": "places",
            "stem": stem,
            "cat": "folder",
            "label": label,
            "oldUri": svg_data_uri(find_current_svg("places", stem)),
            "newUri": svg_data_uri(p),
        })

    for stem, pal, emb, tag, cat, label in FILES:
        svg = file_svg(pal, emb, tag)
        p = mimes_dir / f"{stem}.svg"
        p.write_text(svg, encoding="utf-8")
        assert len(svg.encode("utf-8")) < 64_000, f"{stem} too large"
        compare_items.append({
            "key": f"mimetypes/{stem}",
            "sub": "mimetypes",
            "stem": stem,
            "cat": cat,
            "label": label,
            "oldUri": svg_data_uri(find_current_svg("mimetypes", stem)),
            "newUri": svg_data_uri(p),
        })

    write_index_theme()
    write_readme(len(FOLDERS), len(FILES))
    build_compare_html(compare_items)
    n_pack = write_orbit_pack_json()
    print(f"Generated {len(FOLDERS)} folder SVGs + {len(FILES)} filetype SVGs = {len(compare_items)} total icons.")
    print(f"Packaged {n_pack} logical keys into Assets/icons/merlin.json")
    print(f"Output: {OUT}")


if __name__ == "__main__":
    main()
