# Kenshi World Map Tool

A standalone Windows desktop utility for Kenshi world builders. It replaces Kenshi's terrain heightmap (`fullmap.tif`) and clears vanilla placed buildings, towns, roads, road paint, map features, and placed fog volumes into a clean-slate mod folder without touching your base Kenshi installation.

For painting biomes (`biomemap.png`) and weather regions (`areasmap.tga`), use the companion zero-install browser tool: [Kenshi Biome Map Editor](https://teppum.github.io/kenshi-biome-editor/) ([source repository](https://github.com/teppuM/kenshi-biome-editor)).

## What it does

Every option is a checkbox so you can run only the steps you need:

- Clear vanilla placed buildings, towns, and road records: reads all four base leveldata layers (`data/newland/leveldata/`, `Newwworld`, `Dialogue`, `rebirth`) and writes clearing overrides for all 13,049 buildings across 453 zones, 304 town placements, and 2,109 roads into `<Mod>/leveldata/`.
- Clear vanilla map features: writes an empty `MF01` `features.dat` (32,776 bytes) to `<Mod>/newland/land/textures/features.dat`.
- Clear vanilla placed fog volumes: writes an empty `FF02` `fogfeatures.dat` (8 bytes) to `<Mod>/newland/land/textures/fogfeatures.dat`.
- Strip road paint from ground overlays: reads all 64 `new_overlay.X.Y.png` tiles as raw non-premultiplied RGBA, zeroes the alpha (road) channel while leaving the red, green (grass), and blue (dirt) channels byte-for-byte untouched, and writes only the tiles that contained road paint.
- Replace terrain heightmap: reads any 16-bit PNG, 8-bit PNG, or uncompressed 16-bit grayscale TIFF and streams a valid 16385 x 16385 uncompressed 16-bit little-endian grayscale `fullmap.tif` in 64-row bands (low memory usage), plus writes or merges `RE_Kenshi.json` rebinds.
- Write empty `<ModName>.mod`: creates an empty V16 `.mod` file if one does not already exist so the game launcher lists the mod.

## Compatibility

Tested in-game on [MeitouClient](https://meitou.kenshi.wiki) 0.24.3. Original Kenshi with RE_Kenshi uses the same `RE_Kenshi.json` rebind format and Ogre resource group folders, though map clearing has not yet been tested end-to-end in original Kenshi.

## Building from source

Requires the .NET 11 SDK on Windows:

```
dotnet build -c Release
```

To publish a single self-contained Windows executable (no .NET runtime required for end users):

```
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

## License

The Unlicense (public domain). See `LICENSE`.
