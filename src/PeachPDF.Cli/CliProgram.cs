using PeachPDF;

namespace PeachPDF.Cli;

/// <summary>
/// The CLI entry point: parses the command line, dispatches the informational actions
/// (<c>--help</c>/<c>--version</c>/<c>--show-license</c>/<c>--credits</c>), reports parse errors, and
/// otherwise renders the inputs via <see cref="CliRunner"/>.
/// </summary>
internal static class CliProgram
{
    public static async Task<int> MainAsync(string[] args)
    {
        var options = ArgumentParser.Parse(args);

        switch (options.Action)
        {
            case CliAction.Help:
                Console.WriteLine(HelpText);
                return 0;
            case CliAction.Version:
                Console.WriteLine(PeachPdfProductInfo.Generator);
                return 0;
            case CliAction.ShowLicense:
                Console.WriteLine(LicenseInfo.License);
                return 0;
            case CliAction.Credits:
                Console.WriteLine(LicenseInfo.Credits);
                return 0;
        }

        if (options.Errors.Count > 0)
        {
            foreach (var error in options.Errors)
            {
                await Console.Error.WriteLineAsync($"error: {error}");
            }

            await Console.Error.WriteLineAsync("Try 'peachpdf --help' for usage information.");
            return 1;
        }

        return await CliRunner.RunAsync(options);
    }

