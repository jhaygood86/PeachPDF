using PeachDrawing.Core;
using System.Net;
using System.Net.Http;
using System.Text;
using PeachPDF;
using PeachPDF.Network;

namespace PeachPDF.Cli;

/// <summary>
/// Executes a parsed <see cref="CliOptions"/>: builds a <see cref="PdfGenerateConfig"/> and the right
/// <see cref="RNetworkLoader"/> per input, renders each input (combining multiple inputs into one PDF),
/// and writes the result to the chosen output. Returns the process exit code.
/// </summary>
internal static class CliRunner
{
    public static Task<int> RunAsync(CliOptions options)
        => RunAsync(options, Console.In, Console.OpenStandardOutput());

    internal static async Task<int> RunAsync(CliOptions options, TextReader stdin, Stream stdout)
    {
        using var logger = new CliLogger(options);
        HttpClient? httpClient = null;

        // MHTML loaders read from a source stream lazily throughout rendering, so the streams must stay
        // open until every input is rendered, then be disposed here.
        var openedStreams = new List<Stream>();

        try
        {
            if (options.Insecure)
            {
                logger.Warn("TLS certificate verification is disabled (--insecure).");
            }

            httpClient = BuildHttpClient(options);

            var generator = new PdfGenerator();
            var config = BuildConfig(options, logger);
            var cssData = await BuildCssDataAsync(generator, options);

            PeachPdfDocument? document = null;

            foreach (var input in options.Inputs)
            {
                logger.Info($"Rendering {Describe(input)}");

                var (html, loader, contentType) = await PrepareInputAsync(input, options, httpClient, stdin, openedStreams);
                config.NetworkLoader = loader;
                config.DocumentSyntax = ResolveSyntax(input, options.DocumentSyntax, contentType);

                if (document is null)
                {
                    document = await generator.GeneratePdf(html, config, cssData);
                }
                else
                {
                    await generator.AddPdfPages(document, html, config, cssData);
                }
            }

            if (document is null)
            {
                await Console.Error.WriteLineAsync("error: no input produced any output");
                return 1;
            }

            await WriteOutputAsync(document, options, stdout, logger);
            return 0;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("no creation date is available", StringComparison.Ordinal))
        {
            // The library's message names PdfDocumentMetadata.CreationDate, which a command-line user cannot set.
            await Console.Error.WriteLineAsync($"error: {ex.Message} On the command line, pass --pdf-creation-date.");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or UriFormatException or ArgumentException or InvalidOperationException)
        {
            await Console.Error.WriteLineAsync($"error: {ex.Message}");
            return 1;
        }
        catch (HtmlRenderException ex)
        {
            // Layout wraps a failure once per box it passed through; the cause is the innermost message.
            Exception cause = ex;
            while (cause.InnerException is { } inner) cause = inner;
            await Console.Error.WriteLineAsync($"error: {cause.Message}");
            return 1;
        }
        finally
        {
            foreach (var stream in openedStreams)
            {
                stream.Dispose();
            }

            httpClient?.Dispose();
        }
    }

    // Scripting is on for --enable-scripting (the document's own scripts) and for --script (the user's files, with the document's own scripts staying off unless both are given).
    private static PeachBrackets.Scripting.JintScriptHost? BuildScriptHost(CliOptions options, CliLogger? logger)
    {
        if (!options.EnableScripting && options.UserScripts.Count == 0)
            return null;

        var scriptOptions = new PeachBrackets.Scripting.JintScriptOptions
        {
            RunAuthorScripts = options.EnableScripting,
            Logger = logger is null ? null : new CliScriptLogger(logger),
        };

        foreach (var file in options.UserScripts)
            scriptOptions.UserScripts.Add(new PeachBrackets.Scripting.UserScript(file, File.ReadAllText(file)));

        return new PeachBrackets.Scripting.JintScriptHost(scriptOptions);
    }

