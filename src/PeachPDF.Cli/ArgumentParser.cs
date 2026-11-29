using System.Globalization;
using PeachPDF;

namespace PeachPDF.Cli;

/// <summary>
/// Parses the command line into <see cref="CliOptions"/>. Grammar: long options accept
/// <c>--name=value</c> or <c>--name value</c>; short options (<c>-o</c>/<c>-s</c>/<c>-l</c>)
/// take their value as the next argument; boolean shorts (<c>-v</c>/<c>-h</c>) take none; a lone
/// <c>-</c> is the stdin/stdout sentinel; anything else beginning with <c>-</c> is an unknown option.
/// The parser recognizes only the supported options — any other flag is an error (the CLI implements
/// only the options that map cleanly onto PeachPDF).
/// </summary>
internal static class ArgumentParser
{
    public static CliOptions Parse(string[] args) => new Worker(args).Run();

    /// <summary>
    /// Carries the parse state (the argument array and current index) so value-consuming helpers can
    /// advance the cursor via a field rather than a <c>ref</c> parameter (which a local function or
    /// lambda cannot capture).
    /// </summary>
    private sealed class Worker(string[] args)
    {
        private readonly CliOptions _options = new();
        private int _index;

        public CliOptions Run()
        {
            for (_index = 0; _index < args.Length; _index++)
            {
                var arg = args[_index];
                if (arg.Length == 0)
                {
                    continue;
                }

                if (arg == "-")
                {
                    _options.Inputs.Add(new CliInput(CliInputKind.Stdin, "-"));
                }
                else if (arg.StartsWith("--", StringComparison.Ordinal))
                {
                    ParseLongOption(arg);
                }
                else if (arg[0] == '-')
                {
                    ParseShortOption(arg);
                }
                else
                {
                    _options.Inputs.Add(ClassifyInput(arg));
                }
            }

            PostProcess(_options);
            return _options;
        }

        /// <summary>Returns the value for the current long option, consuming the next argument if needed.</summary>
        private string? RequireValue(string name, string? inlineValue)
        {
            if (inlineValue is not null)
            {
                return inlineValue;
            }

            if (_index + 1 < args.Length)
            {
                _index++;
                return args[_index];
            }

            _options.Errors.Add($"option --{name} requires a value");
            return null;
        }

        /// <summary>Returns the value for the current short option, consuming the next argument.</summary>
        private string? ShortValue(string flag)
        {
            if (_index + 1 < args.Length)
            {
                _index++;
                return args[_index];
            }

            _options.Errors.Add($"option {flag} requires a value");
            return null;
        }

