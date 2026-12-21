#!/usr/bin/env python3
"""Rebuilds ParaTool.Core/Resources/Vanilla/Vanilla_SummonTemplates.tsv from unpacked BG3 data.

One command:
    bash -c 'ulimit -v 6000000; python3 -I tools/summons/build_summon_templates.py "<UnpackedData dir>"'

The table lists every character RootTemplate that a Summon(<uuid>, ...) functor anywhere in the
game's stats files spawns, across all acts and the Honour mode: Shared, Gustav (acts 1-2),
GustavDev (act 3), Honour and GustavX (the final act). Later layers override earlier ones, the
way the paks load. Columns: templateUuid, stats, displayNameHandle, name_en, name_ru.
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

    uuids = sorted(summon_uuids(root))
    templates = read_templates(root)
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

    with open(out, "w", encoding="utf-8", newline="") as f:
        f.write("templateUuid\tstats\tdisplayNameHandle\tname_en\tname_ru\n")
        f.write("\n".join(rows) + "\n")
    print(f"Summon templates: {len(rows)}/{len(uuids)} -> {out}")
    for uuid, why in skipped:
        print(f"  skipped {uuid}: {why}", file=sys.stderr)


if __name__ == "__main__":
    main()
