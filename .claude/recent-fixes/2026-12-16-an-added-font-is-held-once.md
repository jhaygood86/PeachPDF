# An added font is held once

In a PDF, `AddFontFromStream` and `@font-face` copied the font file five times on its way into the resolver: into a `MemoryStream`, out of
it, again in `FontSet.AddData`, then into and out of another stream in `FontResolver.AddFont`. A font over 85,000 bytes puts all of those on the
large object heap, and a service that registers its fonts on every `PdfGenerator` pays for them in every document. The bytes are now
read once, into an array of the stream's remaining length, and that array is the one the resolver keeps.

- **`FontSet.AddData` still copies**, because its caller may change the buffer afterwards.
- **A stream that is not in memory or a file is buffered first**, as reading it may have to wait. So is one that cannot seek, as its
  length is not known.
- **The stream's length only sizes the array.** One that misstates it is still read to its end, as before.
- Evidence: `FontSetPublicApiTests.AddStream_HoldsTheFontInMemoryOnce`: 2.17 MB allocated for a 431 KB font before. A document with two
  added 400 KB fonts went from 7 MB allocated to 4 MB.
