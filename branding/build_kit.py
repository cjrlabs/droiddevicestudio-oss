"""Builds the DroidDevice Studio logo masters (mark, small-size cut, lockups) as clean path-only SVGs.

Usage: python -I branding/build_kit.py branding <path to Inter-4.1.zip>
Needs fonttools. The wordmark is Inter Display SemiBold (OFL-1.1), converted to outlines.
"""
import io
import os
import re
import sys
import zipfile

from fontTools.pens.svgPathPen import SVGPathPen
from fontTools.pens.transformPen import TransformPen
from fontTools.ttLib import TTFont

out, inter_zip = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)

TEAL = '#007F66'        # mark and accent on light backgrounds
TEAL_LIGHT = '#40CFAE'  # mark and accent on dark backgrounds
INK = '#1D1D1F'
PAPER = '#F5F5F7'
TITLE = 'DroidDevice Studio'


def d_shape(x0, y0, h, r_corner, straight):
    """D: straight left side with rounded corners, right side a half circle of radius h/2."""
    R = h / 2
    xs = x0 + straight
    return (f"M{x0+r_corner},{y0}H{xs}A{R},{R} 0 0 1 {xs},{y0+h}H{x0+r_corner}"
            f"A{r_corner},{r_corner} 0 0 1 {x0},{y0+h-r_corner}V{y0+r_corner}A{r_corner},{r_corner} 0 0 1 {x0+r_corner},{y0}Z")


def small_d(cx, cy, r_out, r_in, stem_w, stem_top, r_end):
    """Lowercase d as a cut-out: round bowl, stem flush with the bowl's right edge, rounded stem ends.
    The bowl's own counter is a separate circle (an island under even-odd)."""
    right = cx + r_out
    left = right - stem_w
    # Where the stem's left edge meets the bowl.
    dy = (r_out ** 2 - (left - cx) ** 2) ** 0.5
    y_meet = cy - dy
    bottom = cy + r_out
    outline = (f"M{left},{y_meet:.2f}V{stem_top + r_end}A{r_end},{r_end} 0 0 1 {right},{stem_top + r_end}"
               f"V{bottom - r_end}A{r_end},{r_end} 0 0 1 {right - r_end},{bottom}H{cx}"
               f"A{r_out},{r_out} 0 1 1 {left},{y_meet:.2f}Z")
    counter = f"M{cx},{cy - r_in}A{r_in},{r_in} 0 1 0 {cx},{cy + r_in}A{r_in},{r_in} 0 1 0 {cx},{cy - r_in}Z"
    return outline + counter


# --- Mark (256 grid): the iD sibling. Same D as iDevice Studio; the counter holds a lowercase d.
#     Ring and stem are both 24 units; the d sits slightly right of the D's centre for optical balance.
MARK = d_shape(36, 32, 192, 24, 88) + small_d(118, 152, 44, 20, 24, 60, 12)
# --- Small-size cut for 16-24 px on a 16 px grid (1 px = 16 units): 2 px ring and stem, 1 px counter.
SMALL = d_shape(32, 32, 192, 16, 96) + small_d(112, 144, 48, 16, 32, 48, 16)


def svg(path_d, fill, w=256, h=256):
    return (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w} {h}" role="img" aria-label="{TITLE}">'
            f'<title>{TITLE}</title><path fill="{fill}" fill-rule="evenodd" d="{path_d}"/></svg>\n')


def write(name, text):
    open(os.path.join(out, name), 'w', encoding='utf-8', newline='\n').write(text)


write('mark.svg', svg(MARK, TEAL))
write('mark-black.svg', svg(MARK, '#000'))
write('mark-small.svg', svg(SMALL, TEAL))
write('mark-small-black.svg', svg(SMALL, '#000'))

# --- Wordmark
z = zipfile.ZipFile(inter_zip)
font = TTFont(io.BytesIO(z.read('extras/ttf/InterDisplay-SemiBold.ttf')))
upm = font['head'].unitsPerEm
cap = font['OS/2'].sCapHeight
gs = font.getGlyphSet()
cmap = font.getBestCmap()
hmtx = font['hmtx']
TRACK = -0.01  # slight negative tracking for display size, in em


def text_path(text, x, baseline, size):
    s = size / upm
    pen_x = 0.0
    parts = []
    for ch in text:
        g = cmap[ord(ch)]
        sp = SVGPathPen(gs)
        gs[g].draw(TransformPen(sp, (s, 0, 0, -s, x + pen_x * s, baseline)))
        parts.append(sp.getCommands())
        pen_x += hmtx[g][0] + TRACK * upm
    return ' '.join(parts), (pen_x - TRACK * upm) * s


def round_cmds(d):
    return re.sub(r'-?\d+\.\d+', lambda m: f'{float(m.group()):.2f}'.rstrip('0').rstrip('.'), d)


# Horizontal lockup: mark 256 high; cap height = 40 % of the mark, centred on the D's centre line.
size = 0.40 * 256 * upm / cap
mark_right = 36 + 88 + 96
gap = 56
baseline = 128 + 0.40 * 256 / 2
word, width = text_path(TITLE, mark_right + gap, baseline, size)
total_w = int(mark_right + gap + width + 36)
lock = (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {total_w} 256" role="img" aria-label="{TITLE}">'
        f'<title>{TITLE}</title><path fill="{{mark}}" fill-rule="evenodd" d="{MARK}"/>'
        f'<path fill="{{text}}" d="{round_cmds(word)}"/></svg>\n')
write('lockup-horizontal.svg', lock.format(mark=TEAL, text=INK))
write('lockup-horizontal-black.svg', lock.format(mark='#000', text='#000'))
write('lockup-horizontal-white.svg', lock.format(mark='#FFF', text='#FFF'))
write('lockup-horizontal-dark.svg', lock.format(mark=TEAL_LIGHT, text=PAPER))

# Stacked lockup: mark on top, wordmark centred below.
s_size = 0.22 * 256 * upm / cap
s_word, s_width = text_path(TITLE, 0, 0, s_size)
W = int(max(256, s_width) + 64)
mx = (W - 256) / 2
tx = (W - s_width) / 2
H = 256 + 40 + int(0.22 * 256) + 32
stack = (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {W} {H}" role="img" aria-label="{TITLE}">'
         f'<title>{TITLE}</title><g transform="translate({mx:.2f},0)"><path fill="{{mark}}" fill-rule="evenodd" d="{MARK}"/></g>'
         f'<g transform="translate({tx:.2f},{256 + 40 + 0.22 * 256:.2f})"><path fill="{{text}}" d="{round_cmds(s_word)}"/></g></svg>\n')
write('lockup-stacked.svg', stack.format(mark=TEAL, text=INK))
write('lockup-stacked-black.svg', stack.format(mark='#000', text='#000'))
print('written to', out, '| horizontal width', total_w)
print('MARK', MARK)
