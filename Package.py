"""Build the public Windows release, byte-range index and optional upgrade ZIP.

Python 3.11+. Run in a reviewed Git checkout with a fresh, non-audit staging
directory. Never use a personal library or the directory of a running app.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import xml.etree.ElementTree as ET
import zipfile

REPO = Path(__file__).resolve().parent
MODEL = 'Engine/Tri-1.8B-Translation.Q6_K.gguf'
SOURCE = 'Source/MoaPlay-source.zip'
CHECKSUMS = 'SHA256SUMS.txt'
MANIFEST = 'MoaPlay-update.json'
# The immutable ZIP is verified locally and linked from release notes. A v1
# client resolves a model entry strictly against the SAME release, so never
# emit such an entry for a cross-release pack. Installed files stay in place.
PUBLISHED_PACK = 'MoaPlay-1.13.0-translation.zip'
PUBLISHED_SHA = 'ff61e38e63aa07acc7b0377334f4d9541f5bbbabb0bfdbe27bf052786db282a7'
SAMPLES = {'Sample/바다로 가는 기차.mp4', 'Sample/바다로 가는 기차.nfo'}
FIXED = {MODEL, SOURCE, CHECKSUMS, 'MoaPlay.exe', '사용법.html', 'Engine/ffmpeg.exe',
         'Engine/ffprobe.exe', 'Engine/ggml-large-v3-turbo-q5_0.bin',
         'Engine/libmpv-2.dll', 'Engine/silero.bin'}
PATHS = re.compile(r'Guide/[a-zA-Z0-9_-]+\.(?:png|ico)|Licenses/[a-zA-Z0-9][a-zA-Z0-9_.-]*\.(?:txt|md)|'
                   r'runtimes/(?:vulkan/)?win-x64/(?:native/(?:avx|avx2|avx512|noavx|vulkan)/)?'
                   r'(?:ggml(?:-[a-z0-9-]+)?|llama|mtmd|whisper)\.dll')


def require(condition, message):
    if not condition:
        raise ValueError(message)


def hash_file(path):
    with path.open('rb') as src:
        return hashlib.file_digest(src, 'sha256').hexdigest()


def safe_name(name):
    return (len(name) <= 160 and '..' not in name and
            not re.search(r'/(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\.', name, re.I) and
            (name in FIXED or name in SAMPLES or PATHS.fullmatch(name)))


def inventory(folder):
    files = {}
    for path in folder.rglob('*'):
        require(not path.is_symlink() and not getattr(path.lstat(), 'st_file_attributes', 0) & 1024, path)
        if path.is_file():
            name = path.relative_to(folder).as_posix()
            require(safe_name(name) and path.stat().st_size > 0, 'Unexpected file or empty entry ' + name)
            files[name] = path
    require(len(set(p.lower() for p in files)) == len(files), 'Duplicate filename')
    return dict(sorted(files.items()))


def build_source(target):
    def git(*args):
        return subprocess.check_output(['git', '-C', str(REPO), *args])
    require(not git('diff', '--name-only'), 'Review and stage all changes before packaging')
    require(not git('ls-files', '--others', '--exclude-standard'), 'Untracked files in the checkout')
    names = [n.decode('utf8') for n in git('ls-files', '-z').split(b'\0') if n]
    require('Package.py' in names and 'src/UpdateFeed.cs' in names, 'Missing source files')
    target.parent.mkdir(exist_ok=True)
    with zipfile.ZipFile(target, 'x') as archive:
        for name in sorted(names):
            src = REPO / name
            require(src.is_file() and not src.is_symlink() and
                    not name.lower().endswith(('.log', '.db', '.sqlite', '.dll', '.exe', '.mp4', '.mkv', '.srt',
                                               '.vtt', '.zip', '.pdb', '.user', '.key', '.pfx', '.pem',
                                               '.gguf', '.gguf.part', '.safetensors', '.bin')),
                    'Do not package private or build files: ' + name)
            data = src.read_bytes()
            require(not re.search(rb'(?:ghp_|github_pat_|gho_|ghs_)[a-zA-Z0-9_]{28,}', data), 'Review ' + name)
            info = zipfile.ZipInfo('MoaPlay-source/' + name, (2020, 1, 1, 0, 0, 0))
            archive.writestr(info, data, compress_type=zipfile.ZIP_DEFLATED, compresslevel=6)
    print('Source', git('write-tree').decode().strip(), len(names), 'files', flush=True)


def write_zip(archive, folder, names, prefix, reuse=False):
    if reuse and archive.exists():
        return
    with zipfile.ZipFile(archive, 'x', allowZip64=True) as out:
        for name in names:
            stored = name == 'MoaPlay.exe' or Path(name).suffix in ('.bin', '.gguf', '.zip', '.png', '.mp4')
            out.write(folder / name, prefix + name, zipfile.ZIP_STORED if stored else zipfile.ZIP_DEFLATED,
                      compresslevel=None if stored else 2)


def inspect_zip(path, names, prefix, hashes, kind):
    """Read the actual local headers. Filenames are variable length UTF-8 bytes."""
    entries = []
    with zipfile.ZipFile(path) as archive, path.open('rb') as raw:
        require(archive.namelist() == [prefix + p for p in names], 'Unexpected contents: ' + path.name)
        for name, item in zip(names, archive.infolist(), strict=True):
            require(item.compress_type in (0, 8) and not item.flag_bits & 1, name)
            raw.seek(item.header_offset)
            header = raw.read(30)
            require(header[:4] == b'PK\x03\x04', name)
            name_len, extra_len = struct.unpack_from('<HH', header, 26)
            offset = item.header_offset + 30 + name_len + extra_len
            require(offset + item.compress_size <= path.stat().st_size, name)
            with archive.open(item) as member:
                require(hashlib.file_digest(member, 'sha256').hexdigest() == hashes[name], 'Hash mismatch: ' + name)
            if name not in SAMPLES:
                entries.append(dict(path=name, archive=kind, offset=offset, compressedSize=item.compress_size,
                                    method=item.compress_type, size=item.file_size, sha256=hashes[name]))
    print('Verified', path.name, path.stat().st_size, flush=True)
    return entries


def write_sums(path, values):
    with path.open('x', encoding='utf8', newline='\n') as stream:
        stream.writelines(f'{value}  {name}\n' for name, value in sorted(values.items()))


def package(args):
    folder, out = args.folder.resolve(strict=True), args.output.resolve()
    version = ET.parse(REPO / 'src/MoaPlay.csproj').findtext('.//Version')
    require(re.fullmatch(r'(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)', version), 'Expected X.Y.Z')
    base = 'MoaPlay-' + version
    prefix = base + '/'
    require(not out.is_relative_to(folder) and not folder.is_relative_to(out), 'Use separate folders')
    out.mkdir(exist_ok=True, parents=True)
    app, model = out / (base + '-win-x64-app.zip'), out / (base + '-translation.zip')
    require(all(p == model and args.reuse_model and not p.is_symlink() for p in out.iterdir()), 'Use a fresh output folder')
    expected = inventory(folder)
    require(SOURCE not in expected and CHECKSUMS not in expected, 'Use a new staging directory')
    require(FIXED - {SOURCE, CHECKSUMS} <= expected.keys() and SAMPLES <= expected.keys() and
            'runtimes/win-x64/whisper.dll' in expected and 'Licenses/NOTICE.txt' in expected, 'Incomplete build')
    if os.name == 'nt':
        env = dict(os.environ, MOAPLAY_CHECK_EXE=str(folder / 'MoaPlay.exe'))
        actual = subprocess.check_output(['powershell.exe', '-NoProfile', '-NonInteractive', '-Command',
            '(Get-Item -LiteralPath $env:MOAPLAY_CHECK_EXE).VersionInfo.FileVersion'], env=env).decode().strip()
        require(actual == version + '.0', 'Wrong application version: ' + actual)
    build_source(folder / SOURCE)
    hashes = {name: hash_file(path) for name, path in inventory(folder).items()}
    write_sums(folder / CHECKSUMS, hashes)
    hashes[CHECKSUMS] = hash_file(folder / CHECKSUMS)
    names = sorted(hashes)
    regular = [name for name in names if name != MODEL]
    if args.published_model:
        shared = args.published_model.resolve(strict=True)
        require(not args.reuse_model and shared.name == PUBLISHED_PACK and hash_file(shared) == PUBLISHED_SHA,
                'Unexpected shared model archive')
        entry, = inspect_zip(shared, [MODEL], 'MoaPlay-1.13.0/', hashes, 'translation')
        require(entry['method'] == 0 and entry['offset'] == 82 and entry['size'] == 1489888640,
                'Published translation member differs from UpdateFeed')
        print('Reusing https://github.com/jameskim-glitch/MoaPlay/releases/download/v1.13.0/' + PUBLISHED_PACK)
    else:
        write_zip(model, folder, [MODEL], prefix, args.reuse_model)
    write_zip(app, folder, regular, prefix)
    files = inspect_zip(app, regular, prefix, hashes, 'app')
    artifacts = [app]
    if not args.published_model:
        files += inspect_zip(model, [MODEL], prefix, hashes, 'translation')
        artifacts.append(model)
    require(all(p.stat().st_size < 2**31 for p in artifacts), 'Split the archives before publishing')
    require(len(files) <= 1024 and sum(f['size'] for f in files) <= 8 * 1024**3, 'Manifest too large')
    index = dict(schema=1, product='MoaPlay', platform='win-x64', version=version, files=files)
    data = json.dumps(index, separators=(',', ':'), ensure_ascii=False).encode('utf8') + b'\n'
    require(len(data) <= 512 * 1024, 'Manifest too large')
    (out / MANIFEST).write_bytes(data)
    artifacts.append(out / MANIFEST)
    if args.upgrade_from_160:
        require(version == '1.7.0', 'This one-time upgrade is for 1.7.0 only')
        old = args.upgrade_from_160.resolve(strict=True)
        prior = inventory(old)
        require(CHECKSUMS in prior and SOURCE in prior and (old/'Licenses/NOTICE.txt').read_text('utf-8-sig').startswith('MoaPlay 1.6.0 '),
                'Expected the complete 1.6.0 release')
        changes = [name for name in names if name not in prior or hash_file(prior[name]) != hashes[name]]
        require(set(changes) <= {SOURCE, CHECKSUMS, 'MoaPlay.exe', '사용법.html', 'Licenses/NOTICE.txt', 'Guide/app-update.png'}
                and 'MoaPlay.exe' in changes, 'Unexpected 1.6.0 changes')
        patch = out / 'MoaPlay-1.6.0-to-1.7.0-win-x64.zip'
        write_zip(patch, folder, changes, '')
        inspect_zip(patch, changes, '', hashes, 'app')
        artifacts.append(patch)
        print('Upgrade files', changes, flush=True)
    write_sums(out / CHECKSUMS, {p.name: hash_file(p) for p in artifacts})
    if args.combined:
        combined = args.combined.resolve()
        require(not combined.is_relative_to(folder) and not combined.is_relative_to(out), 'Separate combined path required')
        write_zip(combined, folder, names, prefix)
        inspect_zip(combined, names, prefix, hashes, 'combined')
    print('Prepared', len(files), 'indexed files. Publish all files in', out, flush=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder', type=Path, help='Fresh release build + Guide, Licenses, HTML, Sample and Engine')
    parser.add_argument('output', type=Path, help='Empty public release-assets folder')
    parser.add_argument('--upgrade-from-160', type=Path, help='Full pristine 1.6.0 folder for the one-time starter ZIP')
    parser.add_argument('--combined', type=Path, help='Optional combined ZIP outside the assets folder')
    parser.add_argument('--reuse-model', action='store_true', help='Reuse the verified translation archive in output')
    parser.add_argument('--published-model', type=Path, help='Check and reuse the unchanged v1.13.0 ZIP without republishing it')
    package(parser.parse_args())
