#nullable enable

using PeachDrawing.Core;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace PeachPDF.Network
{
    /// <summary>
    /// An <see cref="RNetworkLoader"/> that fetches the root HTML document and every resource it references
    /// (stylesheets, images) over HTTP(S) using a caller-supplied <see cref="HttpClient"/>. The caller controls
    /// the <see cref="HttpClient"/>'s lifetime, so custom headers, authentication, proxies, timeouts, and
    /// <see cref="HttpMessageHandler"/> chains are all supported without any PeachPDF-specific API.
    /// </summary>
    /// <param name="httpClient">The client used to fetch the root document and all referenced resources.</param>
    /// <param name="primaryContentsUri">The URI of the root HTML document; also used as <see cref="BaseUri"/> for resolving relative references.</param>
    public class HttpClientNetworkLoader(HttpClient httpClient, Uri? primaryContentsUri) : RNetworkLoader
    {
        /// <summary>
        /// Creates a loader for the root document at <paramref name="primaryContentsUri"/>.
        /// </summary>
        /// <param name="httpClient">The client used to fetch the root document and all referenced resources.</param>
        /// <param name="primaryContentsUri">The URI of the root HTML document; also used as <see cref="BaseUri"/> for resolving relative references.</param>
        public HttpClientNetworkLoader(HttpClient httpClient, string primaryContentsUri)
            : this(httpClient, new Uri(primaryContentsUri))
        {

        }

        /// <inheritdoc/>
        public override Uri? BaseUri => primaryContentsUri;

        /// <summary>
        /// The cookies the loader sends with each request and takes from each response, with no script involved. Give it the jar a document is loaded with
        /// (<see cref="PeachBrackets.HtmlDocumentOptions.CookieJar"/>) to have the document's scripts and its resource requests share their cookies. Null (the default) leaves cookies
        /// to the <see cref="HttpClient"/>'s own handler.
        /// </summary>
        public PeachBrackets.Cookies.CookieJar? CookieJar { get; set; }

        private volatile string? _primaryContentType;

        /// <summary>The <c>Content-Type</c> the primary document was served with, once <see cref="GetPrimaryContents"/> has fetched it.</summary>
        public override string? PrimaryContentType => _primaryContentType;

        /// <inheritdoc/>
        public override async Task<string> GetPrimaryContents()
        {
            if (BaseUri is null)
            {
                throw new InvalidOperationException("Primary contents URL is not set.");
            }

            var networkResponse = await GetResourceStream(BaseUri);

            if (networkResponse?.ResourceStream is null)
            {
                throw new InvalidOperationException("Primary contents stream is null.");
            }

            if (networkResponse.ResponseHeaders is { } headers
                && headers.FirstOrDefault(h => string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)).Value is { Length: > 0 } values)
            {
                _primaryContentType = values[0];
            }

            using var streamReader = new StreamReader(networkResponse.ResourceStream);
            return await streamReader.ReadToEndAsync();
        }

        /// <inheritdoc/>
        public override async Task<RNetworkResponse?> GetResourceStream(Uri uri)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (CookieJar?.GetCookieHeader(uri) is { Length: > 0 } cookies)
                request.Headers.TryAddWithoutValidation("Cookie", cookies);

            var response = await httpClient.SendAsync(request);
            if (CookieJar is { } jar && response.Headers.TryGetValues("Set-Cookie", out var setCookies))
                jar.StoreResponseCookies(response.RequestMessage?.RequestUri ?? uri, setCookies);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var headers = response.Headers
                .Union(response.Content.Headers)
                .ToDictionary(x => x.Key, x => x.Value.ToArray());

            var stream = await response.Content.ReadAsStreamAsync();

            // HttpClient follows redirects itself; where it ended up is the request message of the response it returns.
            return new RNetworkResponse(stream, headers) { FinalAddress = FinalAddressOf(response, uri) };
        }

        private static Uri? FinalAddressOf(HttpResponseMessage response, Uri requested) =>
            response.RequestMessage?.RequestUri is { } final && final != requested ? final : null;
    }
}
