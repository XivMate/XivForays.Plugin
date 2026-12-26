# Writes the shipped list of known Occult Libra weaknesses (enemy name id and element, nothing else).
# Run: python tools/weakness-known.py <weakness-table.csv>
# Rows with a contradiction, with no name id or with no weakness seen are left out.
import csv
import pathlib
import sys

OUT = pathlib.Path(__file__).resolve().parent.parent / "XivForays.Plugin/Core/Resources/weakness-known.csv"
ELEMENTS = {"fire", "ice", "lightning", "wind"}

known = {}
with open(sys.argv[1], encoding="utf-8") as table:
    for row in csv.DictReader(table):
        name_id, elements = int(row["name id"] or 0), set(row["weakness"].split("+"))
        if name_id and elements <= ELEMENTS and not row["contradiction"]:
            known.setdefault(name_id, set()).update(elements)
with open(OUT, "w", encoding="utf-8", newline="\n") as out:
    for name_id in sorted(known):
        out.write(f"{name_id},{'+'.join(sorted(known[name_id]))}\n")
print(f"{len(known)} enemy kinds written to {OUT.name}")
