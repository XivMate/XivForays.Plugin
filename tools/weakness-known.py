# Writes the shipped list of known Occult Libra weaknesses (enemy base id, element and name id, nothing else).
# A name has one base id for each knowledge level, so a row never speaks for another level.
# Run: python tools/weakness-known.py <weakness-by-level.csv>
# Columns "id", "nameId" and "element" ("fire:3" or "fire+wind:1", several split by ";").
import csv
import pathlib
import sys

OUT = pathlib.Path(__file__).resolve().parent.parent / "XivForays.Plugin/Core/Resources/weakness-known.csv"
ELEMENTS = {"fire", "ice", "lightning", "wind"}

known = {}
names = {}
with open(sys.argv[1], encoding="utf-8-sig") as table:
    for row in csv.DictReader(table):
        enemy = int(row["id"] or 0)
        elements = {e for part in row["element"].split(";") for e in part.split(":")[0].split("+")}
        if enemy and elements <= ELEMENTS:
            known.setdefault(enemy, set()).update(elements)
            names[enemy] = int(row["nameId"])
with open(OUT, "w", encoding="utf-8", newline="\n") as out:
    for enemy in sorted(known):
        out.write(f"{enemy},{'+'.join(sorted(known[enemy]))},{names[enemy]}\n")
print(f"{len(known)} enemies written to {OUT.name}")