        private void ParseLongOption(string arg)
        {
            string name;
            string? inlineValue;
            var eq = arg.IndexOf('=');
            if (eq >= 0)
            {
                name = arg[2..eq];
                inlineValue = arg[(eq + 1)..];
            }
            else
            {
                name = arg[2..];
                inlineValue = null;
            }

            switch (name)
            {
                case "help": _options.Action = CliAction.Help; break;
                case "version": _options.Action = CliAction.Version; break;
                case "show-license": _options.Action = CliAction.ShowLicense; break;
                case "credits": _options.Action = CliAction.Credits; break;

                case "output": SetOutput(_options, RequireValue(name, inlineValue)); break;
                case "input-list": ReadInputList(_options, RequireValue(name, inlineValue)); break;
                case "baseurl": _options.BaseUrl = RequireValue(name, inlineValue) ?? _options.BaseUrl; break;
                case "style": AddStyle(_options, RequireValue(name, inlineValue)); break;
                case "no-default-style": _options.NoDefaultStyle = true; break;
                case "no-author-style": _options.NoAuthorStyle = true; break;
                case "tex-math": _options.TexMath = true; break;
                case "enable-scripting": _options.EnableScripting = true; break;
                case "max-passes":
                    if (RequireValue(name, inlineValue) is { } passes)
                    {
                        if (int.TryParse(passes, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count))
                            _options.MaxPasses = count;
                        else
                            _options.Errors.Add($"invalid --max-passes value '{passes}' (expected a whole number of 0 or more)");
                    }

                    break;
                case "script":
                    if (RequireValue(name, inlineValue) is { } scriptFile)
                        _options.UserScripts.Add(scriptFile);
                    break;
                case "document-mode": ParseDocumentMode(_options, RequireValue(name, inlineValue)); break;
                case "document-syntax": ParseDocumentSyntax(_options, RequireValue(name, inlineValue)); break;
                case "animation-progress": SetAnimationProgress(_options, RequireValue(name, inlineValue)); break;
                case "page-size": ParsePageSize(_options, RequireValue(name, inlineValue)); break;
                case "page-margin": ParsePageMargin(_options, RequireValue(name, inlineValue)); break;

                case "no-compress": _options.NoCompress = true; break;
                case "linearize": _options.Linearize = true; break;
                case "brotli": _options.Brotli = true; break;
                case "jxl-passthrough": _options.JxlPassthrough = true; break;
                case "pdf-version": ParsePdfVersion(_options, RequireValue(name, inlineValue)); break;
                case "raster-dpi": SetRasterDpi(_options, RequireValue(name, inlineValue)); break;
                case "flatten-transparency": _options.FlattenTransparency = true; break;
                case "no-raster-antialiasing": _options.NoRasterAntiAliasing = true; break;
                case "tagged-pdf": _options.TaggedPdf = true; break;
                case "snap-box-decorations-to-css-pixels": _options.SnapBoxDecorationsToCssPixels = true; break;
                case "snap-border-widths-to-css-pixels": _options.SnapBorderWidthsToCssPixels = true; break;
                case "interactive-pdf-forms": _options.InteractivePdfForms = true; break;
                case "pdf-title": _options.PdfTitle = RequireValue(name, inlineValue) ?? _options.PdfTitle; break;
                case "pdf-author": _options.PdfAuthor = RequireValue(name, inlineValue) ?? _options.PdfAuthor; break;
                case "pdf-subject": _options.PdfSubject = RequireValue(name, inlineValue) ?? _options.PdfSubject; break;
                case "pdf-keywords": _options.PdfKeywords = RequireValue(name, inlineValue) ?? _options.PdfKeywords; break;
                case "pdf-creator": _options.PdfCreator = RequireValue(name, inlineValue) ?? _options.PdfCreator; break;
                case "pdf-lang": _options.PdfLang = RequireValue(name, inlineValue) ?? _options.PdfLang; break;
                case "pdfa": ParsePdfA(_options, RequireValue(name, inlineValue)); break;
                case "pdfua": ParsePdfUA(_options, RequireValue(name, inlineValue)); break;
                case "pdf-creation-date": ParseCreationDate(_options, RequireValue(name, inlineValue)); break;
                case "attach": AddAttachment(_options, RequireValue(name, inlineValue)); break;
                case "facturx-xml": _options.FacturXXmlPath = RequireValue(name, inlineValue) ?? _options.FacturXXmlPath; break;
                case "facturx-profile": ParseFacturXProfile(_options, RequireValue(name, inlineValue)); break;
                case "user-password": _options.UserPassword = RequireValue(name, inlineValue) ?? _options.UserPassword; break;
                case "owner-password": _options.OwnerPassword = RequireValue(name, inlineValue) ?? _options.OwnerPassword; break;
                case "user-password-file": _options.UserPassword = ReadPasswordFile(_options, name, RequireValue(name, inlineValue)) ?? _options.UserPassword; break;
                case "owner-password-file": _options.OwnerPassword = ReadPasswordFile(_options, name, RequireValue(name, inlineValue)) ?? _options.OwnerPassword; break;
                case "user-password-env": _options.UserPassword = ReadPasswordEnvironment(_options, name, RequireValue(name, inlineValue)) ?? _options.UserPassword; break;
                case "owner-password-env": _options.OwnerPassword = ReadPasswordEnvironment(_options, name, RequireValue(name, inlineValue)) ?? _options.OwnerPassword; break;
                case "permissions": ParsePermissions(_options, RequireValue(name, inlineValue)); break;
                case "no-encrypt-metadata": _options.NoEncryptMetadata = true; break;
                case "sign-cert": _options.SignCertificatePath = RequireValue(name, inlineValue) ?? _options.SignCertificatePath; break;
                case "sign-password": _options.SignPassword = RequireValue(name, inlineValue) ?? _options.SignPassword; break;
                case "sign-password-file": _options.SignPassword = ReadPasswordFile(_options, name, RequireValue(name, inlineValue)) ?? _options.SignPassword; break;
                case "sign-password-env": _options.SignPassword = ReadPasswordEnvironment(_options, name, RequireValue(name, inlineValue)) ?? _options.SignPassword; break;
                case "sign-format": ParseSignFormat(_options, RequireValue(name, inlineValue)); break;
                case "timestamp-url": ParseTimestampUrl(_options, RequireValue(name, inlineValue)); break;
                case "sign-name": _options.SignName = RequireValue(name, inlineValue) ?? _options.SignName; break;
                case "sign-reason": _options.SignReason = RequireValue(name, inlineValue) ?? _options.SignReason; break;
                case "sign-location": _options.SignLocation = RequireValue(name, inlineValue) ?? _options.SignLocation; break;
                case "sign-contact": _options.SignContact = RequireValue(name, inlineValue) ?? _options.SignContact; break;
                case "sign-box": ParseSignBox(_options, RequireValue(name, inlineValue)); break;

                case "http-timeout": SetTimeout(_options, RequireValue(name, inlineValue)); break;
                case "http-header": AddHeader(_options, RequireValue(name, inlineValue)); break;
                case "user-agent": _options.UserAgent = RequireValue(name, inlineValue) ?? _options.UserAgent; break;
                case "auth-user": _options.AuthUser = RequireValue(name, inlineValue) ?? _options.AuthUser; break;
                case "auth-password": _options.AuthPassword = RequireValue(name, inlineValue) ?? _options.AuthPassword; break;
                case "http-proxy": _options.HttpProxy = RequireValue(name, inlineValue) ?? _options.HttpProxy; break;
                case "insecure": _options.Insecure = true; break;
                case "no-network": _options.NoNetwork = true; break;
                case "no-local-files": _options.NoLocalFiles = true; break;

                case "verbose": _options.Verbose = true; break;
                case "debug": _options.Debug = true; break;
                case "log": _options.LogFile = RequireValue(name, inlineValue) ?? _options.LogFile; break;

                default: _options.Errors.Add($"unknown option: --{name}"); break;
            }
        }

