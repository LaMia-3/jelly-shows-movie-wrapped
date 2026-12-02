// One-time seed of the catalog tile.
//
// PackageInfo.imageUrl (Jellyfin.Model/Updates/PackageInfo.cs, JSON name "imageUrl") is the tile the
// dashboard shows for an installable plugin. It belongs to the catalog file only: the meta.json inside
// a package has imagePath/imageResourceName instead, so putting an imageUrl there would do nothing.
//
// tools/add-manifest-entry.py keeps an imageUrl already in the file, so this only has to run once.
import { readFileSync, writeFileSync } from "node:fs";

const manifest = process.argv[2] ?? "manifest.json";
const url =
  process.argv[3] ??
  "https://raw.githubusercontent.com/LaMia-3/jelly-shows-movie-wrapped/main/docs/img/catalog.png";

const catalog = JSON.parse(readFileSync(manifest, "utf8"));
const plugin = catalog[0];
if (plugin.imageUrl === url) {
  console.log(`${manifest}: imageUrl already set`);
} else {
  const ordered = {};
  for (const [key, value] of Object.entries(plugin)) {
    ordered[key] = value;
    if (key === "owner") {
      ordered.imageUrl = url;
    }
  }
  catalog[0] = ordered;
  writeFileSync(manifest, JSON.stringify(catalog, null, 2) + "\n");
  console.log(`${manifest}: set imageUrl to ${url}`);
}
