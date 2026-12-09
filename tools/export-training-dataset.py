#!/usr/bin/env python3
"""
Export Athlon training-data JSONL into a TRL-ready package.

Usage:
  python tools/export-training-dataset.py \\
    --dir ~/.athlon-agent/training-data \\
    --out ~/.athlon-agent/training-data/exports/run1
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import sys
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Iterable


API_KEY_RE = re.compile(
    r"(?i)(api[_-]?key|token|bearer|authorization)\s*[:=]\s*['\"]?[A-Za-z0-9_\-.]{8,}"
)
HOME_RE = re.compile(r"(?i)(/Users/[^/\s]+|/home/[^/\s]+|C:\\Users\\[^\\\s]+)")


def redact_text(value: str) -> str:
    text = API_KEY_RE.sub(r"\1=***", value)
    return HOME_RE.sub("<home>", text)


def redact_obj(obj: Any) -> Any:
    if isinstance(obj, str):
        return redact_text(obj)
    if isinstance(obj, list):
        return [redact_obj(x) for x in obj]
    if isinstance(obj, dict):
        return {k: redact_obj(v) for k, v in obj.items()}
    return obj


def iter_jsonl(path: Path) -> Iterable[dict]:
    with path.open("r", encoding="utf-8-sig") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                yield json.loads(line)
            except json.JSONDecodeError:
                continue


def sample_key(sample: dict) -> str:
    meta = sample.get("metadata") if isinstance(sample.get("metadata"), dict) else {}
    session = meta.get("sessionId") or sample.get("sessionId") or ""
    payload = json.dumps(sample, sort_keys=True, ensure_ascii=False)
    digest = hashlib.sha256(payload.encode("utf-8")).hexdigest()[:16]
    return f"{session}:{digest}"


def write_jsonl(path: Path, rows: list[dict]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8") as f:
        for row in rows:
            f.write(json.dumps(row, ensure_ascii=False) + "\n")


def load_by_prefix(data_dir: Path, prefix: str) -> list[dict]:
    rows: list[dict] = []
    for path in sorted(data_dir.glob(f"{prefix}-*.jsonl")):
        rows.extend(iter_jsonl(path))
    return rows


def dedup(rows: list[dict]) -> list[dict]:
    seen: set[str] = set()
    out: list[dict] = []
    for row in rows:
        key = sample_key(row)
        if key in seen:
            continue
        seen.add(key)
        out.append(redact_obj(row))
    return out


def holdout_split(rows: list[dict], ratio: float = 0.05) -> tuple[list[dict], list[dict]]:
    train: list[dict] = []
    hold: list[dict] = []
    for row in rows:
        digest = hashlib.sha256(sample_key(row).encode("utf-8")).hexdigest()
        bucket = int(digest[:8], 16) / 0xFFFFFFFF
        (hold if bucket < ratio else train).append(row)
    return train, hold


def merge_feedback_dpo(feedback: list[dict], dpo: list[dict]) -> list[dict]:
    """Pair thumbs-down with thumbs-up in the same session into human-feedback-dpo rows."""
    by_session: dict[str, list[dict]] = {}
    for row in feedback:
        sid = row.get("sessionId") or ""
        by_session.setdefault(sid, []).append(row)

    extra: list[dict] = []
    for sid, rows in by_session.items():
        ups = [r for r in rows if r.get("rating") == "up"]
        downs = [r for r in rows if r.get("rating") == "down"]
        if not ups or not downs:
            continue
        for down in downs:
            up = ups[0]
            extra.append(
                {
                    "prompt": [
                        {
                            "role": "user",
                            "content": f"[feedback] session={sid} preferred message {up.get('messageId')}",
                        }
                    ],
                    "chosen": [
                        {
                            "role": "assistant",
                            "content": f"[thumbs-up] messageId={up.get('messageId')}",
                        }
                    ],
                    "rejected": [
                        {
                            "role": "assistant",
                            "content": f"[thumbs-down] messageId={down.get('messageId')} reason={down.get('reason') or ''}",
                        }
                    ],
                    "metadata": {
                        "schemaVersion": "1",
                        "source": "human-feedback-dpo",
                        "sessionId": sid,
                        "extractedAt": datetime.now(timezone.utc).isoformat(),
                    },
                }
            )
    return dpo + extra


def source_counts(rows: list[dict]) -> dict[str, int]:
    counter: Counter[str] = Counter()
    for row in rows:
        meta = row.get("metadata") if isinstance(row.get("metadata"), dict) else {}
        source = meta.get("source") or row.get("rating") and "feedback" or "unknown"
        counter[str(source)] += 1
    return dict(counter)


def main() -> int:
    parser = argparse.ArgumentParser(description="Export Athlon training dataset")
    parser.add_argument(
        "--dir",
        default=os.path.expanduser("~/.athlon-agent/training-data"),
        help="Source training-data directory",
    )
    parser.add_argument(
        "--out",
        default=None,
        help="Output export directory (default: <dir>/exports/<runId>)",
    )
    parser.add_argument(
        "--eval-results",
        default=None,
        help="Optional agent-eval results.json to merge into reward labels",
    )
    args = parser.parse_args()

    data_dir = Path(args.dir).expanduser()
    if not data_dir.exists():
        print(f"[ERROR] Directory not found: {data_dir}")
        return 1

    run_id = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    out_dir = Path(args.out).expanduser() if args.out else data_dir / "exports" / run_id
    out_dir.mkdir(parents=True, exist_ok=True)

    sft = dedup(load_by_prefix(data_dir, "sft-traces"))
    dpo = dedup(load_by_prefix(data_dir, "dpo-preference"))
    reward = dedup(load_by_prefix(data_dir, "reward-trajectories"))
    feedback = dedup(load_by_prefix(data_dir, "feedback"))

    dpo = merge_feedback_dpo(feedback, dpo)

    if args.eval_results:
        eval_path = Path(args.eval_results).expanduser()
        if eval_path.exists():
            try:
                eval_data = json.loads(eval_path.read_text(encoding="utf-8"))
                traces = eval_data if isinstance(eval_data, list) else eval_data.get("results") or []
                for item in traces:
                    if not isinstance(item, dict):
                        continue
                    reward.append(
                        {
                            "messages": item.get("messages") or [],
                            "rewards": {
                                "eval_passed": 1.0 if item.get("passed") else 0.0,
                                "eval_score": float(item.get("score") or 0.0),
                            },
                            "metadata": {
                                "schemaVersion": "1",
                                "source": "agent-eval",
                                "sessionId": item.get("sessionId"),
                                "outcome": "eval",
                                "extractedAt": datetime.now(timezone.utc).isoformat(),
                            },
                        }
                    )
            except (OSError, json.JSONDecodeError) as exc:
                print(f"[WARN] Failed to merge eval results: {exc}")

    sft_train, sft_hold = holdout_split(sft)

    write_jsonl(out_dir / "sft" / "train.jsonl", sft_train)
    write_jsonl(out_dir / "holdout" / "sft.jsonl", sft_hold)
    write_jsonl(out_dir / "dpo" / "train.jsonl", dpo)
    write_jsonl(out_dir / "reward" / "train.jsonl", reward)
    write_jsonl(out_dir / "feedback" / "feedback.jsonl", feedback)

    manifest = {
        "schemaVersion": "1",
        "runId": out_dir.name,
        "createdAt": datetime.now(timezone.utc).isoformat(),
        "sourceDir": str(data_dir),
        "counts": {
            "sftTrain": len(sft_train),
            "sftHoldout": len(sft_hold),
            "dpo": len(dpo),
            "reward": len(reward),
            "feedback": len(feedback),
        },
        "sources": {
            "sft": source_counts(sft),
            "dpo": source_counts(dpo),
            "reward": source_counts(reward),
            "feedback": source_counts(feedback),
        },
    }
    (out_dir / "manifest.json").write_text(
        json.dumps(manifest, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )

    print(f"[OK] Exported to {out_dir}")
    print(json.dumps(manifest["counts"], indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
