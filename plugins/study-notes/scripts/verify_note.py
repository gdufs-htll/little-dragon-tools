"""Read back one saved Markdown note and check the evidence for its receipt."""

import argparse
import hashlib
import json
import re
import sys
from pathlib import Path


def verify(path, before=None, source=None, expected_text=None):
    path = path.resolve(strict=True)
    data = path.read_bytes()
    text = data.decode("utf-8-sig")
    if not text.strip():
        raise ValueError("笔记正文为空。")

    digest = hashlib.sha256(data).hexdigest()
    heading = next((line[2:].strip() for line in text.splitlines() if line.startswith("# ")), path.stem)
    result = {"path": str(path), "title": heading, "sha256": digest}

    if before is not None:
        if not re.fullmatch(r"[a-fA-F0-9]{64}", before):
            raise ValueError("写入前的校验值必须是 64 位 SHA-256。")
        result["changed"] = digest != before.lower()

    if source is not None:
        if source.resolve(strict=True) == path:
            raise ValueError("原稿和归档文件应是两个文件。")
        if source.read_bytes() != data:
            raise ValueError("归档文件与原稿内容不同。")
        result["source_matches"] = True

    if expected_text is not None:
        if not expected_text.strip():
            raise ValueError("用于确认新增内容的文字不能为空。")
        if expected_text.replace("\r\n", "\n") not in text.replace("\r\n", "\n"):
            raise ValueError("回读时没有找到要核对的文字。")
        result["expected_text_found"] = True
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("path", type=Path, help="Saved Markdown file.")
    parser.add_argument("--before", help="Optional SHA-256 of the file before updating it.")
    parser.add_argument("--source", type=Path, help="Original file to compare after copying.")
    parser.add_argument("--expect-text", help="A literal title or new passage expected in the saved note.")
    args = parser.parse_args()
    try:
        result = verify(args.path, args.before, args.source, args.expect_text)
    except (OSError, ValueError) as error:
        parser.exit(1, f"{error}\n")

    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    print(json.dumps(result, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
