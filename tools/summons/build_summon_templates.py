#!/usr/bin/env python3
"""Rebuilds ParaTool.Core/Resources/Vanilla/Vanilla_SummonTemplates.tsv from unpacked BG3 data.

One command:
    bash -c 'ulimit -v 6000000; python3 -I tools/summons/build_summon_templates.py "<UnpackedData dir>"'

The table lists every character RootTemplate that a Summon(<uuid>, ...) functor anywhere in the
game's stats files spawns, across all acts and the Honour mode: Shared, Gustav (acts 1-2),
GustavDev (act 3), Honour and GustavX (the final act). Later layers override earlier ones, the
way the paks load. Columns: templateUuid, stats, displayNameHandle, name_en, name_ru.

The final-act ally spells (Target_END_AllyAbility*Summon and the Target_END_AllyAbilities_* group
spells) never call Summon(): they only apply a status, and the story script
Act3c_END_AllyAbilities.txt brings in characters already placed in the level. Those characters'
templates are added to the table as well, and the spell -> unit links are written next to this
script as final_act_allies.tsv.
"""
import glob
import os
import re
import sys
import xml.etree.ElementTree as ET

# Pak load order: a template defined again in a later layer replaces the earlier one.
LAYERS = [
    "Shared/Public/Shared", "Shared/Public/SharedDev",
    "Gustav/Public/Gustav", "Gustav/Public/GustavDev", "Gustav/Public/Honour",
    "GustavX/Public/GustavX", "GustavX/Public/HonourX",
]
SUMMON = re.compile(r"\bSummon\(\s*([0-9a-fA-F-]{36})")


def summon_uuids(root):
    found = set()
    for layer in LAYERS:
        pattern = os.path.join(root, layer, "Stats", "Generated", "Data", "*.txt")
        for path in glob.glob(pattern):
            with open(path, encoding="utf-8", errors="replace") as f:
                found.update(m.group(1).lower() for m in SUMMON.finditer(f.read()))
    return found


def read_templates(root):
    """template uuid -> (type, stats, parent, name handle); later layers override."""
    templates = {}
    for layer in LAYERS:
        path = os.path.join(root, layer, "RootTemplates", "_merged.lsf.lsx")
        if not os.path.exists(path):
            continue
        for _, node in ET.iterparse(path, events=("end",)):
            if node.tag != "node" or node.get("id") != "GameObjects":
                continue
            attrs = {a.get("id"): a for a in node.findall("attribute")}

            def value(key):
                a = attrs.get(key)
                return a.get("value") if a is not None else None

            key = value("MapKey")
            if key:
                name = attrs.get("DisplayName")
                templates[key.lower()] = (
                    (value("Type") or "").lower(), value("Stats"),
                    value("ParentTemplateId"), name.get("handle") if name is not None else None)
            node.clear()
    return templates


GOAL_GLOB = "*/Mods/*/Story/RawFiles/Goals/Act3c_END_AllyAbilities.txt"
POTENTIAL = re.compile(
    r'PotentialSummons\(\s*"([^"]+)"\s*,\s*"[^"]*"\s*,\s*\(CHARACTER\)(\S+?)_([0-9a-f]{8}-[0-9a-f-]{27})')
MAPKEY = re.compile(r'id="MapKey" type="FixedString" value="([0-9a-f-]{36})"')
TEMPLATE_NAME = re.compile(r'id="TemplateName" type="FixedString" value="([0-9a-f-]{36})"')
STATS_ATTR = re.compile(r'id="Stats" type="FixedString" value="([^"]*)"')


def read_ally_links(root):
    """(spell, unit symbol, instance uuid, goal file, goal line) for every row the ally script lists."""
    links = []
    for path in sorted(glob.glob(os.path.join(root, GOAL_GLOB))):
        with open(path, encoding="utf-8", errors="replace") as f:
            for n, line in enumerate(f, 1):
                m = POTENTIAL.search(line)
                if m:
                    links.append((m.group(1), m.group(2), m.group(3).lower(),
                                  os.path.relpath(path, root), n))
    return links


