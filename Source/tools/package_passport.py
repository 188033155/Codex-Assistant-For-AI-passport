"""Assemble a verified full deployment ZIP from a built Windows app and firmware archive."""
import argparse
import os
from pathlib import Path
import sys
import tempfile
from zipfile import ZIP_DEFLATED, ZipFile

sys.dont_write_bytecode = True
from archive_firmware import verify_archive


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('archive', type=Path)
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    dest = args.output or root / 'build/CodexPassport-Deployment.zip'
    verify_archive(args.archive)
    names = ('CodexPassport.exe', 'Install.ps1', 'Connect-Codex.ps1', 'Set-SpeechProvider.ps1',
             'Pair-Web.ps1', 'Pair.ps1', 'Uninstall.ps1')
    files = {name: root / 'build/windows' / name for name in names}
    files.update({'Flash-NewPassport.ps1': root / 'windows/Flash-NewPassport.ps1',
                  'Setup-NewPC.ps1': root / 'windows/Setup-NewPC.ps1',
                  '新电脑部署提示词.txt': root / 'windows/新电脑部署提示词.txt',
                  'README.md': root / 'README.md', 'LICENSE': root / 'LICENSE',
                  'licenses/font-OFL.txt': root / 'main/fonts/OFL.txt'})
    for name in ('FoloToy-AI-Passport-full.bin', 'manifest.json'):
        files['firmware/' + name] = args.archive / name
    dest.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=dest.parent, delete=False) as tmp:
        temp = Path(tmp.name)
    try:
        with ZipFile(temp, 'w', ZIP_DEFLATED) as bundle:
            for name, source in files.items():
                bundle.write(source, name)
        with ZipFile(temp) as bundle:
            for name, source in files.items():
                if bundle.read(name) != source.read_bytes():
                    raise ValueError(f'Archive mismatch: {name}')
        os.replace(temp, dest)
    finally:
        temp.unlink(missing_ok=True)
    print(dest.resolve())


if __name__ == '__main__':
    main()
