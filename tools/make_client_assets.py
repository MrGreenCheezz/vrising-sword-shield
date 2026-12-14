# Puts the pictures and the shield model the client part carries inside itself (embedded resources) into
# mods/SwordShield/Client/Assets:
#   icons: his pictures (exports/swordshield-icons) cut to 256 x 256 (the game's own icons are 128; tooltips draw bigger);
#   shield models: the game-format files shield_optimize.py wrote (part0.vtx / part0.idx, colour, mask, DXT5nm normal).
#
#   python -I make_client_assets.py
import os, shutil, sys
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, '..', '..', '..'))
ICONS = os.path.join(ROOT, 'exports', 'swordshield-icons')
SHIELDS = os.path.join(ROOT, 'exports', 'generated-shields')
OUT = os.path.join(HERE, '..', 'Client', 'Assets')
os.makedirs(OUT, exist_ok=True)

icons = {
    'icon_item_t03.png': os.path.join(ICONS, 'swords', 'T03_Copper.png'),
    'icon_item_t04.png': os.path.join(ICONS, 'swords', 'T04_Copper_Reinforced.png'),
    'icon_item_t05.png': os.path.join(ICONS, 'swords', 'T05_Iron.png'),
    'icon_item_t06.png': os.path.join(ICONS, 'swords', 'T06_Iron_Reinforced.png'),
    'icon_item_t07.png': os.path.join(ICONS, 'swords', 'T07_DarkSilver.png'),
    'icon_item_t08.png': os.path.join(ICONS, 'swords', 'T08_Sanguine.png'),
    'icon_item_a06.png': os.path.join(ICONS, 'swords', 'T06_Ancestral.png'),
    'icon_item_a08.png': os.path.join(ICONS, 'swords', 'T08_Ancestral.png'),
    'icon_item_u08.png': os.path.join(ICONS, 'swords', 'T08_Legendary.png'),
    'icon_parry.png': os.path.join(ICONS, 'abilities', 'Q_Parry.jpg'),
    'icon_bash.png': os.path.join(ICONS, 'abilities', 'E_ShieldBash.jpg'),
}
for name, src in icons.items():
    im = Image.open(src).convert('RGBA')
    # resized premultiplied, so that the colour of see-through pixels does not bleed into the edge
    im = im.convert('RGBa').resize((256, 256), Image.LANCZOS).convert('RGBA')
    im.save(os.path.join(OUT, name), optimize=True)
    print('icon', name, '<-', os.path.relpath(src, ROOT))

# (0.8.0) a shield per tier, matched to the shields on his icons (exports/swordshield-icons/_swords-by-tier.png)
shields = {'t03': 'shield_08', 't04': 'shield_09', 't05': 'shield_04', 't06': 'shield_05', 't07': 'shield_01', 't08': 'shield_00',
           'a06': 'shield_10', 'u08': 'shield_07'}
for tier, folder in shields.items():
    src = os.path.join(SHIELDS, folder)
    for part, as_name in (('part0.vtx', 'vtx'), ('part0.idx', 'idx')):
        shutil.copyfile(os.path.join(src, part), os.path.join(OUT, f'shield_{tier}.{as_name}'))
    for tex in ('shield_bc', 'shield_mask', 'shield_n_game'):
        im = Image.open(os.path.join(src, tex + '.png'))
        im.save(os.path.join(OUT, f'{tex.replace("shield", "shield_" + tier)}.png'), optimize=True)
    print('shield', tier, '<-', os.path.relpath(src, ROOT))
for f in sorted(os.listdir(OUT)):
    print(f'  {f:28s} {os.path.getsize(os.path.join(OUT, f)) // 1024} KB')
