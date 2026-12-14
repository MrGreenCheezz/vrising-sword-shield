# «Меч и щит» — web page for strikes and weapons (his choice 2026-12-11: «давай через веб сделаем»).
#
#   python mods/SwordShield/web/serve.py        then open http://127.0.0.1:8765
#   (or double-click web.bat beside this file)
#
# Local only: listens on 127.0.0.1, nothing leaves the computer. Serves the page and:
#   GET  /api/pack    the weapon file (mods/SwordShield/Shared/Packs/swordshield.json, built into the mod)
#   PUT  /api/pack    writes it back; the old one is kept in web/backups first
#   GET  /api/clips   his clips' default hit times (from Client/Anim/OwnAnimData.cs)
#   GET  /files/anims.glb   his animations with the model (mods/AnimLab/anims/FullAnimWithModel.glb)
#   GET  /files/shield.glb  the shield the mod shows (exports/generated-shields/shield_08/shield_low.glb)
#   GET  /files/vampire/... the game's vampire and its clips (exports/vampire: AssetPeek `rig` and `clips`)
#   GET  /api/shields       the shield models the mod can show: t03 (inside the mod, Client/Assets) and the folders of
#                           exports/generated-shields (shield_optimize.py's output, what the game's models folder takes)
#   GET  /files/shields/<name>/<file>  part0.vtx, part0.idx, shield_bc.png of one of them
# Only these files are read or written. Standard library only.
import datetime
import http.server
import json
import os
import re
import sys
import urllib.parse
import webbrowser

WEB = os.path.dirname(os.path.abspath(__file__))
MOD = os.path.dirname(WEB)
REPO = os.path.dirname(os.path.dirname(MOD))
PACK = os.path.join(MOD, 'Shared', 'Packs', 'swordshield.json')
CLIPS = os.path.join(MOD, 'Client', 'Anim', 'OwnAnimData.cs')
FILES = {
    '/files/anims.glb': os.path.join(REPO, 'mods', 'AnimLab', 'anims', 'FullAnimWithModel.glb'),
    '/files/shield.glb': os.path.join(REPO, 'exports', 'generated-shields', 'shield_08', 'shield_low.glb'),
}
BACKUPS = os.path.join(WEB, 'backups')
VAMPIRE = os.path.join(REPO, 'exports', 'vampire')
SHIELDS = os.path.join(REPO, 'exports', 'generated-shields')
ASSETS = os.path.join(MOD, 'Client', 'Assets')
SHIELD_FILES = ('part0.vtx', 'part0.idx', 'shield_bc.png')


# (0.8.0) the shields inside the mod: Client/Assets/shield_<name>.vtx (tools/make_client_assets.py: one per tier)
IN_MOD = {'t03': 'shield_08', 't04': 'shield_09', 't05': 'shield_04', 't06': 'shield_05', 't07': 'shield_01', 't08': 'shield_00',
          'a06': 'shield_10', 'u08': 'shield_07'}


def in_mod(name):
    return os.path.isfile(os.path.join(ASSETS, 'shield_%s.vtx' % name))


def shield_file(name, file):
    """Where a shield model's file lies: inside the mod (Client/Assets/shield_<name>.*) or a folder of the exports."""
    if file not in SHIELD_FILES or not re.fullmatch(r'[A-Za-z0-9_\-]+', name):
        return None
    if in_mod(name):
        return os.path.join(ASSETS, {'part0.vtx': 'shield_%s.vtx', 'part0.idx': 'shield_%s.idx', 'shield_bc.png': 'shield_%s_bc.png'}[file] % name)
    return os.path.join(SHIELDS, name, file)


def shields():
    out = []
    for f in sorted(os.listdir(ASSETS)):
        m = re.fullmatch(r'shield_([A-Za-z0-9]+)\.vtx', f)
        if m:
            out.append({'name': m.group(1), 'title': '%s — щит внутри мода (%s)' % (m.group(1), IN_MOD.get(m.group(1), '?')), 'inMod': True})
    if os.path.isdir(SHIELDS):
        for d in sorted(os.listdir(SHIELDS)):
            if all(os.path.isfile(os.path.join(SHIELDS, d, f)) for f in SHIELD_FILES):
                out.append({'name': d, 'title': d + ' — папка моделей', 'inMod': False})
    return out
PORT = int(os.environ.get('SWORDSHIELD_WEB_PORT', '8765'))


def strip_comments(text):
    # whole-line // comments only (a JSON string never spans lines)
    return '\n'.join(line for line in text.split('\n') if not line.lstrip().startswith('//'))


