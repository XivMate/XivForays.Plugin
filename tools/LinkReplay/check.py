"""Play recorded cases through the plugin's own link code, without the game.

  python -B check.py CASES --new LinkReplay.dll [--old LinkReplay.dll] [--batches 4] [--max-wrong 0]

CASES holds numbered folders with input.gz (one case per line, numbers only) and truth.gz (which death made which award).
The program never sees truth.gz. Counts every award once: right, wrong, or open. With --old, also counts the awards on which
two builds differ. Exit code 1 when an answer is missing, or when more than --max-wrong links in 1,000
are wrong over all the settings played.
"""
import argparse
import gzip
import json
import subprocess
import sys
from collections import Counter
from pathlib import Path


class Build:
    def __init__(self, dll):
        self.process = subprocess.Popen(["dotnet", str(dll)], stdin=subprocess.PIPE, stdout=subprocess.PIPE)

    def play(self, wire):
        self.process.stdin.write(wire)
        self.process.stdin.flush()
        line = self.process.stdout.readline()
        if not line:
            raise SystemExit("The replay program stopped")
        return json.loads(line)

    def field(self, wire):
        """Award number to the death it was linked to, None when no kill is named."""
        rows = [r for r in self.play(wire) if r["kind"] == 9]
        answers = {r["captureSeq"]: r.get("pktOwnerSeq") if r.get("lootSource") == 1 else None for r in rows}
        assert len(answers) == len(rows), "One award was recorded twice"
        return answers

    def eureka(self, wire):
        """The same for experience, chain and item awards: the key is (award, 0 to 2)."""
        return {(r["q"], r["i"]): r.get("death") for r in self.play(b'{"eureka":true,' + wire[1:])}


def score(truth, answers, eureka):
    owner = {seq: n for n, kill in enumerate(truth["kills"]) for seq in kill["seq"]}
    counts, wrong = Counter(), set()
    for award, kill in truth["awards"]:
        for key in [(award, i) for i in range(3)] if eureka else [award]:
            counts["awards"] += 1
            if key not in answers:
                counts["missing"] += 1
            elif answers[key] is None:
                counts["open"] += 1
            elif owner[answers[key]] == kill:
                counts["right"] += 1
            else:
                counts["wrong"] += 1
                wrong.add(key)
    return counts, wrong


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("cases", type=Path)
    ap.add_argument("--new", required=True)
    ap.add_argument("--old")
    ap.add_argument("--batches", type=int, default=4)
    ap.add_argument("--only", default="", help="settings that start with this")
    ap.add_argument("--max-wrong", type=float)
    ap.add_argument("--eureka", action="store_true")
    args = ap.parse_args()
    builds = {"new": Build(args.new)} | ({"old": Build(args.old)} if args.old else {})
    total, differ = {name: {} for name in builds}, Counter()
    folders = sorted((p for p in args.cases.iterdir() if p.name.isdigit() and (p / "input.gz").exists()), key=lambda p: int(p.name))
    for folder in folders[:args.batches]:
        with gzip.open(folder / "input.gz") as inputs, gzip.open(folder / "truth.gz") as labels:
            for wire, label in zip(inputs, labels, strict=True):
                case, _, _, truth = json.loads(label)
                setting = case.rsplit(".", 2)[0]
                if not setting.startswith(args.only):
                    continue
                seen = {}
                for name, build in builds.items():
                    seen[name] = build.eureka(wire) if args.eureka else build.field(wire)
                    counts, _ = score(truth, seen[name], args.eureka)
                    total[name].setdefault(setting, Counter()).update(counts)
                if "old" in seen:
                    differ[setting] += sum(seen["old"].get(q) != d for q, d in seen["new"].items())
    if not any(total["new"].values()):
        raise SystemExit("No case matched")
    print(f"{'setting':28}{'build':>6}{'awards':>9}{'right':>9}{'wrong':>7}{'open':>8}{'missing':>9}{'wrong/1000':>12}{'differ':>8}")
    for setting in total["new"]:
        for name in builds:
            c = total[name][setting]
            rate = 1000 * c["wrong"] / max(1, c["right"] + c["wrong"])
            print(f"{setting:28}{name:>6}{c['awards']:>9}{c['right']:>9}{c['wrong']:>7}{c['open']:>8}{c['missing']:>9}{rate:>12.1f}"
                  + (f"{differ[setting]:>8}" if name == "new" and args.old else ""))
    c = sum(total["new"].values(), Counter())
    rate = 1000 * c["wrong"] / max(1, c["right"] + c["wrong"])
    failed = c["missing"] > 0 or args.max_wrong is not None and rate > args.max_wrong
    print(f"new: {c['awards']} awards, {c['wrong']} wrong, {rate:.2f} in 1,000 links, {c['missing']} missing: "
          + ("FAILED" if failed else "ok"))
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
