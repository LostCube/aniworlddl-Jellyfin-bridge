"""Trägt eine Version in manifest.json ein, das Verzeichnis für den Plugin-Katalog von Jellyfin.

Aufruf: update-manifest.py <Tag> <ZIP>
"""
import hashlib
import json
import pathlib
import sys
import zipfile

tag, archive = sys.argv[1], pathlib.Path(sys.argv[2])
meta = json.loads(zipfile.ZipFile(archive).read("meta.json"))
if tag != "v" + meta["version"]:
    sys.exit(f"Der Tag {tag} passt nicht zur Version {meta['version']} in der Projektdatei.")

manifest = pathlib.Path("manifest.json")
catalog = json.loads(manifest.read_text(encoding="utf-8"))
plugin = catalog[0]
base = f"https://github.com/LostCube/{plugin['name']}/releases"
entry = {
    "version": meta["version"],
    "changelog": f"{base}/tag/{tag}",
    "targetAbi": meta["targetAbi"],
    "sourceUrl": f"{base}/download/{tag}/{archive.name}",
    "checksum": hashlib.md5(archive.read_bytes()).hexdigest(),
    "timestamp": meta["timestamp"],
}
# Neueste zuerst, eine erneut veröffentlichte Version ersetzt ihren alten Eintrag
plugin["versions"] = [entry] + [v for v in plugin["versions"] if v["version"] != entry["version"]]
manifest.write_text(json.dumps(catalog, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