def read_instances(root, wanted):
    """instance uuid -> (template uuid, stats override, level file, line) for placed characters."""
    found = {}
    paths = []
    for area in ("Globals", "Levels"):
        paths += glob.glob(os.path.join(root, "*/Mods/*", area, "*/Characters/_merged.lsf.lsx"))
    for path in sorted(paths):
        rel = os.path.relpath(path, root)
        cur = None
        with open(path, encoding="utf-8", errors="replace") as f:
            for n, line in enumerate(f, 1):
                m = MAPKEY.search(line)
                if m:
                    key = m.group(1).lower()
                    cur = {"uuid": key, "stats": None} if key in wanted else None
                    continue
                if cur is None:
                    continue
                m = STATS_ATTR.search(line)
                if m:
                    cur["stats"] = m.group(1)
                m = TEMPLATE_NAME.search(line)
                if m:
                    found[cur["uuid"]] = (m.group(1).lower(), cur["stats"], rel, n)
                    cur = None
    return found


def read_loca(root, lang):
    texts = {}
    for path in glob.glob(os.path.join(root, lang, "Localization", lang, "*.loca.xml")):
        for _, node in ET.iterparse(path, events=("end",)):
            if node.tag == "content":
                texts[node.get("contentuid")] = node.text or ""
            node.clear()
    return texts


def clean(text):
    return text.replace("\t", " ").replace("\n", " ").replace("\r", "")


def main():
    if len(sys.argv) < 2:
        sys.exit("usage: build_summon_templates.py <UnpackedData dir> [output tsv]")
    root = sys.argv[1]
    here = os.path.dirname(os.path.abspath(__file__))
    out = sys.argv[2] if len(sys.argv) > 2 else os.path.join(
        here, "..", "..", "ParaTool.Core", "Resources", "Vanilla", "Vanilla_SummonTemplates.tsv")

    uuids = set(summon_uuids(root))
    templates = read_templates(root)
    links = read_ally_links(root)
    instances = read_instances(root, {link[2] for link in links})
    uuids.update(i[0] for i in instances.values())
    uuids = sorted(uuids)
    en, ru = read_loca(root, "English"), read_loca(root, "Russian")

    rows, skipped = [], []
    for uuid in uuids:
        kind = stats = handle = None
        cur = uuid
        for _ in range(20):
            if cur is None or cur not in templates:
                break
            t, s, parent, h = templates[cur]
            kind = kind or t
            stats = stats or s
            handle = handle or h
            cur = parent or None
        if not kind:
            skipped.append((uuid, "template not found"))
        elif kind != "character":
            skipped.append((uuid, "not a character: " + kind))
        elif not stats:
            skipped.append((uuid, "no stats"))
        else:
            rows.append("\t".join([uuid, stats, handle or "",
                                   clean(en.get(handle, "")), clean(ru.get(handle, ""))]))

    ally_out = os.path.join(here, "final_act_allies.tsv")
    ally_rows = []
    for spell, symbol, inst, goal, goal_line in links:
        if inst not in instances:
            skipped.append((inst, f"ally {symbol}: placed character not found"))
            continue
        tpl, stats, level, level_line = instances[inst]
        ally_rows.append("\t".join([spell, symbol, inst, tpl, stats or "",
                                    f"{goal}:{goal_line}", f"{level}:{level_line}"]))
    with open(ally_out, "w", encoding="utf-8", newline="") as f:
        f.write("spell\tunit\tinstanceUuid\ttemplateUuid\tstatsOverride\tscript\tplacedIn\n")
        f.write("\n".join(ally_rows) + "\n")
    print(f"Ally links: {len(ally_rows)}/{len(links)} -> {ally_out}")

    with open(out, "w", encoding="utf-8", newline="") as f:
        f.write("templateUuid\tstats\tdisplayNameHandle\tname_en\tname_ru\n")
        f.write("\n".join(rows) + "\n")
    print(f"Summon templates: {len(rows)}/{len(uuids)} -> {out}")
    for uuid, why in skipped:
        print(f"  skipped {uuid}: {why}", file=sys.stderr)


if __name__ == "__main__":
    main()
