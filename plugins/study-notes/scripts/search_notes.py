"""Search local notes by keywords in titles and Markdown content."""

import argparse
import json
import re
import sys
import unicodedata
from pathlib import Path

sys.dont_write_bytecode = True
from find_notes import FOLDERS, ROOT, contains, note_identity


HEADING = re.compile(r"^#{1,6}\s+(.+)$")
FENCE = re.compile(r"^ {0,3}(`{3,}|~{3,})(.*)$")


def text_key(text):
    return " ".join(unicodedata.normalize("NFKC", text).casefold().split())


def excerpt(line, words):
    line = " ".join(line.split())
    lowered = line.casefold()
    index = min((lowered.index(word) for word in words if word in lowered), default=0)
    start = max(0, index - 35)
    end = min(len(line), start + 140)
    return ("…" if start else "") + line[start:end] + ("…" if end < len(line) else "")


def candidate(path, root, kind, words, group):
    body = path.read_text(encoding="utf-8-sig")
    lines = body.splitlines()
    identity = note_identity(path, root, kind, lines)
    if group and not any(contains(identity[key], group) for key in ("group", "folder")):
        return None

    context = text_key(" ".join((identity["title"], identity["group"], path.stem)))
    searchable = context + " " + text_key(body)
    if not all(word in searchable for word in words):
        return None

    section = identity["title"]
    best = {"line": 1, "section": section, "excerpt": excerpt(identity["title"], words)}
    relevance = 0
    fence = ""
    for index, line in enumerate(lines, 1):
        delimiter = FENCE.match(line)
        if delimiter:
            marker, following = delimiter.groups()
            if not fence:
                fence = marker
            elif marker.startswith(fence) and not following.strip():
                fence = ""
        elif not fence:
            heading = HEADING.match(line.strip())
            if heading:
                section = heading[1]
        matches = sum(word in text_key(line) for word in words)
        if matches > relevance:
            relevance = matches
            best = {"line": index, "section": section, "excerpt": excerpt(line, words)}

    rank = 4 * sum(word in context for word in words) + relevance
    return rank, {"kind": kind, **identity, **best}


def search(libraries, words, group):
    found = []
    unreadable = []
    unavailable = []
    for kind, directory in libraries.items():
        root = directory.resolve()
        if not root.is_dir():
            unavailable.append(str(root))
            continue
        for path in root.rglob("*.md"):
            try:
                if path.is_file() and path.resolve().is_relative_to(root):
                    match = candidate(path, root, kind, words, group)
                    if match is not None:
                        found.append(match)
            except (OSError, UnicodeError):
                unreadable.append(str(path))
    found.sort(key=lambda pair: (-pair[0], pair[1]["path"].casefold()))
    return [note for _, note in found], unreadable, unavailable


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("query", help="One or more space-separated keywords.")
    parser.add_argument("--kind", choices=("all", *FOLDERS), default="all")
    parser.add_argument("--group", help="Optional course or project name.")
    parser.add_argument("--root", type=Path, help="Custom library, or the parent of both libraries for --kind all.")
    parser.add_argument("--limit", type=int, default=5)
    args = parser.parse_args()
    words = tuple(dict.fromkeys(text_key(args.query).split()))
    if not words or args.limit < 1:
        parser.error("Provide a search term and a positive result limit.")

    if args.kind == "all":
        libraries = {kind: (args.root or ROOT) / name for kind, name in FOLDERS.items()}
    else:
        libraries = {args.kind: args.root or ROOT / FOLDERS[args.kind]}
    notes, unreadable, unavailable = search(libraries, words, args.group)
    sys.stdout.reconfigure(encoding="utf-8")
    print(json.dumps({"total": len(notes), "matches": notes[:args.limit],
                      "unreadable": unreadable, "unavailable": unavailable}, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
