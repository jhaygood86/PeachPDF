# Tag `-peachpdf-pdf-annotation-*` annotations in tagged PDF

With `EnableTaggedPdf`, a file-attachment/note/stamp annotation was written with no `/StructParent`, no `/OBJR` in a structure element, no `/Contents` and no page `/Tabs /S`, so Acrobat's "Tagged annotations" check failed (links were tied already, annotations were not).

- `PdfAnnotationBuilder.AddAnnotation` now returns a `PdfAnnotationHandle`; `PdfTagRecorder.TagAnnotation` ties it to the element the annotation was collected from (`PageAnnotation.Source`). It shares one private `TieToStructure` with `LinkAnnotation`, so links and annotations cannot drift apart.
- The element an empty `<span>` becomes is a childless `/Span`; `TagAnnotation` retypes that to `/Annot`. A span that holds content keeps its type.
- `/Contents` falls back to the annotation's contents, then its subject, then the attached file name; an existing `/Contents` is never overwritten.
- Must run after `Finish()` (it appends ParentTree number entries), which `PdfGenerator.HandleAnnotations` already is.
- Evidence: `FileAttachment_InATaggedDocument_IsTiedToItsStructureElement`; PeachPDF.Tests and PeachDrawing.PDF.Tests green.
