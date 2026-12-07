"""Verify shipped glyphs and the font actually selected by the card labels."""
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
font = (ROOT / 'main/fonts/passport_font.c').read_text(encoding='utf-8')
glyphs = {int(n, 16) for n in re.findall(r'/\* U\+([0-9A-Fa-f]+)', font)}
sources = [*(ROOT / 'main').glob('passport*.c'), *(ROOT / 'windows').glob('*.cs')]
needed = {ord(c) for path in sources for c in path.read_text(encoding='utf-8') if ord(c) > 127}
assert not needed - glyphs, 'Missing glyphs: ' + ''.join(map(chr, sorted(needed - glyphs)))
screen = (ROOT / 'main/passport_screen.c').read_text(encoding='utf-8')
assert screen.count('lv_label_create(') == 1 and 'lv_obj_set_style_text_font(obj,&passport_font,0)' in screen
print(f'Passport font: {len(needed)} required non-ASCII characters, {len(glyphs)} glyphs, no missing UI characters')
