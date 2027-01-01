# How PeachPDF Is Tested

PeachPDF is a rendering engine, and rendering bugs are easy to ship and hard to notice — a PDF can contain exactly the right operators and still look wrong. This page describes how the project guards against that: the automated test suite, the continuous-integration pipeline that runs it, the coverage gate on every change, and the rasterization-based checks that verify output actually *looks* right rather than merely containing the expected tokens.

If you're contributing and want the exact local commands and conventions, see [CONTRIBUTING.md](https://github.com/jhaygood86/PeachPDF/blob/main/CONTRIBUTING.md) — this page is the higher-level overview of what runs and why.

## The test suite

The main suites are two [xUnit](https://xunit.net/) projects that share a namespace: `src/tests/PeachBrackets.Engine.Tests` (the HTML parser, CSS cascade, layout engines, painting and SVG subsystem, asserted on directly) and `src/tests/PeachPDF.Tests` (PDF output, the declarative API, fonts and the rest), together (the count is cases, theories expanded) {% if site.data.tests %}{{ site.data.tests.total }}{% else %}10,000+{% endif %} tests covering the HTML parser, CSS cascade, layout engines (block, inline, flex, table, multi-column), painting, the SVG subsystem, the font pipeline, and PDF output. The font and text engine, `PeachDrawing.Text`, has its own xUnit project, `src/tests/PeachDrawing.Text.Tests`: the font parsers and tables, shaping, bidirectional text and script itemization, hyphenation, the Unicode conformance suites, and the public API of the package. Every other package has a test project of its own, written the way a consumer of that package uses it and never referencing PeachPDF: `PeachDrawing.Core.Tests`, `PeachDrawing.Tests` (the raster backend), `PeachDrawing.PDF.Tests`, `PeachDrawing.Svg.Tests`, `PeachDrawing.Skia.Tests`, `PeachBrackets.Avalonia.Tests` (the Avalonia view run in Avalonia's headless platform), `PeachDrawing.Win2D.Tests`, `PeachDrawing.CoreGraphics.Tests`, `PeachDrawing.Text.Brotli.Tests`, `PeachBrackets.Tests`, `PeachBrackets.WinUI.Tests` and `.UITests`, `PeachBrackets.Android.Tests`, `PeachBrackets.Apple.Tests` and `.AppTests`, plus `PeachPDF.Cli.Tests` and `PeachPDF.SourceGenerators.Tests`.

The suite multi-targets **`net10.0` and `net11.0`**, and both target frameworks are first-class: continuous integration builds and runs the main suites against each on Windows, Ubuntu and macOS. (For routine *local* iteration you can run a single target framework to cut build/test time — see [CONTRIBUTING.md](https://github.com/jhaygood86/PeachPDF/blob/main/CONTRIBUTING.md) — but that's a local convenience, not the canonical way the project is validated.)

## Continuous integration

Every pull request and every push to `main` runs the [test workflow](https://github.com/jhaygood86/PeachPDF/blob/main/.github/workflows/test.yml) across a three-OS matrix — **`windows-latest`, `ubuntu-latest`, and `macos-latest`** — so platform-specific behavior (most often font discovery and text metrics) is exercised everywhere PeachPDF is expected to run. The work is split into parallel jobs so a run takes as long as its slowest leg rather than the sum of every step. On each OS:

1. three **test legs** run side by side: `main` (builds `PeachPDF.Tests` and `PeachBrackets.Engine.Tests` in Release, installs the **Playwright Chromium** browser the engine project's browser-backed tests use, and runs each project on each target framework in turn), `engine` (the font and text engine's tests; every target framework on Ubuntu, net10.0 on Windows and macOS) and `small` (the CLI, the drawing abstraction, the raster, PDF, SVG and Skia backends, the `PeachBrackets` public-API tests, the Android view logic, the source generators and the managed Brotli codec, plus on Windows the Win2D backend, the WinUI control and the WinUI control in a real window). All of them collect code coverage. macOS does not install the .NET 11 release-candidate SDK, so net11.0 is covered on Windows, Ubuntu and macOS;
2. a **coverage job** merges that OS's legs into one report and, on pull requests, enforces the **diff-coverage gate**;
3. a separate job **builds the TestHarness** showcase generator (see [below](#the-showcase-harness)) and the Blazor WebAssembly demo; and
4. a **conformance job** (Ubuntu) renders a sample document at every PDF/A level — 1a through 4f — with the Release `peachpdf` command-line tool and validates each file with [veraPDF](https://verapdf.org), failing the run if any level does not validate. veraPDF is pinned to one version and checksum, and the PDFs and its XML reports are uploaded as build artifacts. The same job renders an accessible-document sample (headings, landmarks, a figure, lists, a table with headers, links and a labeled field) as PDF/UA-1 and PDF/UA-2, and combined with PDF/A-2a and PDF/A-4, and validates each against the PDF/UA profile (and the PDF/A one). PDF/X has no veraPDF profile, so it is covered by the unit tests only.

Five further workflows run only when a pull request touches the code they cover, and are not part of `test-gate`: **Android** (builds the `PeachBrackets.Android` view, runs its logic tests and drives the example app on an emulator), **Apple** (on a Mac runner: builds the macOS and iOS views, runs their logic and macOS app-bundle tests, and smoke-tests the macOS and iOS examples), **CoreGraphics** (the CoreGraphics backend's tests and example on a Mac runner), **WinUI** (builds the WinUI example app, smoke-tests it and checks its UI Automation tree) and **API reference** (generates the API reference for every package and fails on a link that does not resolve).

A documentation-only change shouldn't pay for the full build/test cycle, but the workflow also feeds a required status check — so it always runs, and the heavy jobs above are gated on whether anything under `src/**` actually changed. When only docs change, they are skipped and the final `test-gate` job still reports success. That `test-gate` job is the single check to require: it fails if any test, coverage or build job failed or was canceled. A newer push to the same pull request cancels its in-flight run, and every job has a timeout so a hung test host cannot hold a runner for hours.

## Coverage gate

Pull requests must meet **90% diff coverage** — the coverage of the lines the change actually touches, not the whole codebase. This is enforced by [diff-cover](https://github.com/Bachmann1234/diff_cover) comparing the change against its base branch, using [coverlet](https://github.com/coverlet-coverage/coverlet) output in Cobertura format (collected through its Microsoft.Testing.Platform integration). The HTML coverage report and the diff-coverage report are uploaded as build artifacts on every run, so a shortfall is easy to inspect.

The intent is simple: new and changed code arrives with tests, rather than leaving CI to discover the gap after merge.

## Rasterization-based verification (a development practice, not a CI gate)

A test that only asserts on substrings of the PDF content stream (`/SMask`, `Tj`, `/ShadingType`, and the like) is **not** proof that a feature renders correctly. A token can be fully present while the composed, positioned result is visually broken or blank — an entirely non-functional `<mask>` implementation once passed every substring test it had. For anything touching PDF graphics state — soft masks, patterns, clip paths, gradients, transparency groups, transforms — the automated suite prefers structural/adjacency assertions (for example, checking that a graphics-state operator and the drawing operator it modifies appear together) rather than a bare token search.

Beyond those automated assertions, the strongest check is to **rasterize the output and inspect the pixels** — and where transparency, soft-mask, or blend-mode output is involved, to rasterize with **two independent renderers, not one**:

- **[PDFium](https://pdfium.googlesource.com/pdfium/)** — the engine inside Chrome and Edge, and the stricter, more representative check.
- **[MuPDF](https://mupdf.com/)** — useful as a second opinion, but unusually lenient about transparency-group conformance: it will happily render content "correctly" that PDFium refuses.

Agreement between both is real evidence; a single lenient render that happens to look right is not. This two-renderer cross-check is **not part of the automated CI pipeline** — it's a manual verification step performed during development when a change touches graphics-state output, and it's a practice we recommend contributors run themselves before submitting such a change. (One way to do it is a short Python script using [`pymupdf`](https://pymupdf.readthedocs.io/) and [`pypdfium2`](https://github.com/pypdfium2-team/pypdfium2) to render the same page with each engine and compare the images.)

## Web platform tests (a CI gate on pass counts)

The suite above is written by the project; the [web-platform-tests](https://web-platform-tests.org) are the browsers' own. `PeachBrackets.WptRunner` (under `src/harness/`) runs the **reftests** of 16 CSS modules (CSS 2 flow, floats, positioning, tables and generated content, flexbox, grid, tables, position, backgrounds, color, values, text, fonts, transforms, multi-column and lists) through the public `PeachBrackets` API only: each test and each of its references is loaded as a screen document in an 800×600 viewport, painted onto a `PeachDrawing` bitmap with one CSS pixel per device pixel, and compared pixel for pixel, as the [reftest rules](https://web-platform-tests.org/writing-tests/reftests.html) describe — `match` and `mismatch` references, reference chains, `<meta name=fuzzy>` allowances. A **print reftest** (`<meta name=flags content=paged>`) is laid out as print pages instead, 5in × 3in unless an `@page` rule says otherwise: the pages `<meta name=reftest-pages>` selects (all of them when absent) are painted one under the other and compared with every page of the reference. Tests that need script (`reftest-wait`, an inline script) are skipped, and so are the testharness.js tests, which the runner's separate `--testharness` mode runs (below). A test whose images match but show nothing (one flat white or transparent image) is reported as `blank` and never counts as a pass, so a renderer that draws nothing cannot score.

Pages and everything they load come from an **in-process server** (`harness/PeachBrackets.WptRunner/Server/`) rather than from the disk: it answers for `web-platform.test` and the sibling domains WPT uses, on WPT's ports, and does what `wptserve` does for these tests: `.sub.` substitution (`{{host}}`, `{{domains[www]}}`, `{{ports[http][0]}}`, `{{location[...]}}`, `{{GET[...]}}`...), `?pipe=`, `.headers` files (an `application/xhtml+xml` type makes a `.html` test an XML document), the page of a `.any.js` or `.window.js` file, cookies, a stash, a request log, and C# ports of the `.py` handlers the tests use. A test that names a `.py` file with no ported handler is skipped with that file as the reason.

The tests are not part of the repository: the runner fetches the commit pinned in `wpt/WPT_COMMIT` into a cache folder. A `.xht` or `.xhtml` test is served as `application/xhtml+xml`, so it goes through the XML parser (`DocumentSyntax.Xml`), as it does in a browser.

```bash
dotnet run --project harness/PeachBrackets.WptRunner -f net10.0 -- fetch
dotnet run --project harness/PeachBrackets.WptRunner -f net10.0 -- run --wpt ~/.peachbrackets-wpt/wpt/<commit> --module css-flexbox --filter /abspos/
dotnet run --project harness/PeachBrackets.WptRunner -f net10.0 -- run --wpt <checkout> --test css/css-flexbox/abspos/abspos-autopos-htb-ltr.html   # also writes PNGs of every image compared
```

`--out <dir>` writes one JSON file per module (the passing, blank, failing and skipped tests with the reason for each failure) and a `summary.md` with the most common failure reasons.

The gate is a **floor per module** in `wpt/wpt-floors.json`: the [WPT workflow](https://github.com/jhaygood86/PeachPDF/blob/main/.github/workflows/wpt.yml) runs on pull requests that touch the engine or the drawing packages and fails when a module passes fewer tests than its floor. The pass rate is not expected to be 100%; the point is that it never falls and that a change which makes more tests pass raises its floor in the same pull request (`run --floors <file> --update-floors`, which never lowers a floor). The reftests that need JavaScript (about a tenth of them, including the `reftest-wait` ones) are skipped unless the run is given `--scripting`, which loads each page with the [PeachBrackets.Scripting](peachbrackets-scripting.md) host and waits for its scripts to settle; that run has its own floors in `wpt/wpt-floors-scripting.json` (`run --scripting --floors <that file>`). The same runner also runs **testharness.js tests** - chiefly of the DOM standard (`wpt/dom/`: nodes, events, ranges, traversal and the rest), and also the script-based `css/css-tables` layout tests, all grouped in `wpt/testharness-modules.json` - with `run --testharness`: each page loads the real `resources/testharness.js` in the [PeachBrackets.Scripting](peachbrackets-scripting.md) host, only `testharnessreport.js` is replaced (by a script that logs the subtest results as one line), and a `.any.js` or `.window.js` file is wrapped in the window page the WPT server would generate for it. The gate counts **passing subtests** per module (a file passes only when every subtest does, which almost none do yet), against `wpt/wpt-floors-dom.json`; a test for a worker, or one that needs server-side substitution, is skipped. A test whose DOM interface PeachBrackets does not model fails and stays under its floor. `PEACHBRACKETS_WPT_SUBTESTS=<file>` appends every failing subtest (path, status, name, message) to a file, which is how to see what to build next. `PeachBrackets.Scripting.Tests` also runs real React 18 in the script host as an integration test (the UMD builds are fetched into `~/.peachbrackets-react`, and the test skips offline). The runner draws with a `FontSet` that does not see the machine's fonts (`new FontSet(includeInstalledFonts: false)`) and only the fonts it adds: the bundled Liberation faces behind every generic family, Ahem, STIX Two Math for `math`, and the Noto script subsets of `assets/fonts` (`generate_wpt_fallback_subsets.py` makes the CJK, Khmer, Thai, Myanmar and Latin ones) for a character they lack. A run therefore gives the same counts on every machine and the floors hold anywhere. A test that no engine following the specification can pass (its reference contradicts the text it cites) is listed with its reason in `wpt/wpt-expected-failures.json` instead of being left to the floor: the gate fails if a listed test **passes** (the entry is then wrong, or the engine has moved off the specification) or if no module runs it (`run --expected-failures <file>`).

## PDFium pixel tests (a CI gate on a pass count)

The PDF reader in `PeachDrawing.PDF` is checked against PDFium's own test suite. `PeachDrawing.PDF.PdfiumRunner` (under `src/harness/`) takes the pixel-test PDFs of PDFium's `testing/resources/pixel` (hand-written templates, which it expands the way PDFium's own tool does), renders every page through `PdfPageSource` onto a `PeachDrawing` raster canvas at one pixel per point on a white background, and compares it with the PNG PDFium checked in for that page. A page passes when at most 2% of its pixels differ by more than 48 in some channel (`--max-diff` and `--threshold` change this: PDFium's anti-aliasing and hinting never match exactly). A page that keeps under a quarter of the ink PDFium drew (at least 16 pixels well off white) is counted as *blank*, never as a pass, even when it sits inside the tolerance. PDFium's test tool tints every form field (but push buttons, signatures and read-only fields) with a highlight color, so the runner draws the same tint over each field before comparing; the caret and scroll bar chrome its form-fill environment adds, and text a script types into a field, are not reproduced.

The corpus is not part of the repository: the runner fetches the commit pinned in `pdfium/PDFIUM_COMMIT` into a cache folder. Use `fetch` rather than a `git clone` of PDFium: several of the PDFs are hand-written with byte offsets in them, and a checkout that converts line endings (`core.autocrlf`) breaks them.

```bash
dotnet run --project harness/PeachDrawing.PDF.PdfiumRunner -f net10.0 -- fetch
dotnet run --project harness/PeachDrawing.PDF.PdfiumRunner -f net10.0 -- run --corpus ~/.peachdrawing-pdfium/pdfium/<commit> --filter bug_
dotnet run --project harness/PeachDrawing.PDF.PdfiumRunner -f net10.0 -- run --corpus <checkout> --test pixel/bug_1012369   # also writes both renderings as PNGs
```

`--out <dir>` writes the passing, blank, failing and skipped tests (with the reason for each failure) as JSON. The gate is a **floor** in `pdfium/pdfium-floors.json`: the PDFium workflow runs on pull requests that touch the drawing packages and fails when fewer tests pass than the floor. The pass rate is not expected to be 100%; the point is that it never falls and that a change which makes more tests pass raises the floor in the same pull request (`run --floors <file> --update-floors`, which never lowers it). A disagreement is a lead, not a verdict: PDFium is not right about everything, so confirm with a second renderer before treating it as a defect here.

### The pdf.js regression PDFs

The same runner also takes the PDFs of [pdf.js](https://github.com/mozilla/pdf.js)'s `test/pdfs` (an Apache-2.0 repository; files over 3 MB, and the `.link` entries that name PDFs to download from elsewhere, are left out). They are real documents that broke a PDF reader once, so they cover what the hand-written PDFium cases do not: producers, fonts and structures as they occur in the wild. They carry no reference images, so PDFium is the reference: `oracle` renders **every page** of every PDF with PDFium through [pypdfium2](https://pypi.org/project/pypdfium2/) (the version is pinned in `oracle/requirements.txt`, so the references do not drift) into a folder, and `run --kind pdfjs` compares each page with it, at the size PDFium rounded the page up to.

```bash
dotnet run --project harness/PeachDrawing.PDF.PdfiumRunner -f net10.0 -- fetch --kind pdfjs
dotnet run --project harness/PeachDrawing.PDF.PdfiumRunner -f net10.0 -- oracle --corpus ~/.peachdrawing-pdfium/pdfjs/<commit> --out pdfjs-oracle
dotnet run --project harness/PeachDrawing.PDF.PdfiumRunner -f net10.0 -- run --kind pdfjs --corpus ~/.peachdrawing-pdfium/pdfjs/<commit> --oracle pdfjs-oracle --filter issue
```

The oracle resumes where an interrupted run stopped; `--max-pages` caps the pages rendered per file when a quick pass is wanted. A PDF PDFium cannot open, or a page it cannot render, has no reference and is counted as skipped. The pass rate is lower than the PDFium cases' because real pages are mostly text, and a standard font PDFium draws from its own fonts differs from a system font by a few percent of pixels whatever the importer does; the floor (group `pdfjs` in the same `pdfium/pdfium-floors.json`) is what stops it from falling, and the failures that are not font differences are the useful ones to read.

## The showcase harness

`src/harness/PeachPDF.TestHarness` is a small runnable app that renders a gallery of feature showcases. It serves two purposes: it generates the PDFs behind the [Feature Showcase](showcase.html) on the documentation site, and it's a place to *visually* exercise a new capability. CI builds it on every source change so a break is caught before release day, not on it.

This matters because automated assertions alone have real blind spots. Several genuine rendering bugs — a paint-order regression, a broken soft mask, a gradient `spread-method` that was silently a no-op at render time — were caught only by looking at a showcase render, not by the token-level tests that were passing at the time.

### Rendering the showcases through the SVG backend

`--svg` makes the harness render every HTML showcase a second time, through `PeachBrackets` onto the `SvgCanvas` of [PeachDrawing.Svg](peachdrawing-svg.md) instead of onto a PDF page, writing `<slug>.svg` beside the PDF, as one continuous sheet cut to the content rather than a stack of paper pages (the harness makes the sheet endless, turns off forced page breaks and named pages, and measures where the content ends); `--svg-text` writes selectable `<text>` with embedded subset fonts instead of glyph outlines. It is the same engine, layout and paint code that produce the PDF, so the result is a direct, whole-document look at what the SVG backend does - the site's showcase cards link it as *View SVG*. A showcase the SVG backend cannot render is reported and skipped; it never fails the run. The unit tests of the backend itself are in `src/tests/PeachDrawing.Svg.Tests`, and `src/examples/PeachDrawing.Svg.Example` is a small runnable sample.

### Checking that a refactor did not change the output

A change that must not alter what any document renders to (restructuring how the engine builds its trees, say) is checked against the showcases byte for byte. `tools/showcase-hashes.py <dir>` prints a SHA-256 for every PDF the harness wrote into `<dir>`, with the parts that differ from run to run blanked (dates, document ids, annotation names, font subset tags; an encrypted file is compared by size only). Render the showcases before and after the change, hash both directories and `diff` the two lists: an empty diff means the output is identical. It is a development check, not a CI gate.

### Round-tripping the showcases through the PDF importer

The showcase PDFs double as a corpus for the [PDF importer](peachdrawing-pdf.md#drawing-a-page-of-an-existing-pdf). `--import-roundtrip <showcaseDir> <roundtripDir>` opens every PDF in a showcase output directory with `PdfPageSource`, paints each page onto a new document and saves it under the same name, writing a `report.txt` that names the features the importer could not draw for each file. `src/harness/PeachPDF.TestHarness/compare-roundtrip.py` then rasterizes each original and its round trip with both MuPDF and PDFium and lists the pages whose pixels differ by more than a threshold in either renderer, optionally with side-by-side images. It is a development tool, not a CI gate: it needs Python with `pymupdf`, `pypdfium2`, `pillow` and `numpy`, and is run after a change to the importer.

## Benchmarks

`src/harness/PeachDrawing.Text.Benchmarks` is a [BenchmarkDotNet](https://benchmarkdotnet.org/) project for measuring the font and text engine's hot paths and catching performance regressions. Today it covers TrueType and CFF hinting: a cold benchmark that loads every glyph of a bundled font at several sizes into an empty cache (with allocations reported), and a hot benchmark that looks glyphs up in a warm cache from one, four and eight threads at once. It reads the engine only through the public API, like the engine's tests, and isn't part of the per-PR gate or any CI job; it's run deliberately when a change is expected to affect performance. Run it from `src/`, in Release, with nothing else building or testing on the machine:

```
dotnet run -c Release --project harness/PeachDrawing.Text.Benchmarks -- --filter "*HintingCold*"
dotnet run -c Release --project harness/PeachDrawing.Text.Benchmarks -- --filter "*HintingHot*"
```

The same project also times the per-character lookups and whole-paragraph analysis the layout engine makes (`*Lookup*`: glyph mapping, script and bidi class; `*Paragraph*`: bidi analysis, line-break opportunities, grapheme and word boundaries, each over ASCII, typographic Latin and mixed-script text), and `-- --cold-start` prints the first-use cost of the system-font scan and each Unicode table in a fresh process, which a steady-state benchmark hides. `src/harness/PeachDrawing.Benchmarks` does the same for the CPU rasterizer, again through the public API only: `*Fill*` covers solid, gradient, path, clipped and image fills, and `*Filter*` covers blur, shadow, color matrix, morphology and turbulence.

```
dotnet run -c Release --project harness/PeachDrawing.Benchmarks -- --filter "*Fill*"
dotnet run -c Release --project harness/PeachDrawing.Benchmarks -- --filter "*Filter*"
```

`src/harness/PeachBrackets.Benchmarks` measures style resolution: how long the cascade takes and how much it allocates, on generated documents of a few thousand to twenty thousand elements (one with many varied rules, one with a few kinds of element repeated, like a report). It loads each document through the public `HtmlDocument` API onto `PeachDrawing`'s bitmap context and times the engine's own `css.cascade` span, comparing the string-keyed rule index it replaced with the indexed rule set. `--quick` is a shorter, interleaved comparison for a machine that is not quiet (the least of nine runs, and a check that both variants lay out the same pages); the BenchmarkDotNet run is `--filter "*StyleResolution*"`. The same program times `querySelectorAll` against walking the box tree and asking the matcher about each element:

```
dotnet run -c Release --project harness/PeachBrackets.Benchmarks -- --quick
dotnet run -c Release --project harness/PeachBrackets.Benchmarks -- --filter "*StyleResolution*"
```

For timing whole-document rendering, the [showcase harness](#the-showcase-harness) has a `--benchmark` mode that times and measures the allocations of each showcase's render as a PDF, and a `--raster-benchmark` mode that renders each showcase onto the CPU rasterizer instead, which is where the rasterizer's own kernels show up. `--benchmark-filter <slug,slug>` limits either mode to named showcases, and `--benchmark-json <file>` writes the results so a run on one build can be compared with a run on another.

## See also

- [Architecture](architecture.md) — what each of these tests is verifying: the HTML → DOM → CSS → layout → paint → PDF pipeline.
- [CONTRIBUTING.md](https://github.com/jhaygood86/PeachPDF/blob/main/CONTRIBUTING.md) — exact local commands, testing conventions (layout-property assertions, `Canvas` recording mocks), and how to reproduce the coverage gate locally.
