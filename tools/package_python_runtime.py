"""Build a small app-owned Python runtime from an installed CPython (no site packages)."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import sys
import zipfile

parser = argparse.ArgumentParser()
parser.add_argument('--source', type=Path, default=Path(sys.base_prefix))
parser.add_argument('--destination', type=Path, required=True)
args = parser.parse_args()
source, dest = args.source.resolve(), args.destination.resolve()
if dest.exists():
    raise SystemExit('Destination already exists; choose a fresh runtime directory.')
if not (source / 'Lib' / 'encodings').is_dir():
    raise SystemExit('An installed Windows CPython distribution is required.')
version = '%d%d' % sys.version_info[:2]
required = ['python.exe', 'python' + version + '.dll', 'LICENSE.txt']
if any(not (source / name).is_file() for name in required):
    raise SystemExit('Python runtime files are incomplete.')
dest.mkdir(parents=True)
for name in required + ['python3.dll', 'vcruntime140.dll', 'vcruntime140_1.dll']:
    path = source / name
    if path.is_file():
        shutil.copy2(path, dest / name)
(dest / 'DLLs').mkdir()
for path in (source / 'DLLs').iterdir():
    if path.suffix.lower() in ('.dll', '.pyd') and not path.stem.startswith(('_test', '_ctypes_test')):
        shutil.copy2(path, dest / 'DLLs' / path.name)
excluded = {'site-packages', '__pycache__', 'test', 'tests', 'idlelib', 'tkinter', 'turtledemo', 'ensurepip', 'venv'}
with zipfile.ZipFile(dest / ('python' + version + '.zip'), 'w', zipfile.ZIP_DEFLATED) as archive:
    for path in (source / 'Lib').rglob('*.py'):
        relative = path.relative_to(source / 'Lib')
        if not any(part in excluded for part in relative.parts):
            archive.write(path, relative.as_posix())
# Some distributions make ssl.py load an adjacent public PEM using a filesystem
# path. Preserve the module and that resource unchanged outside the stdlib zip.
# A successful `import ssl` alone does not exercise SSLContext construction.
(dest / 'Lib').mkdir()
shutil.copy2(source / 'Lib' / 'ssl.py', dest / 'Lib' / 'ssl.py')
for path in (source / 'Lib').glob('*.pem'):
    shutil.copy2(path, dest / 'Lib' / path.name)
# Isolated path handling prevents imports from a user's global site packages or cwd.
(dest / ('python' + version + '._pth')).write_text('Lib\npython' + version + '.zip\nDLLs\n.\n..\n', encoding='ascii')
probe = subprocess.run([str(dest / 'python.exe'), '-E', '-s', '-B', '-c',
    'import ssl; c=ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT); '
    'assert c.verify_mode == ssl.CERT_REQUIRED and c.check_hostname'],
    capture_output=True, timeout=15)
if probe.returncode != 0:
    raise SystemExit('Packaged runtime could not construct a strict TLS context.')
(dest / 'runtime-manifest.json').write_text(json.dumps({
    'implementation': 'CPython', 'version': sys.version.split()[0],
    'includesSitePackages': False, 'isolatedPath': True,
    'license': 'LICENSE.txt', 'tlsContextConstructionChecked': True
}, indent=2), encoding='utf-8')
print(json.dumps({'destination': str(dest), 'files': sum(p.is_file() for p in dest.rglob('*'))}))
