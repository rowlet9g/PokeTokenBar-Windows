"""Derive default-variety evolution restrictions from release-pinned PokeAPI CSVs.

Cosmetic forms of the same Pokemon variety remain compatible (e.g. Spewpa).
Regional/alternate varieties require their own sprite and must not be attached
to the default variety just because they share a Pokemon species number.
"""
import argparse
import csv
import io
import json
import pathlib
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parents[2]
REVISION = "5787c890a4d0650e4c624bf1d17e5e7286b4500c"
DATA = ROOT / "Windows/src/PokeTokenBar.Core/Data"


def read_csv(name):
    cache = ROOT / "Windows/artifacts/form-evolution-source" / REVISION / name
    if not cache.exists():
        cache.parent.mkdir(parents=True, exist_ok=True)
        request = urllib.request.Request(
            f"https://raw.githubusercontent.com/PokeAPI/pokeapi/{REVISION}/data/v2/csv/{name}",
            headers={"User-Agent": "PokeTokenBar-evolution-rules"})
        with urllib.request.urlopen(request, timeout=60) as response:
            cache.write_bytes(response.read())
    return list(csv.DictReader(io.StringIO(cache.read_text(encoding="utf-8-sig"))))


def generate():
    catalog = json.loads((DATA / "pokemon-catalog.json").read_text(encoding="utf-8"))
    species = {s["id"]: s for s in catalog["species"]}
    pokemon = {int(p["id"]): p for p in read_csv("pokemon.csv")}
    forms = {int(f["id"]): f for f in read_csv("pokemon_forms.csv")}
    evolution = read_csv("pokemon_evolution.csv")

    def variety(form_id):
        return pokemon[int(forms[int(form_id)]["pokemon_id"])]

    def is_default(form_id):
        return not form_id or variety(form_id)["is_default"] == "1"

    edges = []
    for child_id, child in sorted(species.items()):
        parent_id = child["evolvesFromSpeciesId"]
        if parent_id is None:
            continue
        methods = [e for e in evolution if int(e["evolved_species_id"]) == child_id
                   and is_default(e["evolved_pokemon_form_id"])]
        assert methods, f"No default-variety evolution metadata for #{child_id}"
        if any(is_default(e["required_pokemon_form_id"]) for e in methods):
            continue
        required = [variety(e["required_pokemon_form_id"]) for e in methods]
        assert all(int(p["species_id"]) == parent_id for p in required), f"Ancestry mismatch for #{child_id}"
        edges.append(dict(parentSpeciesId=parent_id, childSpeciesId=child_id,
                          requiredVarieties=sorted({p["identifier"] for p in required})))
    return dict(schemaVersion=1, maximumSpeciesId=catalog["maximumSpeciesId"],
                source=f"https://github.com/PokeAPI/pokeapi/tree/{REVISION}/data/v2/csv",
                sourceRevision=REVISION, excludedEdges=edges)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="Verify the committed rules without changing them")
    args = parser.parse_args()
    result = generate()
    output = DATA / "pokemon-evolution-rules.json"
    if args.check:
        assert json.loads(output.read_text(encoding="utf-8")) == result, "Bundled evolution rules differ from pinned source"
    else:
        output.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"{'Verified' if args.check else 'Generated'} {len(result['excludedEdges'])} alternate-variety evolution restrictions.")
