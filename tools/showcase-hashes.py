#!/usr/bin/env python3
"""Hashes every PDF in a directory with the parts that change from run to run (dates, document ids, XMP timestamps, font subset tags) blanked, so two
showcase renders from different builds can be compared byte for byte.

    dotnet run --project src/harness/PeachPDF.TestHarness -f net10.0 -c Release -- <dir>
    python3 tools/showcase-hashes.py <dir> > before.txt      (and again for the other build)
    diff before.txt after.txt                                 (empty: the output did not change)

Used as the gate of refactors that must not change what a document renders to (see docs/testing.md).
"""
import hashlib
import pathlib
import re
import sys

VOLATILE = [
    re.compile(rb"/(?:CreationDate|ModDate|M)\s*\((?:[^)\\]|\\.)*\)"),
    re.compile(rb"/NM\s*\((?:[^)\\]|\\.)*\)"),
    re.compile(rb"/ID\s*\[\s*<[0-9A-Fa-f]*>\s*<[0-9A-Fa-f]*>\s*\]"),
    re.compile(rb"<xmp:(?:CreateDate|ModifyDate|MetadataDate)>[^<]*</xmp:(?:CreateDate|ModifyDate|MetadataDate)>"),
    re.compile(rb"xmpMM:(?:DocumentID|InstanceID)>[^<]*"),
]

# A font subset's name starts with six random capital letters (/AKSVAA+Arial).
SUBSET_TAG = re.compile(rb"(?<![A-Za-z])[A-Z]{6}\+(?=[A-Za-z])")


def normalized(data: bytes) -> bytes:
    for pattern in VOLATILE:
        data = pattern.sub(b"", data)
    return SUBSET_TAG.sub(b"AAAAAA+", data)


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__, file=sys.stderr)
        return 2

    for path in sorted(pathlib.Path(sys.argv[1]).glob("*.pdf")):
        data = path.read_bytes()

        # An encrypted file carries random salts and initialization vectors, so only its size can be compared.
        digest = f"encrypted-{len(data)}" if b"/Encrypt" in data else hashlib.sha256(normalized(data)).hexdigest()
        print(f"{digest}  {path.name}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
