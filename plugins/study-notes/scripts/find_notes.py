"""Read note identities and find candidates before reading or updating a note."""

import argparse
import json
import os
import re
import sys
import unicodedata
from pathlib import Path


ROOT = Path(os.environ.get("DRAGON_NOTES_ROOT", "").strip() or Path.home() / "DragonNotes").absolute()
FOLDERS = {"study": "学习笔记", "work": "Codex工作笔记"}
NUMERALS = dict(zip("零一二三四五六七八九", range(10))) | {"〇": 0, "两": 2}
UNITS = {"十": 10, "百": 100, "千": 1000}
NUMBER = r"[0-9]+|[零〇一二两三四五六七八九十百千]+"
CHAPTER = re.compile(rf"第\s*({NUMBER})\s*(章|课|节)")
EDITION = re.compile(rf"第\s*({NUMBER})\s*版|\b([0-9]+)(?:st|nd|rd|th)\s+ed(?:ition)?\b", re.I)
VARIANTS = {"全球版": ("全球版", "globaledition"), "美版": ("美版", "美国版", "usedition")}
FIELDS = re.compile(r"^(课程|科目|项目|教材|参考教材|版次|课次|章节|主题|任务)\s*[：:]\s*(.+)$")


def normalize(value):
    text = unicodedata.normalize("NFKC", value).casefold()
    return "".join(character for character in text if character.isalnum())


def contains(value, term):
    needle = normalize(term)
    return bool(needle) and needle in normalize(value)


def number(value):
    if value.isdecimal():
        return int(value)
    if all(character in NUMERALS for character in value):
        return int("".join(str(NUMERALS[character]) for character in value))
    total = current = 0
    for character in value:
        if character in UNITS:
            total += (current or 1) * UNITS[character]
            current = 0
        else:
            current = NUMERALS[character]
    return total + current


def chapter(value):
    match = CHAPTER.search(unicodedata.normalize("NFKC", value))
    return (number(match[1]), match[2]) if match else (None, "")


def edition(value):
    text = unicodedata.normalize("NFKC", value)
    match = EDITION.search(text)
    ordinal = number(match[1] or match[2]) if match else None
    variant = next((label for label, terms in VARIANTS.items() if any(contains(text, term) for term in terms)), "")
    return ordinal, variant


def read_identity(path, root, kind):
    with path.open(encoding="utf-8-sig") as handle:
        return note_identity(path, root, kind, handle)


def note_identity(path, root, kind, lines):
    fields = {}
    title = path.stem
    for line in lines:
        line = line.strip()
        if line.startswith(("## ", "```", "~~~")):
            break
        if line.startswith("# "):
            title = line[2:].strip()
        field = FIELDS.fullmatch(line)
        if field:
            fields[field[1]] = field[2].strip()

    relative = path.relative_to(root)
    folder = relative.parts[0] if len(relative.parts) > 1 else ""
    if kind == "work":
        return {"path": str(path), "group": fields.get("项目", folder), "folder": folder,
                "title": title, "task": fields.get("任务", fields.get("主题", ""))}

    order, unit = None, ""
    for marker in (fields.get("章节", ""), fields.get("课次", ""), title, path.stem):
        order, unit = chapter(marker)
        if order is not None:
            break
    book = fields.get("教材") or fields.get("参考教材", "")
    ordinal, variant = edition(" ".join((fields.get("版次", ""), book)))
    return {"path": str(path), "group": fields.get("课程") or fields.get("科目") or folder,
            "folder": folder, "title": title, "chapter": order, "unit": unit, "book": book,
            "edition": ordinal, "edition_variant": variant, "topic": fields.get("主题", "")}


def evaluate(note, args):
    groups = (note["group"], note["folder"])
    if args.group and not any(contains(group, args.group) for group in groups):
        return None

    missing = []
    if args.group and normalize(args.group) not in {normalize(group) for group in groups}:
        missing.append("科目或项目全名")

    filename = Path(note["path"]).stem
    names = (note["title"], filename, note.get("topic", ""), note.get("task", ""))
    if args.topic and not any(contains(name, args.topic) for name in names):
        return None
    if args.kind == "work":
        task_names = (note["task"], note["title"], re.sub(r"^\d{4}-\d{2}-\d{2}\s*[-—_ ]*", "", filename))
        if args.topic and normalize(args.topic) not in {normalize(name) for name in task_names}:
            missing.append("任务全名")
        return ("needs_review" if missing else "matches"), missing

    if args.chapter is not None:
        if note["chapter"] is None:
            missing.append("章或课次")
        elif note["chapter"] != args.chapter or (args.unit and args.unit != note["unit"]):
            return None

    differences = []
    if args.book:
        if not note["book"]:
            missing.append("教材")
        elif not contains(note["book"], args.book):
            differences.append("教材")
    if args.edition is not None:
        if note["edition"] is None:
            missing.append("版次")
        elif note["edition"] != args.edition:
            differences.append("版次")
    if args.variant:
        if not note["edition_variant"]:
            missing.append("版本类型")
        elif note["edition_variant"] != args.variant:
            differences.append("版本类型")
    if differences:
        return "conflicts", differences
    if missing:
        return "needs_review", missing
    return "matches", []


def lookup(root, args):
    result = {"matches": [], "needs_review": [], "conflicts": [], "unreadable": []}
    for path in sorted(root.rglob("*.md")):
        if not path.is_file():
            continue
        try:
            if not path.resolve().is_relative_to(root):
                continue
            note = read_identity(path, root, args.kind)
        except (OSError, UnicodeError):
            result["unreadable"].append(str(path))
            continue
        match = evaluate(note, args)
        if match is not None:
            bucket, reasons = match
            if reasons:
                note["fields_to_check"] = reasons
            result[bucket].append(note)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("kind", choices=FOLDERS)
    parser.add_argument("--root", type=Path, help="Override the note library for this lookup.")
    parser.add_argument("--group", help="Course or project name.")
    parser.add_argument("--topic", help="Topic or task title.")
    parser.add_argument("--chapter", type=int)
    parser.add_argument("--unit", choices=("章", "课", "节"))
    parser.add_argument("--book", help="A distinctive part of the title or an author name.")
    parser.add_argument("--edition", type=int)
    parser.add_argument("--variant", choices=VARIANTS)
    args = parser.parse_args()
    root = (args.root or ROOT / FOLDERS[args.kind]).resolve()
    if not root.is_dir():
        parser.error(f"Note library is unavailable: {root}")

    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    print(json.dumps(lookup(root, args), ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
