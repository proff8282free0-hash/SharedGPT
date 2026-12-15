#!/usr/bin/env python3
"""Build SharedGPT-patch.zip from approved eight-file release ZIPs (Python 3.10+)."""

import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import stat
import tempfile
import zipfile
import zlib


FORMAT = "SharedGPT-Patch-v1"
FILES = (
    "Общий чат GPT.exe", "SharedGpt.Mcp.exe", "Начать здесь.txt", "Start here.txt",
    "Подключить Codex.cmd", "Отключить Codex.cmd", "Connect Codex.cmd", "Disconnect Codex.cmd",
)
BLOCK = 128 * 1024
MAX_JSON = 128 * 1024
MAX_ZIP = 512 * 1024 * 1024
MAX_MAIN = 256 * 1024 * 1024
MAX_OTHER = 16 * 1024 * 1024


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def load_release(path: str, expected: str) -> list[bytes]:
    # Parse the very same snapshot that was hashed, without extracting anything to disk.
    if not re.fullmatch(r"[a-fA-F0-9]{64}", expected):
        raise ValueError(f"{path}: expected an approved ZIP SHA-256")
    with open(path, "rb") as file:
        size = os.fstat(file.fileno()).st_size
        if not 0 < size <= MAX_ZIP:
            raise ValueError(f"{path}: invalid ZIP size")
        raw = file.read(size + 1)
    if len(raw) != size or sha256(raw) != expected.lower():
        raise ValueError(f"{path}: ZIP SHA-256 mismatch")
    with zipfile.ZipFile(io.BytesIO(raw)) as archive:
        entries = archive.infolist()
        if len(entries) != len(FILES) or set(archive.namelist()) != set(FILES):
            raise ValueError(f"{path}: expected exactly eight release files at the root")
        for item in entries:
            limit = MAX_MAIN if item.filename == FILES[0] else MAX_OTHER
            if (item.orig_filename != item.filename or item.flag_bits & 1
                    or item.compress_type not in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED)
                    or stat.S_IFMT(item.external_attr >> 16) not in (0, stat.S_IFREG)
                    or item.external_attr & 0x410 or not 0 < item.file_size <= limit):
                raise ValueError(f"{path}: invalid release entry {item.filename}")
        contents = [archive.read(name) for name in FILES]
        if any(len(data) != archive.getinfo(name).file_size for name, data in zip(FILES, contents)):
            raise ValueError(f"{path}: truncated release entry")
        return contents


def find_block(old: bytes, block: bytes, predicted: int) -> int:
    # Runs usually continue at the previous end, even after a shift in the bundle.
    if old.startswith(block, predicted):
        return predicted
    pos = old.find(block[:64])
    if pos == -1 or old.startswith(block, pos):
        return pos
    # Repeated anchor (e.g. zero padding). Search for the full block in the remaining bytes.
    return old.find(block, pos + 1)


def main_delta(old: bytes, new: bytes) -> tuple[list[dict[str, int]], bytes]:
    parts = []
    literal = bytearray()
    predicted = 0
    for start in range(0, len(new), BLOCK):
        block = new[start:start + BLOCK]
        offset = find_block(old, block, predicted)
        if offset == -1:
            literal.extend(block)
            predicted += len(block)
        else:
            predicted = offset + len(block)
        if parts:
            prev = parts[-1]
            adjacent = prev["offset"] + prev["length"] if prev["offset"] >= 0 else -1
            if adjacent == offset:
                prev["length"] += len(block)
                continue
        parts.append({"offset": offset, "length": len(block)})
    return parts, bytes(literal)


def write_entry(archive: zipfile.ZipFile, name: str, data: bytes) -> None:
    # Fixed ZIP metadata makes the output independent of host, input timestamps and paths.
    info = zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0))
    info.create_system = 0
    info.external_attr = 0x20
    archive.writestr(info, data, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)


def write_base(archive: zipfile.ZipFile, version: str, old: list[bytes], new: list[bytes],
               seen: set[str]) -> None:
    base = sha256(old[0])
    if base in seen:
        raise ValueError(f"duplicate baseline executable {base}")
    seen.add(base)
    prefix = f"from/{base}/"
    files = []
    literals = []
    for index, name in enumerate(FILES):
        target = new[index]
        if index == 0:
            parts, data = main_delta(old[index], target)
        else:
            # Repair missing auxiliary files without relying on their previous contents.
            parts, data = [{"offset": -1, "length": len(target)}], target
        if len(parts) > 4096:
            raise ValueError(f"{name}: too many parts")
        files.append({"name": name, "size": len(target), "sha256": sha256(target),
                      "before": base if index == 0 else sha256(old[index]), "parts": parts})
        if data:
            literals.append((index, data))
    patch = {"format": FORMAT, "version": version, "files": files}
    encoded = json.dumps(patch, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    if len(encoded) > MAX_JSON:
        raise ValueError(f"{base}: patch.json is too large")
    write_entry(archive, prefix + "patch.json", encoded)
    for index, data in literals:
        write_entry(archive, f"{prefix}{index}.dat", data)


def build(version: str, target: list[str], bases: list[list[str]], directory: Path) -> Path:
    if (not re.fullmatch(r"(?:0|[1-9][0-9]{0,9})(?:\.(?:0|[1-9][0-9]{0,9})){2}", version)
            or any(int(part) > 2147483647 for part in version.split("."))):
        raise ValueError("version must be a canonical x.y.z release version")
    if not 1 <= len(bases) <= 16:
        raise ValueError("supply 1 to 16 --base ZIP SHA256 pairs")
    output = directory / "SharedGPT-patch.zip"
    if output.exists():
        raise FileExistsError(f"refusing to overwrite {output}")
    new = load_release(*target)
    directory.mkdir(parents=True, exist_ok=True)
    file = tempfile.NamedTemporaryFile(dir=directory, suffix=".part", delete=False)
    temp = Path(file.name)
    try:
        seen = set()
        with file, zipfile.ZipFile(file, "w", allowZip64=False) as archive:
            for path, digest in sorted(bases, key=lambda pair: pair[1].lower()):
                write_base(archive, version, load_release(path, digest), new, seen)
                if file.tell() > MAX_ZIP:
                    raise ValueError("patch exceeds 512 MiB")
        if temp.stat().st_size > MAX_ZIP:
            raise ValueError("patch exceeds 512 MiB")
        # Publish only a finished archive, without overwriting a concurrent build.
        if os.name == "nt":
            temp.rename(output)
        else:
            os.link(temp, output)
    finally:
        temp.unlink(missing_ok=True)
    return output


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--version", required=True, help="release version, e.g. 1.7.0")
    parser.add_argument("--target", required=True, nargs=2, metavar=("ZIP", "SHA256"))
    parser.add_argument("--base", required=True, nargs=2, action="append", metavar=("ZIP", "SHA256"),
                        help="repeat once per supported baseline (1 to 16)")
    parser.add_argument("--out-dir", required=True, type=Path)
    args = parser.parse_args()
    try:
        path = build(args.version, args.target, args.base, args.out_dir)
        digest = hashlib.sha256()
        with path.open("rb") as file:
            while chunk := file.read(1024 * 1024):
                digest.update(chunk)
        print(f"{digest.hexdigest()}  {path.name}")
    except (ValueError, OSError, zipfile.BadZipFile, zipfile.LargeZipFile, NotImplementedError, zlib.error) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