    internal static PdfGenerateConfig BuildConfig(CliOptions options, CliLogger? logger = null)
    {
        var config = new PdfGenerateConfig
        {
            PageOrientation = options.Orientation ?? PageOrientation.Portrait,
            CompressContentStreams = !options.NoCompress,
            Linearize = options.Linearize,
            BrotliCompression = options.Brotli,
            JxlPassthrough = options.JxlPassthrough,
            EnableTaggedPdf = options.TaggedPdf,
            SnapBoxDecorationsToCssPixels = options.SnapBoxDecorationsToCssPixels,
            SnapBorderWidthsToCssPixels = options.SnapBorderWidthsToCssPixels,
            EnableInteractivePdfForms = options.InteractivePdfForms,
            IgnoreAuthorStyleSheets = options.NoAuthorStyle,
            EnableTexMath = options.TexMath,
            DocumentMode = options.DocumentMode,
            ScriptHost = BuildScriptHost(options, logger),
            MaxLayoutPasses = options.MaxPasses ?? new PdfGenerateConfig().MaxLayoutPasses,
            // Set on the config rather than on the loader, so it holds for every input kind - including
            // MHTML, which is rendered through a bare MimeKitNetworkLoader that never saw this option.
            AllowLocalFileAccess = !options.NoLocalFiles,
        };

        config.AnimationProgress = options.AnimationProgress;

        if (options.RasterDpi is { } rasterDpi)
        {
            config.RasterizationDpi = rasterDpi;
        }

        if (options.FlattenTransparency)
        {
            config.TransparencyPolicy = TransparencyPolicy.Flatten;
        }

        if (options.NoRasterAntiAliasing)
        {
            config.RasterAntiAliasing = false;
        }

        if (options.PageSize is { } pageSize)
        {
            config.PageSize = pageSize;
            if (pageSize == PageSize.Undefined)
            {
                config.ManualPageWidth = options.ManualPageWidthPt ?? 0;
                config.ManualPageHeight = options.ManualPageHeightPt ?? 0;
            }
        }
        else
        {
            // Default when none is given; a document's own @page { size } still overrides it.
            config.PageSize = PageSize.Letter;
        }

        if (options.MarginTopPt is { } top) config.MarginTop = (int)Math.Round(top);
        if (options.MarginRightPt is { } right) config.MarginRight = (int)Math.Round(right);
        if (options.MarginBottomPt is { } bottom) config.MarginBottom = (int)Math.Round(bottom);
        if (options.MarginLeftPt is { } left) config.MarginLeft = (int)Math.Round(left);

        if (options.PdfVersion is { } pdfVersion)
        {
            config.PdfVersion = pdfVersion;
        }

        if (options.PdfA is { } pdfA)
        {
            config.PdfAConformance = pdfA;
        }

        if (options.PdfUA is { } pdfUA)
        {
            config.PdfUAConformance = pdfUA;
        }

        if (options.WantsEncryption)
        {
            config.Encryption = new PdfEncryptionOptions
            {
                UserPassword = options.UserPassword,
                OwnerPassword = options.OwnerPassword,
                Permissions = options.Permissions ?? PdfPermissions.All,
                EncryptMetadata = !options.NoEncryptMetadata,
            };
        }

        if (options.WantsSigning)
        {
            config.Signing = BuildSigning(options);
        }

        // PDF/A always writes an XMP stream, which needs a creation date - and the library throws when it
        // has none, rather than inventing one. So no date is made up here either: an explicit
        // --pdf-creation-date is used as given, otherwise the document's own date (<meta name="date">) is.
        if (options.PdfTitle is not null || options.PdfAuthor is not null || options.PdfSubject is not null ||
            options.PdfKeywords is not null || options.PdfCreator is not null ||
            options.PdfCreationDate is not null)
        {
            config.Metadata = new PdfDocumentMetadata
            {
                Title = options.PdfTitle,
                Author = options.PdfAuthor,
                Subject = options.PdfSubject,
                Keywords = options.PdfKeywords,
                Creator = options.PdfCreator,
                CreationDate = options.PdfCreationDate,
            };
        }

        foreach (var attachment in options.Attachments)
        {
            config.Attachments.Add(new PdfAttachment
            {
                FileName = Path.GetFileName(attachment.Path),
                Data = File.ReadAllBytes(attachment.Path),
                MimeType = attachment.MimeType ?? GuessMimeType(attachment.Path),
                Relationship = attachment.Relationship ?? PdfAttachmentRelationship.Unspecified,
            });
        }

        if (options.FacturXXmlPath is { } facturXXml)
        {
            config.FacturX = new FacturXOptions
            {
                Xml = File.ReadAllBytes(facturXXml),
                Profile = options.FacturXProfile,
            };
        }

        if (!string.IsNullOrEmpty(options.PdfLang))
        {
            config.DefaultLanguage = options.PdfLang;
        }

        return config;
    }