def clips():
    text = open(CLIPS, encoding='utf-8').read()
    joints = re.search(r'Joints = \{([^}]*)\}', text).group(1)
    joints = re.findall(r'"([^"]+)"', joints)
    out = []
    for m in re.finditer(r'new Clip\("([^"]+)", "([^"]*)", (\d+), ([0-9.]+)f, ([0-9.]+)f, ([0-9.]+)f,\s*"([^"]*)"', text):
        out.append({'name': m.group(1), 'title': m.group(2), 'fps': int(m.group(3)), 'length': float(m.group(4)),
                    'hitStart': float(m.group(5)), 'hitEnd': float(m.group(6)), 'joints': joints,
                    'data': [float(x) for x in m.group(7).split()]})
    return out


class Handler(http.server.SimpleHTTPRequestHandler):
    def __init__(self, *a, **k):
        super().__init__(*a, directory=WEB, **k)

    def log_message(self, fmt, *args):
        sys.stderr.write('%s %s\n' % (datetime.datetime.now().strftime('%H:%M:%S'), fmt % args))

    def send(self, code, body, kind='application/json; charset=utf-8'):
        data = body.encode('utf-8') if isinstance(body, str) else body
        self.send_response(code)
        self.send_header('Content-Type', kind)
        self.send_header('Content-Length', str(len(data)))
        self.send_header('Cache-Control', 'no-store')
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        path = self.path.split('?')[0]
        if path == '/api/pack':
            return self.send(200, open(PACK, encoding='utf-8').read())
        if path == '/api/clips':
            return self.send(200, json.dumps(clips(), ensure_ascii=False))
        if path == '/api/shields':
            return self.send(200, json.dumps(shields()))
        if path.startswith('/files/shields/'):
            parts = urllib.parse.unquote(path[len('/files/shields/'):]).split('/')
            f = shield_file(parts[0], parts[1]) if len(parts) == 2 else None
            if not f or not os.path.isfile(f):
                return self.send(404, json.dumps({'error': 'no shield file ' + '/'.join(parts)}))
            return self.send(200, open(f, 'rb').read(), 'image/png' if f.endswith('.png') else 'application/octet-stream')
        if path.startswith('/files/vampire/'):
            rel = urllib.parse.unquote(path[len('/files/vampire/'):])
            f = os.path.normpath(os.path.join(VAMPIRE, rel))
            if not f.startswith(VAMPIRE + os.sep) or not os.path.isfile(f):
                return self.send(404, json.dumps({'error': 'no file ' + rel}))
            kind = {'.json': 'application/json', '.png': 'image/png'}.get(os.path.splitext(f)[1], 'application/octet-stream')
            return self.send(200, open(f, 'rb').read(), kind)
        if path in FILES:
            f = FILES[path]
            if not os.path.exists(f):
                return self.send(404, json.dumps({'error': 'no file ' + f}))
            return self.send(200, open(f, 'rb').read(), 'model/gltf-binary')
        return super().do_GET()

    def do_PUT(self):
        if self.path.split('?')[0] != '/api/pack':
            return self.send(404, '{"error":"only /api/pack can be written"}')
        n = int(self.headers.get('Content-Length', '0'))
        if n <= 0 or n > 2_000_000:
            return self.send(400, '{"error":"empty or too large"}')
        text = self.rfile.read(n).decode('utf-8')
        try:
            data = json.loads(strip_comments(text))
            if data.get('format') != 1 or not data.get('id') or not isinstance(data.get('copies'), list):
                raise ValueError('not a weapon file (format 1, id, copies)')
        except Exception as e:
            return self.send(400, json.dumps({'error': 'not saved: ' + str(e)}, ensure_ascii=False))
        os.makedirs(BACKUPS, exist_ok=True)
        stamp = datetime.datetime.now().strftime('%Y%m%d-%H%M%S')
        backup = os.path.join(BACKUPS, 'swordshield-%s.json' % stamp)
        with open(PACK, encoding='utf-8') as old, open(backup, 'w', encoding='utf-8', newline='') as b:
            b.write(old.read())
        with open(PACK, 'w', encoding='utf-8', newline='') as f:
            f.write(text)
        return self.send(200, json.dumps({'saved': PACK, 'backup': backup}, ensure_ascii=False))


if __name__ == '__main__':
    server = http.server.ThreadingHTTPServer(('127.0.0.1', PORT), Handler)
    print('«Меч и щит»: http://127.0.0.1:%d  (Ctrl+C to stop)' % PORT, flush=True)
    if '--open' in sys.argv:
        webbrowser.open('http://127.0.0.1:%d' % PORT)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