        private void ParseShortOption(string arg)
        {
            switch (arg)
            {
                case "-o": SetOutput(_options, ShortValue(arg)); break;
                case "-s": AddStyle(_options, ShortValue(arg)); break;
                case "-l": ReadInputList(_options, ShortValue(arg)); break;
                case "-v": _options.Verbose = true; break;
                case "-h": _options.Action = CliAction.Help; break;
                default: _options.Errors.Add($"unknown option: {arg}"); break;
            }
        }
    }

    private static CliInput ClassifyInput(string value)
    {
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return new CliInput(CliInputKind.Url, value);
        }

        var ext = Path.GetExtension(value);
        if (ext.Equals(".mht", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".mhtml", StringComparison.OrdinalIgnoreCase))
        {
            return new CliInput(CliInputKind.Mhtml, value);
        }

        return new CliInput(CliInputKind.File, value);
    }

    private static void SetOutput(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        if (value == "-")
        {
            options.OutputKind = CliOutputKind.Stdout;
            options.OutputPath = null;
        }
        else
        {
            options.OutputKind = CliOutputKind.File;
            options.OutputPath = value;
        }
    }

    private static void AddStyle(CliOptions options, string? value)
    {
        if (value is not null)
        {
            options.StyleSheets.Add(value);
        }
    }

    private static void AddHeader(CliOptions options, string? value)
    {
        if (value is not null)
        {
            options.HttpHeaders.Add(value);
        }
    }

    private static void SetAnimationProgress(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        if (value.Equals("start", StringComparison.OrdinalIgnoreCase))
        {
            options.AnimationProgress = 0;
        }
        else if (value.Equals("end", StringComparison.OrdinalIgnoreCase))
        {
            options.AnimationProgress = 1;
        }
        else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var progress) && progress is >= 0 and <= 1)
        {
            options.AnimationProgress = progress;
        }
        else
        {
            options.Errors.Add($"invalid --animation-progress value '{value}' (expected start, end, or a number from 0 to 1)");
        }
    }

    private static void SetRasterDpi(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dpi) && dpi is >= 72 and <= 1200)
        {
            options.RasterDpi = dpi;
        }
        else
        {
            options.Errors.Add($"invalid --raster-dpi value '{value}' (expected a resolution from 72 to 1200 pixels per inch)");
        }
    }

    private static void SetTimeout(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
        {
            options.HttpTimeoutSeconds = seconds;
        }
        else
        {
            options.Errors.Add($"invalid --http-timeout value '{value}' (expected a positive number of seconds)");
        }
    }

    private static readonly Dictionary<string, PdfAConformance> PdfALevels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1a"] = PdfAConformance.PdfA1A,
        ["1b"] = PdfAConformance.PdfA1B,
        ["2a"] = PdfAConformance.PdfA2A,
        ["2b"] = PdfAConformance.PdfA2B,
        ["2u"] = PdfAConformance.PdfA2U,
        ["3a"] = PdfAConformance.PdfA3A,
        ["3b"] = PdfAConformance.PdfA3B,
        ["3u"] = PdfAConformance.PdfA3U,
        ["4"] = PdfAConformance.PdfA4,
        ["4e"] = PdfAConformance.PdfA4E,
        ["4f"] = PdfAConformance.PdfA4F,
    };

    private static void ParseDocumentSyntax(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        switch (value.ToLowerInvariant())
        {
            case "auto": options.DocumentSyntax = PdfDocumentSyntax.Auto; break;
            case "html": options.DocumentSyntax = PdfDocumentSyntax.Html; break;
            case "xml": options.DocumentSyntax = PdfDocumentSyntax.Xml; break;
            default: options.Errors.Add($"invalid --document-syntax value '{value}' (expected auto, html or xml)"); break;
        }
    }

    private static void ParseDocumentMode(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        switch (value.ToLowerInvariant())
        {
            case "auto": options.DocumentMode = PdfDocumentMode.Auto; break;
            case "no-quirks": options.DocumentMode = PdfDocumentMode.NoQuirks; break;
            case "limited-quirks": options.DocumentMode = PdfDocumentMode.LimitedQuirks; break;
            case "quirks": options.DocumentMode = PdfDocumentMode.Quirks; break;
            default: options.Errors.Add($"invalid --document-mode value '{value}' (expected auto, no-quirks, limited-quirks or quirks)"); break;
        }
    }

    private static void ParsePdfVersion(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        switch (value)
        {
            case "1.7": options.PdfVersion = PdfVersion.Pdf17; break;
            case "2.0": options.PdfVersion = PdfVersion.Pdf20; break;
            default: options.Errors.Add($"invalid --pdf-version value '{value}' (expected 1.7 or 2.0)"); break;
        }
    }

    private static void ParsePdfA(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        if (PdfALevels.TryGetValue(value, out var level))
        {
            options.PdfA = level;
        }
        else
        {
            options.Errors.Add($"invalid --pdfa value '{value}' (expected one of {string.Join(", ", PdfALevels.Keys)})");
        }
    }

    private static void ParsePdfUA(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        switch (value)
        {
            case "1": options.PdfUA = PdfUAConformance.UA1; break;
            case "2": options.PdfUA = PdfUAConformance.UA2; break;
            default: options.Errors.Add($"invalid --pdfua value '{value}' (expected 1 or 2)"); break;
        }
    }

    private static readonly Dictionary<string, PdfPermissions> PermissionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["none"] = PdfPermissions.None,
        ["all"] = PdfPermissions.All,
        ["read-only"] = PdfPermissions.ReadOnly,
        ["print"] = PdfPermissions.AllowPrint | PdfPermissions.AllowHighQualityPrint,
        ["print-low"] = PdfPermissions.AllowPrint,
        ["copy"] = PdfPermissions.AllowCopy,
        ["modify"] = PdfPermissions.AllowModify,
        ["annotate"] = PdfPermissions.AllowAnnotations,
        ["fill-forms"] = PdfPermissions.AllowFillForms,
        ["accessibility"] = PdfPermissions.AllowAccessibilityExtract,
        ["assemble"] = PdfPermissions.AllowAssemble,
    };

    // A comma-separated list, each name adding to what a reader may do ("none" is the empty start, so "none" alone locks everything).
    private static void ParsePermissions(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        var permissions = PdfPermissions.None;
        foreach (var name in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!PermissionNames.TryGetValue(name, out var flag))
            {
                options.Errors.Add($"invalid --permissions value '{name}' (expected a comma-separated list of {string.Join(", ", PermissionNames.Keys)})");
                return;
            }

            permissions |= flag;
        }

        options.Permissions = permissions;
    }

    private static void ParseSignFormat(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        switch (value.Replace("-", "").ToLowerInvariant())
        {
            case "pkcs7": options.SignFormat = PdfSignatureFormat.Pkcs7Detached; break;
            case "cades": case "pades": options.SignFormat = PdfSignatureFormat.CadesDetached; break;
            default: options.Errors.Add($"invalid --sign-format value '{value}' (expected pkcs7 or cades)"); break;
        }
    }

    private static void ParseTimestampUrl(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            options.TimestampUrl = uri;
        }
        else
        {
            options.Errors.Add($"invalid --timestamp-url value '{value}' (expected an http or https address)");
        }
    }

    // PAGE,X,Y,WIDTH,HEIGHT in points from the page's top-left corner.
    private static void ParseSignBox(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        var parts = value.Split(',');
        var numbers = new double[4];
        var page = 0;
        var valid = parts.Length == 5 && int.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out page) && page >= 1;
        for (var i = 0; valid && i < 4; i++)
        {
            valid = double.TryParse(parts[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out numbers[i]) && double.IsFinite(numbers[i]);
        }

        if (!valid || numbers[2] <= 0 || numbers[3] <= 0)
        {
            options.Errors.Add($"invalid --sign-box value '{value}' (expected PAGE,X,Y,WIDTH,HEIGHT: a page from 1, then points from the top-left corner)");
            return;
        }

        options.SignBox = new PdfSignatureBox { PageNumber = page, X = numbers[0], Y = numbers[1], Width = numbers[2], Height = numbers[3] };
    }

    // A password file holds just the password; the line ending an editor adds is not part of it.
    private static string? ReadPasswordFile(CliOptions options, string option, string? path)
    {
        if (path is null)
        {
            return null;
        }

        try
        {
            return File.ReadAllText(path).TrimEnd('\r', '\n');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            options.Errors.Add($"cannot read --{option} '{path}': {ex.Message}");
            return null;
        }
    }

    private static string? ReadPasswordEnvironment(CliOptions options, string option, string? variable)
    {
        if (variable is null)
        {
            return null;
        }

        var value = Environment.GetEnvironmentVariable(variable);
        if (value is null)
        {
            options.Errors.Add($"--{option} names the environment variable '{variable}', which is not set");
        }

        return value;
    }

    private static void ParseCreationDate(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        // A date without an offset means UTC, so the same command line gives the same file on every machine.
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
        {
            options.PdfCreationDate = date;
        }
        else
        {
            options.Errors.Add($"invalid --pdf-creation-date value '{value}' (expected an ISO 8601 date or date-time, e.g. 2026-09-21T10:30:00Z)");
        }
    }

    private static readonly Dictionary<string, PdfAttachmentRelationship> AttachmentRelationships = new(StringComparer.OrdinalIgnoreCase)
    {
        ["source"] = PdfAttachmentRelationship.Source,
        ["data"] = PdfAttachmentRelationship.Data,
        ["alternative"] = PdfAttachmentRelationship.Alternative,
        ["supplement"] = PdfAttachmentRelationship.Supplement,
        ["unspecified"] = PdfAttachmentRelationship.Unspecified,
    };

    /// <summary>
    /// <c>--attach=FILE[;mime=TYPE][;rel=RELATIONSHIP]</c>: the file to embed, optionally with its MIME type
    /// and its <c>/AFRelationship</c>.
    /// </summary>
    private static void AddAttachment(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        var parts = value.Split(';');
        var path = parts[0].Trim();
        if (path.Length == 0)
        {
            options.Errors.Add("--attach needs a file (--attach=FILE[;mime=TYPE][;rel=RELATIONSHIP])");
            return;
        }

        string? mimeType = null;
        PdfAttachmentRelationship? relationship = null;

        foreach (var part in parts.Skip(1))
        {
            var separator = part.IndexOf('=');
            var key = separator < 0 ? part.Trim() : part[..separator].Trim();
            var setting = separator < 0 ? "" : part[(separator + 1)..].Trim();

            if (key.Equals("mime", StringComparison.OrdinalIgnoreCase) && setting.Contains('/'))
            {
                mimeType = setting;
            }
            else if (key.Equals("rel", StringComparison.OrdinalIgnoreCase) && AttachmentRelationships.TryGetValue(setting, out var parsed))
            {
                relationship = parsed;
            }
            else
            {
                options.Errors.Add(
                    $"invalid --attach setting '{part.Trim()}' (expected mime=TYPE/SUBTYPE or rel={string.Join("|", AttachmentRelationships.Keys)})");
                return;
            }
        }

        options.Attachments.Add(new CliAttachment(path, mimeType, relationship));
    }

    private static void ParseFacturXProfile(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        FacturXProfile? profile = value.Replace("-", "").Replace("_", "").Replace(" ", "").ToLowerInvariant() switch
        {
            "minimum" => FacturXProfile.Minimum,
            "basicwl" => FacturXProfile.BasicWl,
            "basic" => FacturXProfile.Basic,
            "en16931" => FacturXProfile.En16931,
            "extended" => FacturXProfile.Extended,
            "xrechnung" => FacturXProfile.XRechnung,
            _ => null,
        };

        if (profile is null)
        {
            options.Errors.Add($"invalid --facturx-profile value '{value}' (expected minimum, basic-wl, basic, en16931, extended or xrechnung)");
        }
        else
        {
            options.FacturXProfile = profile;
        }
    }

    private static void ReadInputList(CliOptions options, string? path)
    {
        if (path is null)
        {
            return;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            options.Errors.Add($"cannot read input list '{path}': {ex.Message}");
            return;
        }

        foreach (var line in lines)
        {
            var entry = line.Trim();
            if (entry.Length > 0)
            {
                options.Inputs.Add(ClassifyInput(entry));
            }
        }
    }

    private static void ParsePageSize(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        var tokens = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        // Pull out an orientation keyword if present, leaving 0-2 size tokens.
        var sizeTokens = new List<string>();
        foreach (var token in tokens)
        {
            if (token.Equals("portrait", StringComparison.OrdinalIgnoreCase))
            {
                options.Orientation = PageOrientation.Portrait;
            }
            else if (token.Equals("landscape", StringComparison.OrdinalIgnoreCase))
            {
                options.Orientation = PageOrientation.Landscape;
            }
            else
            {
                sizeTokens.Add(token);
            }
        }

        switch (sizeTokens.Count)
        {
            case 0:
                // Orientation only — keep the default page size.
                break;
            case 1 when TryParseNamedSize(sizeTokens[0], out var named):
                options.PageSize = named;
                options.ManualPageWidthPt = null;
                options.ManualPageHeightPt = null;
                break;
            case 1 when TryParseLength(sizeTokens[0], out var square):
                options.PageSize = PeachPDF.PageSize.Undefined;
                options.ManualPageWidthPt = square;
                options.ManualPageHeightPt = square;
                break;
            case 2 when TryParseLength(sizeTokens[0], out var width) && TryParseLength(sizeTokens[1], out var height):
                options.PageSize = PeachPDF.PageSize.Undefined;
                options.ManualPageWidthPt = width;
                options.ManualPageHeightPt = height;
                break;
            default:
                options.Errors.Add($"invalid --page-size value '{value}'");
                break;
        }
    }

    private static void ParsePageMargin(CliOptions options, string? value)
    {
        if (value is null)
        {
            return;
        }

        var tokens = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var margins = new double[tokens.Length];
        for (var k = 0; k < tokens.Length; k++)
        {
            if (!TryParseLength(tokens[k], out margins[k]))
            {
                options.Errors.Add($"invalid --page-margin value '{value}'");
                return;
            }
        }

        // CSS shorthand ordering: 1 = all; 2 = vertical horizontal; 3 = top horizontal bottom; 4 = top right bottom left.
        double top, right, bottom, left;
        switch (tokens.Length)
        {
            case 1: top = right = bottom = left = margins[0]; break;
            case 2: top = bottom = margins[0]; right = left = margins[1]; break;
            case 3: top = margins[0]; right = left = margins[1]; bottom = margins[2]; break;
            case 4: top = margins[0]; right = margins[1]; bottom = margins[2]; left = margins[3]; break;
            default:
                options.Errors.Add($"invalid --page-margin value '{value}' (expected 1 to 4 lengths)");
                return;
        }

        options.MarginTopPt = top;
        options.MarginRightPt = right;
        options.MarginBottomPt = bottom;
        options.MarginLeftPt = left;
    }

    private static bool TryParseNamedSize(string token, out PageSize size)
    {
        size = PeachPDF.PageSize.Undefined;

        // Reject all-digit tokens so Enum.TryParse doesn't interpret a bare number as an enum value.
        if (token.Length == 0 || token.All(char.IsDigit))
        {
            return false;
        }

        return Enum.TryParse(token, ignoreCase: true, out size)
               && size != PeachPDF.PageSize.Undefined
               && Enum.IsDefined(size);
    }

    /// <summary>
    /// Parses a CSS length into PDF points (1pt = 1/72in). Supported units: mm, cm, in, pt, pc, px
    /// (1px = 1/96in = 0.75pt); a bare number is treated as points.
    /// </summary>
    internal static bool TryParseLength(string token, out double points)
    {
        points = 0;
        token = token.Trim();
        if (token.Length == 0)
        {
            return false;
        }

        var split = token.Length;
        for (var k = 0; k < token.Length; k++)
        {
            var c = token[k];
            if (!(char.IsDigit(c) || c is '.' or '+' or '-'))
            {
                split = k;
                break;
            }
        }

        var numberPart = token[..split];
        var unit = token[split..].Trim().ToLowerInvariant();

        if (!double.TryParse(numberPart, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        var factor = unit switch
        {
            "" => 1.0,
            "pt" => 1.0,
            "px" => 0.75,
            "in" => 72.0,
            "pc" => 12.0,
            "mm" => 72.0 / 25.4,
            "cm" => 72.0 / 2.54,
            _ => double.NaN,
        };

        if (double.IsNaN(factor))
        {
            return false;
        }

        points = value * factor;
        return true;
    }

    private static void PostProcess(CliOptions options)
    {
        if (options.Action != CliAction.Run)
        {
            return;
        }

        if (options.Errors.Count > 0)
        {
            return;
        }

        if (options.Inputs.Count == 0)
        {
            options.Errors.Add("no input files specified");
            return;
        }

        if (options.NoNetwork && options.Inputs.Any(input => input.Kind == CliInputKind.Url))
        {
            options.Errors.Add("cannot fetch a URL input while --no-network is set");
        }

        if (options.FacturXProfile is not null && options.FacturXXmlPath is null)
        {
            options.Errors.Add("--facturx-profile has no effect without --facturx-xml");
        }

        if (options.FacturXXmlPath is not null && options.PdfA is not (PdfAConformance.PdfA3A or PdfAConformance.PdfA3B or PdfAConformance.PdfA3U))
        {
            options.Errors.Add("--facturx-xml requires a PDF/A-3 level: add --pdfa=3a (recommended), --pdfa=3b or --pdfa=3u");
        }

        if (options.WantsEncryption && options.PdfA is not null)
        {
            options.Errors.Add("PDF encryption cannot be combined with --pdfa: PDF/A documents must not be encrypted");
        }

        if (options.HasSigningDetail && !options.WantsSigning)
        {
            options.Errors.Add("the --sign-* and --timestamp-url options have no effect without --sign-cert");
        }

        if (options.WantsSigning && options.PdfA is not null && options.SignBox is not null)
        {
            options.Errors.Add("a PDF/A document cannot carry a visible signature: drop --sign-box, or drop --pdfa");
        }

        // Without an explicit -o, the output name is derived from the first input's file name, which
        // only exists for a file/MHTML input (a URL or stdin has no name to reuse).
        if (options.OutputKind == CliOutputKind.Default &&
            options.Inputs[0].Kind is not CliInputKind.File and not CliInputKind.Mhtml)
        {
            options.Errors.Add("an output file (-o) must be specified when the first input is a URL or stdin");
        }
    }
}