    private static readonly Dictionary<string, string> MimeTypesByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".txt"] = "text/plain",
        [".csv"] = "text/csv",
        [".xml"] = "text/xml",
        [".json"] = "application/json",
        [".html"] = "text/html",
        [".htm"] = "text/html",
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".avif"] = "image/avif",
        [".jxl"] = "image/jxl",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
        [".xls"] = "application/vnd.ms-excel",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ods"] = "application/vnd.oasis.opendocument.spreadsheet",
    };

    /// <summary>The MIME type for an attachment's file extension, or a generic binary type.</summary>
    internal static string GuessMimeType(string path) =>
        MimeTypesByExtension.TryGetValue(Path.GetExtension(path), out var mimeType) ? mimeType : "application/octet-stream";

    private static async Task<PeachPdfCssContent?> BuildCssDataAsync(PdfGenerator generator, CliOptions options)
    {
        if (options.StyleSheets.Count == 0 && !options.NoDefaultStyle)
        {
            return null;
        }

        // Start from the UA default styles (unless --no-default-style), then layer each -s sheet on top
        // so later sheets win (applied in order, last overwrites).
        var cssData = await generator.ParseStyleSheet(string.Empty, combineWithDefault: !options.NoDefaultStyle);

        foreach (var styleSheetPath in options.StyleSheets)
        {
            var css = await File.ReadAllTextAsync(styleSheetPath);
            await cssData.AddStyleSheet(css);
        }

        return cssData;
    }

    /// <summary>
    /// The syntax an input is parsed with: what <c>--document-syntax</c> says, and with <c>auto</c> XHTML for a <c>.xhtml</c> or <c>.xht</c> file
    /// and for a URL that answered <c>application/xhtml+xml</c> (a browser decides from the type alone, so the extension of a URL does not count).
    /// </summary>
    internal static PdfDocumentSyntax ResolveSyntax(CliInput input, PdfDocumentSyntax requested, string? contentType)
    {
        if (requested != PdfDocumentSyntax.Auto)
        {
            return requested;
        }

        var isXhtml = input.Kind switch
        {
            CliInputKind.File => Path.GetExtension(input.Value) is { } extension
                && (extension.Equals(".xhtml", StringComparison.OrdinalIgnoreCase) || extension.Equals(".xht", StringComparison.OrdinalIgnoreCase)),
            CliInputKind.Url => contentType is not null
                && contentType.Split(';')[0].Trim().Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };

        return isXhtml ? PdfDocumentSyntax.Xml : PdfDocumentSyntax.Html;
    }

    private static async Task<(string? Html, RNetworkLoader Loader, string? ContentType)> PrepareInputAsync(
        CliInput input, CliOptions options, HttpClient? httpClient, TextReader stdin, List<Stream> openedStreams)
    {
        if (input.Kind == CliInputKind.Mhtml)
        {
            // MHTML archives are self-contained; the loader supplies both the document and its resources.
            // The stream is owned by the caller and disposed once rendering completes (see RunAsync).
            var stream = File.OpenRead(input.Value);
            openedStreams.Add(stream);
            return (null, new MimeKitNetworkLoader(stream), null);
        }

        var baseUri = options.BaseUrl is not null ? ResolveBaseUri(options.BaseUrl) : DefaultBaseFor(input);

        string? contentType = null;
        string html;

        switch (input.Kind)
        {
            case CliInputKind.File:
                html = await File.ReadAllTextAsync(input.Value);
                break;
            case CliInputKind.Url:
                (html, contentType) = await FetchUrlAsync(input.Value, httpClient);
                break;
            case CliInputKind.Stdin:
                html = await stdin.ReadToEndAsync();
                break;
            default:
                throw new InvalidOperationException($"unsupported input kind {input.Kind}");
        }

        var loader = new CliNetworkLoader(baseUri, options.NoNetwork ? null : httpClient);
        return (html, loader, contentType);
    }

    private static async Task<(string Html, string? ContentType)> FetchUrlAsync(string url, HttpClient? httpClient)
    {
        if (httpClient is null)
        {
            throw new InvalidOperationException($"cannot fetch '{url}' because network access is disabled");
        }

        using var response = await httpClient.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadAsStringAsync(), response.Content.Headers.ContentType?.MediaType);
    }

    internal static Uri DefaultBaseFor(CliInput input) => input.Kind switch
    {
        CliInputKind.File => new Uri(Path.GetFullPath(input.Value)),
        CliInputKind.Url => new Uri(input.Value),
        _ => new Uri(EnsureTrailingSeparator(Directory.GetCurrentDirectory())),
    };

    internal static Uri ResolveBaseUri(string baseUrl)
    {
        var absolute = Uri.TryCreate(baseUrl, UriKind.Absolute, out var parsed) ? parsed : null;

        // An explicit http(s) base is used verbatim. Everything else - a bare local path (which, on
        // Unix, Uri parses as a schemeless file URI) or an explicit file: URL - is routed through the
        // local-path branch so a directory base gets a trailing separator; without it, resolving a
        // relative reference would drop the directory's own last segment (RFC 3986).
        if (absolute is { Scheme: "http" or "https" })
        {
            return absolute;
        }

        var path = absolute is { Scheme: "file" } ? absolute.LocalPath : baseUrl;
        var fullPath = Path.GetFullPath(path);
        if (Directory.Exists(fullPath))
        {
            fullPath = EnsureTrailingSeparator(fullPath);
        }

        return new Uri(fullPath);
    }

    private static PdfSigningOptions BuildSigning(CliOptions options)
    {
        System.Security.Cryptography.X509Certificates.X509Certificate2 certificate;
        try
        {
            certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(options.SignCertificatePath!, options.SignPassword);
        }
        catch (Exception ex) when (ex is IOException or System.Security.Cryptography.CryptographicException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"cannot read the --sign-cert file '{options.SignCertificatePath}' (check the path and the password): {ex.Message}", ex);
        }

        return new PdfSigningOptions
        {
            Certificate = certificate,
            Format = options.SignFormat ?? PdfSignatureFormat.Pkcs7Detached,
            TimestampAuthority = options.TimestampUrl,
            TimestampClient = options.TimestampUrl is null ? null : BuildHttpClient(options) ?? new HttpClient(),
            Box = options.SignBox,
            SignerName = options.SignName,
            Reason = options.SignReason,
            Location = options.SignLocation,
            ContactInfo = options.SignContact,
        };
    }

    private static async Task WriteOutputAsync(PeachPdfDocument document, CliOptions options, Stream stdout, CliLogger logger)
    {
        if (options.OutputKind == CliOutputKind.Stdout)
        {
            using var buffer = new MemoryStream();
            await document.SaveAsync(buffer);
            buffer.Position = 0;
            await buffer.CopyToAsync(stdout);
            await stdout.FlushAsync();
            logger.Info($"Wrote PDF to standard output ({document.PageCount} page(s)).");
            return;
        }

        var outputPath = options.OutputKind == CliOutputKind.File
            ? options.OutputPath!
            : Path.ChangeExtension(options.Inputs[0].Value, ".pdf");

        await using var file = File.Create(outputPath);
        await document.SaveAsync(file);
        logger.Info($"Wrote {outputPath} ({document.PageCount} page(s)).");
    }

    internal static HttpClient? BuildHttpClient(CliOptions options)
    {
        if (options.NoNetwork)
        {
            return null;
        }

        var handler = new HttpClientHandler();

        if (!string.IsNullOrEmpty(options.HttpProxy))
        {
            handler.Proxy = new WebProxy(options.HttpProxy);
            handler.UseProxy = true;
        }

        if (options.Insecure)
        {
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
        }

        var client = new HttpClient(handler);

        if (options.HttpTimeoutSeconds is { } seconds)
        {
            client.Timeout = TimeSpan.FromSeconds(seconds);
        }

        if (!string.IsNullOrEmpty(options.UserAgent))
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", options.UserAgent);
        }

        foreach (var header in options.HttpHeaders)
        {
            var separator = header.IndexOf(':');
            if (separator > 0)
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation(header[..separator].Trim(), header[(separator + 1)..].Trim());
            }
        }

        if (!string.IsNullOrEmpty(options.AuthUser))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{options.AuthUser}:{options.AuthPassword}"));
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"Basic {token}");
        }

        return client;
    }

    private static string EnsureTrailingSeparator(string directory)
    {
        return directory.EndsWith(Path.DirectorySeparatorChar) || directory.EndsWith(Path.AltDirectorySeparatorChar)
            ? directory
            : directory + Path.DirectorySeparatorChar;
    }

    private static string Describe(CliInput input) => input.Kind switch
    {
        CliInputKind.Stdin => "standard input",
        _ => input.Value,
    };
}
