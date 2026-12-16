# Faces of a collection share its bytes

Each face used from an installed `.ttc`/`.otc` was rebuilt as a standalone font (`SfntCollection.ExtractFace`) and kept for the life of the
process. The ten faces of `NotoSansCJK-Regular.ttc` all point at one 15.4 MB `CFF ` table, so every locale used cost another 16 MB copy of it.
Such a collection is now loaded once (18.6 MB) and each face is read where it is in it.

- **This replaces "a face is extracted, not addressed"** (`2026-09-24-font-collections-are-discovered.md`) for the collections it shares. That
  choice was made to spare every table reader, but they all take a table's offset from the directory, and offsets in a collection count
  from the start of the file. Only `OpenTypeFontface.Read` had to change, to start at `FontFileData.FaceOffset` instead of 0.
- **The array is padded to a multiple of four.** `IRefFontTable` copies a table with its padding, and the last table of a file may have none.
- **The key of a face is the hash of its standalone form**, not of the bytes it shares or of those and its index. A font from
  `src: local()` is added as a standalone font, so with any other key a document that names a face both ways embeds it twice. It is
  computed over the tables in place (`SfntCollection.HashFace`), as making that form to hash it adds about 20 MB to the peak. It also
  checks every table of the face against the file.
- **A face that is embedded whole is still rebuilt** (`FontFileData.StandaloneBytes`), because a PDF needs a font file and not a
  collection. `FontSet.TryGetFontData` also still gives a standalone font. It is what `src: local()` reads, so a face used both by its
  name and through `local()` keeps a standalone copy beside the collection.
- **Only a collection whose file is at most half as large again as the face asked for is shared.** One that holds unrelated faces would
  cost more than the face it is loaded for. The first face asked for decides for the whole file. With one face of Noto Sans CJK in use
  the cost is 3 MB more than before; from the second on each is about 15 MB less.
- Evidence: `SfntCollectionTests`. Documents in Japanese, Simplified and Traditional Chinese (Taiwan and Hong Kong), Korean and English left
  97 MB live after a full collection before, and 37 MB now. The PDFs are the same apart from the random subset tags, each with its own
  locale's face.
