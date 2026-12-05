// "Therefore those skilled at the unorthodox
// are infinite as heaven and earth,
// inexhaustible as the great rivers.
// When they come to an end,
// they begin again,
// like the days and months;
// they die and are reborn,
// like the four seasons."
// 
// - Sun Tsu,
// "The Art of War"

using MimeKit;
using PeachDrawing.Core;
using PeachPDF;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Utils;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Html.Handlers
{
    /// <summary>
    /// Handler for loading a stylesheet data.
    /// </summary>
    internal static class StylesheetLoadHandler
    {
        /// <summary>
        /// Load stylesheet string from given source (file path or uri).
        /// </summary>
        /// <param name="htmlContainer">the container of the html to handle load stylesheet for</param>
        /// <param name="src">the file path or uri to load the stylesheet from</param>
        /// <param name="importingBaseUri">
        /// When resolving a reference found inside another already-loaded stylesheet (e.g. a nested
        /// <c>@import</c> or an <c>@font-face src</c>), the resolved location of that stylesheet. Relative
        /// references in fetched CSS always resolve against the stylesheet's own URL, not the document's
        /// base — so when this is given it takes precedence over the document's &lt;base&gt;/adapter base.
        /// Null for top-level loads (a document's own &lt;link&gt;/&lt;style&gt;), which keep resolving
        /// against the document base as before.
        /// </param>
        /// <returns>
        /// The stylesheet string, and the absolute URI it was resolved/fetched from. A reference that is
        /// simply not a stylesheet — unresolvable, missing, or served with a <c>Content-Type</c> other
        /// than <c>text/css</c> — returns empty content so the rest of the document still renders.
        /// Anything else (a network loader that throws, an unreadable stream) fails the whole render
        /// through <see cref="HtmlContainerInt.RenderError"/>; this method never returns null
        /// content, even though both callers are written as if it could.
        /// </returns>
        public static async ValueTask<(string? Content, Uri? ResolvedUri)> LoadStylesheet(HtmlContainerInt htmlContainer, string src, Uri? importingBaseUri = null)
        {
            try
            {
                // Local files, data: URIs and remote resources all resolve uniformly through the network
                // loader now - a local stylesheet is served by FileUriNetworkLoader with a text/css
                // Content-Type, so it passes the same gate as a fetched one (no separate file-system path).
                var uri = CommonUtils.ResolveAgainstDocumentBase(htmlContainer, src, importingBaseUri);

                if (uri is not { IsAbsoluteUri: true })
                {
                    // An unresolvable reference (a malformed URL, or a relative one with no base address to resolve it against) is treated as "not a stylesheet" -
                    // return empty and keep rendering, matching the missing/wrong-content-type handling below.
                    return (string.Empty, null);
                }

                // style-src (style-src-elem) decides which style sheets a document may fetch.
                if (!htmlContainer.MayLoad("style-src-elem", uri))
                    return (string.Empty, null);

                var networkResponse = await AsyncGuard.Require(htmlContainer.RenderContext.GetResourceStream(uri), htmlContainer.SynchronousOnly, "load the stylesheet", uri.AbsoluteUri);

                // A style sheet of another origin that opts out of being used here (Cross-Origin-Resource-Policy) is not applied.
                if (!htmlContainer.ResourceAllowed(uri, networkResponse))
                    return (string.Empty, uri);

                Stream? stream = null;

                if (networkResponse?.ResponseHeaders?.TryGetValue("Content-Type", out var contentTypeValues) ?? false)
                {
                    var contentTypes = contentTypeValues.Select(ContentType.Parse);

                    if (contentTypes.Any(ct => ct.IsMimeType("text", "css")))
                    {
                        stream = networkResponse.ResourceStream;
                    }
                }

                if (stream is null)
                {
                    // Missing resource, or a response whose Content-Type isn't text/css: treated as "not a
                    // stylesheet" - return empty so the rest of the document still renders.
                    return (string.Empty, uri);
                }

                using var sr = new StreamReader(stream);
                return (await sr.ReadToEndAsync(), uri);
            }
            catch (Exception ex) when (ex is not SynchronousOnlyViolationException)
            {
                // A `return (null, null)` used to sit after this call, back when the throw was hidden
                // inside a method named ReportError - so the "both null on failure" half of this
                // method's own contract has never once been reachable, and both callers' null checks
                // have never once fired. Whether an *unexpected* failure here should degrade the way
                // the handled ones above deliberately do is a policy question rather than a defect in
                // this catch, so the behaviour is unchanged and only the dead statement is gone.
                throw htmlContainer.RenderError(HtmlRenderErrorType.CssParsing, "Exception in handling stylesheet source", ex);
            }
        }
    }
}