    private const string HelpText =
        """
        peachpdf - render HTML to PDF (PeachPDF)

        Usage:
          peachpdf [OPTIONS] FILES... [-o OUTPUT.pdf]

        FILES are HTML files, HTTP(S) URLs, MHTML (.mht/.mhtml) archives, or '-' for
        standard input. Multiple inputs are combined into a single PDF. If -o is
        omitted the output is the first input's name with a .pdf extension; '-o -'
        writes the PDF to standard output.

        General:
          -h, --help                 Show this help and exit.
              --version              Show version information and exit.
              --show-license         Show the license and exit.
              --credits              Show the license and third-party acknowledgements.
          -v, --verbose              Log informative messages to stderr.
              --debug                Log debug messages to stderr.
              --log=FILE             Append log messages to FILE.

        Input:
          -l, --input-list=FILE      Read a newline-separated list of inputs from FILE.
              --baseurl=URL          Base URL for resolving relative resources.
              --no-network           Disable network (HTTP) resource access.
              --no-local-files       Disable local file resource access.

        CSS:
          -s, --style=FILE           Apply a user style sheet (repeatable, last wins).
              --animation-progress=P Render CSS animations as one frame: start, end, or a
                                     number from 0 to 1 (a point in each animation's own
                                     run). Default: animations are not applied.
              --no-default-style     Ignore the default (user-agent) style sheet.
              --no-author-style      Ignore the document's own style sheets.
              --tex-math             Turn LaTeX math (\(...\), \[...\], $$...$$, $...$ and class="math" elements) into MathML.
              --enable-scripting     Run the document's JavaScript while it loads (off by default).
              --max-passes=N         How many times a script may change the laid-out document
                                     and have it laid out again (default 16; 0 = no limit).
              --script=FILE          Run a JavaScript file in the document before its own scripts
                                     (repeatable). Runs even without --enable-scripting, and then
                                     the document's own scripts stay off. console and Log output
                                     goes to the log (stderr with --verbose, --debug or --log).
              --document-mode=MODE   Lay the HTML out in this mode: auto (from the DOCTYPE, as
                                     a browser does; the default), no-quirks, limited-quirks
                                     or quirks.
              --document-syntax=SYN  Parse the HTML as: auto (a .xhtml/.xht file or an
                                     application/xhtml+xml response is XHTML; the default),
                                     html, or xml (XHTML, which must be well-formed).
              --page-size=SIZE       Page size (e.g. A4, letter, "210mm 297mm").
              --page-margin=MARGIN   Page margin (1-4 CSS lengths, e.g. 20mm).

        PDF output:
          -o, --output=FILE          Output PDF file ('-' for standard output).
              --pdf-title=TITLE      Set the PDF title.
              --pdf-author=AUTHOR    Set the PDF author.
              --pdf-subject=SUBJECT  Set the PDF subject.
              --pdf-keywords=WORDS   Set the PDF keywords.
              --pdf-creator=CREATOR  Set the PDF creator.
              --pdf-lang=LANG        Set the PDF language (/Lang).
              --pdfa=LEVEL           Produce PDF/A: 1a, 1b, 2a, 2b, 2u, 3a, 3b or 3u.
              --pdfua=PART           Produce PDF/UA (accessible): 1 or 2. Needs a title,
                                     a language and a creation date.
              --pdf-creation-date=DATE
                                     Set the PDF creation date (ISO 8601). PDF/A needs
                                     one: else the document's own date is used.
              --attach=FILE          Embed a file (PDF/A-3 or no PDF/A). Optional settings
                                     after the name: FILE;mime=TYPE;rel=RELATIONSHIP.
                                     Repeatable.
              --facturx-xml=FILE     Make a ZUGFeRD/Factur-X e-invoice by embedding this
                                     invoice XML (requires --pdfa=3a, 3b or 3u).
              --facturx-profile=NAME Set the e-invoice profile instead of reading it from
                                     the XML: minimum, basic-wl, basic, en16931,
                                     extended or xrechnung.
              --user-password=PASS   Encrypt the PDF (AES-256): the password that opens it.
              --owner-password=PASS  Password that lifts the --permissions restrictions.
                                     Without one, the restrictions can never be lifted.
              --user-password-file=FILE, --owner-password-file=FILE
                                     Read the password from a file (keeps it out of the
                                     process list and shell history).
              --user-password-env=VAR, --owner-password-env=VAR
                                     Read the password from an environment variable.
              --permissions=LIST     What a reader may do without the owner password; a
                                     comma-separated list of: print, print-low, copy,
                                     modify, annotate, fill-forms, accessibility,
                                     assemble, or the shorthands read-only, all, none.
                                     Default: all.
              --no-encrypt-metadata  Leave the XMP metadata unencrypted.
              --sign-cert=FILE       Sign the PDF with the certificate and key in a PKCS#12
                                     (.pfx/.p12) file.
              --sign-password=PASS, --sign-password-file=FILE, --sign-password-env=VAR
                                     The certificate file's password.
              --sign-format=NAME     pkcs7 (default) or cades (the PAdES baseline form).
              --timestamp-url=URL    Timestamp the signature with an RFC 3161 authority.
              --sign-name=TEXT, --sign-reason=TEXT, --sign-location=TEXT, --sign-contact=TEXT
                                     Details a reader shows for the signature.
              --sign-box=PAGE,X,Y,W,H
                                     Draw a visible signature: a page from 1, then a
                                     rectangle in points from the top-left corner.
                                     Default: an invisible signature.
              --tagged-pdf           Emit a tagged (PDF/UA) structure tree.
              --snap-box-decorations-to-css-pixels
                                     Snap box backgrounds and borders to whole CSS pixels,
                                     like a browser.
              --snap-border-widths-to-css-pixels
                                     Snap border widths to whole CSS pixels, like a
                                     browser (changes box sizes).
              --interactive-pdf-forms
                                     Emit fillable AcroForm fields for form elements.
              --no-compress          Do not compress PDF content streams.
              --linearize            Write a linearized ("fast web view") PDF, so a viewer
                                     can show the first page before the whole file arrives.
              --brotli               With PDF 2.0, compress streams with Brotli (smaller,
                                     but Chrome, Edge and Acrobat show them blank).
              --pdf-version=VER      PDF version to write: 1.7 or 2.0.
              --jxl-passthrough      Experimental: with PDF 2.0, embed opaque JPEG XL
                                     images as-is (no reader supports them yet).
              --raster-dpi=DPI       Resolution, in pixels per inch of paper (72-1200,
                                     default 300), of effects PeachPDF renders as bitmaps,
                                     such as CSS filter: blur(). Higher is sharper and
                                     larger; the printed size never changes.
              --flatten-transparency
                                     Under PDF/A-1 or PDF/X-1a/X-3, render what needs
                                     transparency as opaque bitmaps instead of failing.
              --no-raster-antialiasing
                                     Do not anti-alias bitmaps PeachPDF renders itself
                                     (see --raster-dpi); hard edges instead of smoothed.

        Network (HTTP inputs and resources):
              --http-timeout=SEC     HTTP request timeout in seconds.
              --http-header=HEADER   Add a request header "Name: value" (repeatable).
              --user-agent=UA        Set the User-Agent header.
              --auth-user=USER       HTTP basic-auth user name.
              --auth-password=PASS   HTTP basic-auth password.
              --http-proxy=PROXY     HTTP proxy server.
              --insecure             Disable TLS certificate verification.
        """;
}
