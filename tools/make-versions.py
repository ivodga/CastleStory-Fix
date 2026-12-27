#!/usr/bin/env python3
"""Castle Story Fix - versions.json (et zips par mod) pour une release GitHub.

Le Mod Manager (1.28.0+) lit l'asset versions.json de la derniere release du depot declare par chaque mod
("github" du manifest.json) : chaque mod est compare a SA version, et "Mettre a jour" telecharge SON zip.

Usage :
    python make-versions.py                 # versions.json dans ./release (sans zips par mod)
    python make-versions.py --zips          # + un zip par mod : CastleStoryFix-<Dossier>.zip
    python make-versions.py --mods <dossier mods\\CastleStoryFix> --out <dossier>

A joindre a la release : versions.json, les zips par mod (avec --zips) et le zip de l'installateur.
The Mod Manager (1.28.0+) reads the versions.json asset of the latest release; attach versions.json,
the per-mod zips (--zips) and the installer zip to the release.
"""
import argparse, json, os, sys, zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULT_MODS = os.path.normpath(os.path.join(HERE, "..", "mods", "CastleStoryFix"))


def read_manifest(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def zip_mod(folder, name, dest):
    # structure lue par l'import du Mod Manager : <Dossier>/manifest.json a la racine du zip
    with zipfile.ZipFile(dest, "w", zipfile.ZIP_DEFLATED) as z:
        for root, dirs, files in os.walk(folder):
            dirs.sort()
            for fn in sorted(files):
                full = os.path.join(root, fn)
                rel = os.path.relpath(full, folder).replace(os.sep, "/")
                z.write(full, name + "/" + rel)


def main():
    ap = argparse.ArgumentParser(description="versions.json (+ zips par mod) pour une release GitHub")
    ap.add_argument("--mods", default=DEFAULT_MODS, help="dossier mods\\CastleStoryFix du pack")
    ap.add_argument("--out", default=os.path.join(os.getcwd(), "release"), help="dossier de sortie")
    ap.add_argument("--zips", action="store_true", help="creer aussi un zip par mod")
    a = ap.parse_args()

    if not os.path.isdir(a.mods):
        sys.exit("dossier introuvable : " + a.mods)
    os.makedirs(a.out, exist_ok=True)
    mods = {}
    for d in sorted(os.listdir(a.mods)):
        folder = os.path.join(a.mods, d)
        mf = os.path.join(folder, "manifest.json")
        if not os.path.isfile(mf):
            continue
        m = read_manifest(mf)
        mid, ver = m.get("id"), m.get("version")
        if not mid or not ver:
            print("ignore (id ou version manquant) :", d)
            continue
        if mid in mods:
            sys.exit("id en double : " + mid)
        e = {"version": ver}
        if a.zips:
            asset = "CastleStoryFix-" + d + ".zip"
            zip_mod(folder, d, os.path.join(a.out, asset))
            e["asset"] = asset
        mods[mid] = e
        print("%-40s %-10s %s" % (mid, ver, e.get("asset", "")))
    out = os.path.join(a.out, "versions.json")
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        json.dump({"format": "csf-versions", "mods": mods}, f, indent=2, ensure_ascii=False)
        f.write("\n")
    print("%d mod(s) -> %s" % (len(mods), out))


if __name__ == "__main__":
    main()
