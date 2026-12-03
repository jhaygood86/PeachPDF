# Block floats in a running header: the letterhead shape is pinned (#2529)

The report (floated `div`s first in a `position: running()` header, then unfloated text, margin box `width: 100%`, page margins 0)
was the same defect as [floats and absolute boxes in a running element](2026-11-26-floats-and-absolute-boxes-in-a-running-element-paint.md):
the fragment builder dropped out-of-flow children, so nothing floated was painted. It was reported against 0.10.1, which predates
that fix, and it is already fixed on `main`; this change only adds the missing regression coverage.

Why a new test: the earlier tests floated `<span>`s with default `@page` margins. The letterhead shape is block floats that open the
running element, before any inline text, so it exercises float placement at the start of the synthetic containing block
(css2 section 9.5 floats; css-gcpm-3 `element()`; css-page-3 margin box content). `FloatedBlocksBeforeUnfloatedText_AreFragmentsAtTheirSides`
asserts the left float sits at the margin box's left edge, the right float at its right edge, and both hold their words.

Evidence: rendered the issue's HTML through the CLI (page margin 0 and default): MuPDF text extraction shows FLOATLEFT at the left,
FLOATRIGHT at the right, NOTFLOATED beside the left float (text flows beside a float, so it is not centered between them), then "Body text".

WPT: nothing to gain. Upstream `css-gcpm` has only leader/string-set tests and `css-page/margin-boxes` has no running-element reftest;
neither directory is a gated module in `wpt/modules.json`, so no floor moved.
