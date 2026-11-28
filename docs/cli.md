# Command-Line Tool (`peachpdf`)

`peachpdf` is a standalone command-line tool that renders HTML to PDF using the PeachPDF engine — no
.NET runtime, browser, or other external dependency required. It is compiled ahead of time
([Native AOT](https://learn.microsoft.com/dotnet/core/deploying/native-aot/)) into a single
self-contained native executable per platform.

It uses a conventional HTML-to-PDF command-line grammar. It recognizes only the options documented
below; any other flag is reported as an unknown option and the tool exits with a non-zero status.

## Installing

Download the archive for your platform from the project's
[GitHub Releases](https://github.com/jhaygood86/PeachPDF/releases) and extract the `peachpdf`
executable (`peachpdf.exe` on Windows). Prebuilt binaries are published for:

| Platform | Architecture | Asset |
|---|---|---|
| Windows | x64 | `peachpdf-<version>-win-x64.zip` |
| Windows | ARM64 | `peachpdf-<version>-win-arm64.zip` |
| Linux | x64 | `peachpdf-<version>-linux-x64.tar.gz` |
| Linux | ARM64 | `peachpdf-<version>-linux-arm64.tar.gz` |
| macOS | Apple Silicon (ARM64) | `peachpdf-<version>-osx-arm64.tar.gz` |

## Usage

```
peachpdf [OPTIONS] FILES... [-o OUTPUT.pdf]
```

`FILES` are one or more inputs — local HTML files, HTTP(S) URLs, MHTML (`.mht`/`.mhtml`) archives, or
`-` to read HTML from standard input. Multiple inputs are combined into a single PDF, in order. If
`-o` is omitted, the output is written next to the first input with a `.pdf` extension; `-o -` writes
the PDF to standard output. An explicit `-o` is required when the first input is a URL or standard
input.

### Examples

```bash
# Convert a file (writes report.pdf)
peachpdf report.html

# Convert to a named output
peachpdf doc.html -o out.pdf

# Fetch and render a web page (output is required for URL input)
peachpdf https://example.com -o example.pdf

# Read HTML from stdin, write the PDF to stdout
cat page.html | peachpdf - -o - > page.pdf

# Combine several documents into one PDF
peachpdf cover.html chapter1.html chapter2.html -o book.pdf

# Apply user style sheets, set a page size and margins, and set document metadata
peachpdf doc.html -s print.css --page-size "A4" --page-margin 20mm \
  --pdf-title "Quarterly Report" --pdf-author "Jane Doe" -o report.pdf

# Embed the data behind a report in a PDF/A-3 file
peachpdf report.html --pdfa=3b --pdf-creation-date=2026-09-21 --attach="q3-sales.csv;rel=data" -o report.pdf

# Produce an accessible PDF/UA-1 file (the page needs a <title> and a language)
peachpdf report.html --pdfua=1 --pdf-lang=en --pdf-creation-date=2026-09-21 -o report.pdf

# Make a ZUGFeRD / Factur-X e-invoice from an invoice page and its Cross Industry Invoice XML
peachpdf invoice.html --pdfa=3a --pdf-lang=en --pdf-creation-date=2026-09-21 --facturx-xml=invoice.xml -o invoice.pdf
```

## Supported options

The default page size is **US Letter** (a document's own `@page { size: … }` still overrides it), and
documents are always laid out as **print** media.

A long option takes its value as `--option=VALUE` or as the next argument (`--option VALUE`); a short option (`-o`, `-s`, `-l`) takes the next argument. The examples use the `=` form.

### General

| Option | Description |
|---|---|
| `-h`, `--help` | Show usage and exit. |
| `--version` | Show version information and exit. |
| `--show-license` | Print the license and exit. |
| `--credits` | Print the license and third-party acknowledgements and exit. |
| `-v`, `--verbose` | Log informative messages to standard error. |
| `--debug` | Log debug messages to standard error. |
| `--log=FILE` | Append log messages to `FILE`. |

### Input

| Option | Description |
|---|---|
| `-l`, `--input-list=FILE` | Read a newline-separated list of inputs from `FILE`. |
| `--baseurl=URL` | Base URL for resolving relative resource references. |
| `--no-network` | Disable network (HTTP) resource access. |
| `--no-local-files` | Disable local-file resource access, for every input kind — HTML, MHTML and URL alike. A `file:` reference in the document (image, stylesheet, `@font-face`, SVG `<image>`) resolves to nothing, and a relative reference no longer falls back to the working directory. The input document you name on the command line is still read. |

### CSS

| Option | Description |
|---|---|
| `-s`, `--style=FILE` | Apply a user style sheet. Repeatable; later sheets win. |
| `--no-default-style` | Ignore the default (user-agent) style sheet. |
| `--no-author-style` | Ignore the document's own `<style>`/`<link>` style sheets. |
| `--tex-math` | Turn LaTeX math (`\(…\)`, `\[…\]`, `$$…$$`, `$…$` and `class="math"` elements) into MathML; see [LaTeX math](supported-mathml-features.md#latex-math). |
| `--enable-scripting` | Run the document's JavaScript while it loads, with the Jint interpreter. Off by default: scripts are ignored. See [PeachBrackets.Scripting](peachbrackets-scripting.md). |
| `--max-passes=N` | How many times a script may change the laid-out document and have it laid out again (with `Prince.registerPostLayoutFunc`). Default 16; 0 means no limit. See [PeachBrackets.Scripting](peachbrackets-scripting.md#after-layout). |
| `--script=FILE` | Run a JavaScript file in the document before its own scripts (repeatable). It runs even without `--enable-scripting`; used alone, the document's own scripts stay off. `console` and `Log` output goes to the log: standard error with `--verbose`/`--debug` (warnings and errors always) and the `--log` file. |
| `--document-syntax=SYNTAX` | How the HTML is parsed: `auto` (the default: a `.xhtml` or `.xht` file, or a URL that answers `application/xhtml+xml`, is parsed as XHTML with an XML parser, anything else as HTML), `html`, or `xml` (XHTML, which must be well-formed; standard input is only XHTML with this). See [XHTML](html-css-support.md#xhtml). |
| `--document-mode=MODE` | Lay the HTML out in a document mode: `auto` (the default: the mode the DOCTYPE gives, as in a browser, so HTML with no DOCTYPE is in quirks mode), `no-quirks`, `limited-quirks` or `quirks`. `no-quirks` lays out a document with no DOCTYPE by the standards. See [Document modes](html-css-support.md#document-modes-quirks-mode). |
| `--page-size=SIZE` | Page size: a keyword (`A4`, `letter`, …), one or two lengths (`"210mm 297mm"`), optionally with `portrait`/`landscape`. |
| `--page-margin=MARGIN` | Page margin as 1–4 CSS lengths, in CSS shorthand order (e.g. `20mm`, `1cm 2cm`). |

### PDF output

| Option | Description |
|---|---|
| `-o`, `--output=FILE` | Output PDF file (`-` for standard output). |
| `--pdf-title=TITLE` | Set the PDF title (overrides the HTML `<title>`). |
| `--pdf-author=AUTHOR` | Set the PDF author. |
| `--pdf-subject=SUBJECT` | Set the PDF subject. |
| `--pdf-keywords=KEYWORDS` | Set the PDF keywords. |
| `--pdf-creator=CREATOR` | Set the PDF creator. |
| `--pdf-lang=LANG` | Set the PDF document language (the catalog `/Lang` entry), used when the document declares no language of its own (a document's own `<html lang>` takes priority). |
| `--pdfa=LEVEL` | Produce a PDF/A-conformant file: `1a`, `1b`, `2a`, `2b`, `2u`, `3a`, `3b`, `3u`, `4`, `4e` or `4f` (see [Generating PDF/A-conformant output](usage-examples.md#generating-pdfa-conformant-output)). |
| `--pdfua=PART` | Produce a PDF/UA (accessible) file: `1` (ISO 14289-1, PDF 1.7) or `2` (ISO 14289-2, PDF 2.0). Turns on tagging, gives figures alternative text and needs a document title, a language (`--pdf-lang` or `<html lang>`) and a creation date. Can be combined with `--pdfa` (`1` with `1a`, `2a`, `3a`; `2` with `4`). See [Generating PDF/UA (accessible) output](usage-examples.md#generating-pdfua-accessible-output). |
| `--pdf-creation-date=DATE` | Set the PDF creation date, as an ISO 8601 date or date-time (a value without an offset is UTC). PDF/A needs a creation date and none is made up: without this option the document's own date (`<meta name="date">`) is used, and a document with none makes `--pdfa` fail. |
| `--attach=FILE` | Embed a file in the PDF (repeatable). Needs a PDF/A-3 level or no PDF/A at all. The MIME type is guessed from the extension; give it and the relationship explicitly after the name, as `FILE;mime=TYPE;rel=RELATIONSHIP` (`rel` is `source`, `data`, `alternative`, `supplement` or `unspecified`). See [Embedding files](usage-examples.md#embedding-files-pdfa-3-attachments). |
| `--facturx-xml=FILE` | Make a ZUGFeRD / Factur-X e-invoice by embedding this Cross Industry Invoice XML file. Requires `--pdfa=3a`, `3b` or `3u`. The XML is embedded as it is - it is neither generated nor validated. See [ZUGFeRD / Factur-X e-invoices](usage-examples.md#zugferd--factur-x-e-invoices). |
| `--facturx-profile=NAME` | State the e-invoice profile (`minimum`, `basic-wl`, `basic`, `en16931`, `extended` or `xrechnung`) instead of reading it from the XML; it must agree with the XML. Only with `--facturx-xml`. |
| `--user-password=PASS` | Encrypt the PDF with AES-256 and require this password to open it. See [Encrypting and password-protecting PDF output](usage-examples.md#encrypting-and-password-protecting-pdf-output). A password on the command line is visible in the process list and the shell history; prefer the `-file` or `-env` forms for anything real. |
| `--owner-password=PASS` | The password that lifts the `--permissions` restrictions. Without one, the restrictions can never be lifted. |
| `--user-password-file=FILE`, `--owner-password-file=FILE` | Read the password from a file (its trailing line ending is dropped). |
| `--user-password-env=VAR`, `--owner-password-env=VAR` | Read the password from an environment variable; it must be set. |
| `--permissions=LIST` | What a reader allows without the owner password, as a comma-separated list of `print`, `print-low`, `copy`, `modify`, `annotate`, `fill-forms`, `accessibility` and `assemble`, or one of the shorthands `read-only`, `all` and `none`. Default `all`. Giving it encrypts the PDF even without a password. |
| `--no-encrypt-metadata` | Leave the XMP metadata stream unencrypted. |
| `--sign-cert=FILE` | Sign the PDF with the certificate and private key in a PKCS#12 (`.pfx`/`.p12`) file. See [Digitally signing PDF output](usage-examples.md#digitally-signing-pdf-output). |
| `--sign-password=PASS` | The certificate file's password. As with the encryption passwords, prefer the `--sign-password-file=FILE` or `--sign-password-env=VAR` forms. |
| `--sign-format=NAME` | `pkcs7` (default) or `cades` (the PAdES baseline form). |
| `--timestamp-url=URL` | Timestamp the signature with the RFC 3161 authority at this `http` or `https` address. |
| `--sign-name=TEXT`, `--sign-reason=TEXT`, `--sign-location=TEXT`, `--sign-contact=TEXT` | Details a reader shows for the signature. |
| `--sign-box=PAGE,X,Y,W,H` | Draw a visible signature: a page counted from 1, then a rectangle in points from the page's top-left corner. Default: an invisible signature. Not with `--pdfa`. |
| `--tagged-pdf` | Emit a tagged (PDF/UA) structure tree. |
| `--snap-box-decorations-to-css-pixels` | Snap box backgrounds, borders and outlines to whole CSS pixels, like a browser, so a 1px border covers one device pixel at 100% zoom. |
| `--snap-border-widths-to-css-pixels` | Snap length-valued border widths to whole CSS pixels, like a browser: a width between 0 and 1px becomes 1px, larger widths round down. Unlike the option above this changes box sizes. |
| `--animation-progress=P` | Render CSS animations as a single frame: `start`, `end`, or a number from 0 to 1, a point in each animation's own run. Without it animations are not applied. See [Rendering CSS animations as a still frame](usage-examples.md#rendering-css-animations-as-a-still-frame). |
| `--interactive-pdf-forms` | Emit fillable AcroForm fields for `<input>`/`<select>` elements. |
| `--no-compress` | Do not compress PDF content streams. |
| `--linearize` | Write a linearized ("fast web view") PDF, so a viewer can show the first page before the whole file has arrived. |
| `--pdf-version=VER` | PDF version to write: `2.0` (the default) or `1.7`. A `--pdfa` level that is defined against an earlier version picks that version when this option is not given. |
| `--jxl-passthrough` | Experimental. With `--pdf-version=2.0`, embed opaque, upright JPEG XL images as their original bytes (`/JXLDecode`) instead of decoding them. No published PDF filter exists for JPEG XL yet, so no PDF reader opens such a file today. |
| `--brotli` | With PDF 2.0, compress streams with Brotli instead of Flate: smaller files, but PDFium-based viewers (Chrome, Edge) and Acrobat show them blank today. Has no effect for other versions. |
| `--raster-dpi=DPI` | Resolution, in pixels per inch of paper (72 to 1200, default 300), of effects PeachPDF renders as bitmaps, such as CSS `filter: blur()`. Higher is sharper and larger; the printed size never changes. See [Rasterized effects](usage-examples.md#rasterized-effects-and-resolution). |
| `--flatten-transparency` | For a document that targets PDF/A-1 or PDF/X-1a/X-3 (which forbid transparency): render what needs it as opaque bitmaps at `--raster-dpi` instead of failing. See [Flattening transparency](usage-examples.md#flattening-transparency-for-pdfa-1-and-pdfx). |
| `--no-raster-antialiasing` | Do not anti-alias bitmaps PeachPDF renders itself (shape fills, images and text alike) — threshold every pixel to fully transparent or fully opaque instead of smoothing it. Has no effect on the PDF's own vector content. See [Turning off smoothing](usage-examples.md#turning-off-smoothing-rasterantialiasing). |

Length units accepted by `--page-size` and `--page-margin` are `mm`, `cm`, `in`, `pt`, `pc`, and `px`
(`1px = 1/96in`); a bare number is treated as points.

### Network (HTTP inputs and resources)

| Option | Description |
|---|---|
| `--http-timeout=SEC` | HTTP request timeout in seconds. |
| `--http-header="Name: value"` | Add a request header. Repeatable. |
| `--user-agent=UA` | Set the `User-Agent` header. |
| `--auth-user=USER` | HTTP basic-auth user name. |
| `--auth-password=PASS` | HTTP basic-auth password. |
| `--http-proxy=PROXY` | HTTP proxy server. |
| `--insecure` | Disable TLS certificate verification. |

## Notes

- The tool is not thread-safe internally, but each invocation is a separate process, so running
  several `peachpdf` processes concurrently is fine.
- For programmatic use inside a .NET application, use the [PeachPDF library API](usage-examples.md)
  directly instead of shelling out to the CLI.
