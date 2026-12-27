using System.Net;
using System.Text.RegularExpressions;
using Apps.Optimizely.Constants;
using Apps.Optimizely.Models.Dtos;
using Apps.Optimizely.Utils;
using Blackbird.Applications.Sdk.Common.Authentication;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Blackbird.Applications.Sdk.Utils.Extensions.Sdk;
using Blackbird.Applications.Sdk.Utils.RestSharp;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Polly;
using Polly.Retry;
using RestSharp;

namespace Apps.Optimizely.Api;

public class Client : BlackBirdRestClient
{
    private const int RetryCount = 3;
    private const int BaseBackoffSeconds = 2;
    private const int MaxBackoffSeconds = 30;

    private static readonly Random Jitter = new();

    private readonly AuthenticationCredentialsProvider[] _creds;
    private readonly AsyncRetryPolicy<RestResponse> _retryPolicy;
    private string? _accessToken;

    protected override JsonSerializerSettings? JsonSettings => new()
    {
        NullValueHandling = NullValueHandling.Ignore
    };

    public Client(IEnumerable<AuthenticationCredentialsProvider> creds) : base(new RestClientOptions
    {
        BaseUrl = new Uri(UrlHelper.Normalize(creds.Get(CredsNames.BaseUrl).Value)),
        MaxTimeout = 180000,
        RemoteCertificateValidationCallback = (_, _, _, _) => true
    })
    {
        _creds = creds.ToArray();
        _retryPolicy = Policy
            .HandleResult<RestResponse>(IsTransientFailure)
            .WaitAndRetryAsync(RetryCount, (retryAttempt, outcome, _) => GetRetryDelay(retryAttempt, outcome.Result),
                (_, _, _, _) => Task.CompletedTask);
    }

    public RestRequest CreateTokenRequest()
    {
        var request = BuildAuthorizationRequest();
        return request;
    }

    public virtual async Task<List<OptimizelyContentSummaryDto>> GetChildrenAsync(string rootContentId, CancellationToken cancellationToken = default)
    {
        var request = await CreateAuthenticatedRequestAsync(string.Format(ApiConstants.ContentChildrenResource, rootContentId), Method.Get, cancellationToken);
        return await ExecuteWithErrorHandling<List<OptimizelyContentSummaryDto>>(request);
    }

    public async Task<JObject> GetContentAsync(string contentId, string? locale = null, CancellationToken cancellationToken = default)
    {
        var request = await CreateAuthenticatedRequestAsync(string.Format(ApiConstants.ContentManagementResource, contentId), Method.Get, cancellationToken);
        AddLanguageHeaders(request, locale);

        return await ExecuteWithErrorHandling<JObject>(request);
    }

    public string? NormalizeAbsoluteUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        var trimmed = url.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absoluteUri) &&
            (absoluteUri.Scheme == Uri.UriSchemeHttp || absoluteUri.Scheme == Uri.UriSchemeHttps))
            return trimmed;

        var baseUrl = UrlHelper.Normalize(_creds.Get(CredsNames.BaseUrl).Value);
        var baseUri = new Uri($"{baseUrl}/");
        return new Uri(baseUri, trimmed).ToString();
    }

    public async Task<MediaDownloadResult> DownloadMediaBytesAsync(string urlOrResource, string? locale = null, CancellationToken cancellationToken = default)
    {
        var request = new RestRequest(urlOrResource, Method.Get);
        request.AddHeader("Authorization", $"Bearer {await GetAccessTokenAsync(cancellationToken)}");
        request.AddHeader("Accept", "*/*");
        AddLanguageHeaders(request, locale);

        var response = await SendWithRetryAsync(request, cancellationToken);
        var mediaType = response.ContentType?.Split(';')[0].Trim();
        if (!string.Equals(mediaType, "image/svg+xml", StringComparison.OrdinalIgnoreCase) && IsHtmlResponse(response))
            throw new PluginApplicationException(DescribeHtmlResponse(request, response));
        if (!response.IsSuccessStatusCode)
            throw ConfigureErrorException(response);

        var contentType = response.ContentType ?? GetHeaderValue(response, "Content-Type");
        var contentDisposition = GetHeaderValue(response, "Content-Disposition");
        var bytes = response.RawBytes ?? [];
        return new MediaDownloadResult(bytes, contentType, contentDisposition);
    }

    public async Task<JObject> CreateMediaMultipartAsync(
        JObject contentJson,
        byte[] fileBytes,
        string fileName,
        string fileContentType,
        string? locale = null,
        CancellationToken cancellationToken = default)
    {
        var request = await CreateMultipartMediaRequestAsync(
            string.Format(ApiConstants.ContentManagementResource, string.Empty),
            Method.Post,
            contentJson,
            fileBytes,
            fileName,
            fileContentType,
            locale,
            includeParentLocationRule: true,
            cancellationToken);

        var response = await SendWithRetryAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw ConfigureErrorException(response);

        return ParseResponse<JObject>(request, response);
    }

    public async Task PatchMediaMultipartAsync(
        string contentId,
        JObject contentJson,
        byte[] fileBytes,
        string fileName,
        string fileContentType,
        string? locale = null,
        CancellationToken cancellationToken = default)
    {
        var request = await CreateMultipartMediaRequestAsync(
            string.Format(ApiConstants.ContentManagementResource, Uri.EscapeDataString(contentId)),
            Method.Patch,
            contentJson,
            fileBytes,
            fileName,
            fileContentType,
            locale,
            includeParentLocationRule: false,
            cancellationToken);

        var response = await SendWithRetryAsync(request, cancellationToken);
        if (IsHtmlResponse(response))
            throw new PluginApplicationException(DescribeHtmlResponse(request, response));
        if (!response.IsSuccessStatusCode)
            throw ConfigureErrorException(response);
    }

    public async Task<JObject?> GetDiscoveryContentAsync(string contentId, string? locale)
    {
        var request = await CreateAuthenticatedRequestAsync(string.Format(ApiConstants.ContentManagementResource, Uri.EscapeDataString(contentId)), Method.Get, CancellationToken.None);
        AddLanguageHeaders(request, locale);
        var response = await SendWithRetryAsync(request, CancellationToken.None);
        if (IsHtmlResponse(response))
            throw new PluginApplicationException(DescribeHtmlResponse(request, response));
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return null;
        if (!response.IsSuccessStatusCode)
            throw ConfigureErrorException(response);

        return ParseResponse<JObject>(request, response);
    }

    public async Task PatchContentAsync(string contentId, string locale, JObject patchBody, CancellationToken cancellationToken = default)
    {
        var request = await CreateAuthenticatedRequestAsync(string.Format(ApiConstants.ContentManagementResource, contentId), Method.Patch, cancellationToken);
        AddLanguageHeaders(request, locale);
        AddMinimalValidationHeader(request);
        request.AddStringBody(patchBody.ToString(Formatting.None), ContentType.Json);

        await ExecuteWithErrorHandling(request);
    }

    public async Task PutContentAsync(string contentGuid, JObject contentBody, CancellationToken cancellationToken = default)
    {
        var body = (JObject)contentBody.DeepClone();
        while (true)
        {
            var request = await CreateAuthenticatedRequestAsync(string.Format(ApiConstants.ContentManagementResource, contentGuid), Method.Put, cancellationToken);
            AddMinimalValidationHeader(request);
            request.AddStringBody(body.ToString(Formatting.None), ContentType.Json);

            var response = await SendWithRetryAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return;
            }

            if (TryGetNonBranchSpecificProperty(response, body) is not { } rejectedProperty)
            {
                throw ConfigureErrorException(response);
            }

            rejectedProperty.Remove();
        }
    }

    private static JProperty? TryGetNonBranchSpecificProperty(RestResponse response, JObject body)
    {
        if (response.StatusCode != HttpStatusCode.BadRequest || string.IsNullOrWhiteSpace(response.Content))
        {
            return null;
        }

        JToken error;
        try
        {
            error = JToken.Parse(response.Content);
        }
        catch (JsonReaderException)
        {
            return null;
        }

        if (error["code"]?.ToString() != "NonBranchSpecificProperty")
        {
            return null;
        }

        var match = Regex.Match(error["detail"]?.ToString() ?? string.Empty, "property '([^']+)'");
        return match.Success
            ? body.Properties().FirstOrDefault(property => property.Name.Equals(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    private static void AddMinimalValidationHeader(RestRequest request)
        => request.AddHeader("x-epi-validation-mode", "minimal");

    public async Task<List<OptimizelyLanguageDto>> GetLanguagesAsync(CancellationToken cancellationToken = default)
    {
        var request = await CreateAuthenticatedRequestAsync(ApiConstants.SiteResource, Method.Get, cancellationToken);
        var sites = await ExecuteWithErrorHandling<List<OptimizelySiteDto>>(request);

        return sites.SelectMany(site => site.Languages).ToList();
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(_accessToken))
        {
            return _accessToken;
        }

        var tokenResponse = await ExecuteWithErrorHandling<TokenResponse>(CreateTokenRequest());
        _accessToken = tokenResponse.AccessToken;

        return _accessToken;
    }

    public override async Task<RestResponse> ExecuteWithErrorHandling(RestRequest request)
    {
        var response = await SendWithRetryAsync(request, CancellationToken.None);
        if (!response.IsSuccessStatusCode)
        {
            throw ConfigureErrorException(response);
        }

        return response;
    }

    public override async Task<T> ExecuteWithErrorHandling<T>(RestRequest request)
    {
        var response = await ExecuteWithErrorHandling(request);
        return ParseResponse<T>(request, response);
    }

    private Task<RestResponse> SendWithRetryAsync(RestRequest request, CancellationToken cancellationToken)
        => _retryPolicy.ExecuteAsync(token => SendAsync(request, token), cancellationToken);

    protected virtual Task<RestResponse> SendAsync(RestRequest request, CancellationToken cancellationToken)
        => ExecuteAsync(request, cancellationToken);

    // Optimizely occasionally fails with a generic 5xx that succeeds on a second attempt.
    // Client errors (4xx) are deterministic, so they surface immediately with their message.
    private static bool IsTransientFailure(RestResponse response)
        => response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;

    protected virtual TimeSpan GetRetryDelay(int retryAttempt, RestResponse response)
    {
        var retryAfter = response.Headers?
            .FirstOrDefault(header => string.Equals(header.Name, "Retry-After", StringComparison.OrdinalIgnoreCase))?
            .Value?.ToString();

        if (int.TryParse(retryAfter, out var seconds) && seconds > 0)
        {
            return TimeSpan.FromSeconds(Math.Min(seconds, MaxBackoffSeconds));
        }

        var backoff = Math.Min(BaseBackoffSeconds * Math.Pow(2, retryAttempt - 1), MaxBackoffSeconds);
        return TimeSpan.FromSeconds(backoff) + TimeSpan.FromMilliseconds(Jitter.Next(0, 500));
    }

    private T ParseResponse<T>(RestRequest request, RestResponse response)
    {
        if (IsHtmlResponse(response))
        {
            throw new PluginApplicationException(DescribeHtmlResponse(request, response));
        }

        var value = JsonConvert.DeserializeObject<T>(response.Content ?? string.Empty, JsonSettings);
        if (value is null)
        {
            throw new PluginApplicationException($"Could not parse server response to {typeof(T).Name}: {response.Content}");
        }

        return value;
    }

    private static bool IsHtmlResponse(RestResponse response)
        => response.ContentType?.Contains("html", StringComparison.OrdinalIgnoreCase) == true ||
           response.Content?.TrimStart().StartsWith('<') == true;

    private static string DescribeHtmlResponse(RestRequest request, RestResponse response)
    {
        var respondingPage = response.ResponseUri?.AbsolutePath;
        var wasRedirected = respondingPage is not null &&
                            !respondingPage.Equals(request.Resource, StringComparison.OrdinalIgnoreCase);

        return wasRedirected
            ? $"Optimizely redirected the request to {request.Resource} to the page {respondingPage} instead of returning JSON, " +
              "so the API does not accept the access token of this connection. Make sure the API is enabled on the Optimizely site " +
              "and registered with the OpenID Connect authentication scheme."
            : $"Optimizely returned an HTML page instead of JSON for {request.Resource} (status {(int)response.StatusCode}). " +
              "Make sure this API is enabled on the Optimizely instance and the base URL points to the site root.";
    }

    protected override Exception ConfigureErrorException(RestResponse response)
    {
        var message = ExtractErrorMessage(response);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return new PluginApplicationException($"Unauthorized: {message}");
        }

        return new PluginApplicationException(message);
    }

    public static string ExtractErrorMessage(RestResponse response)
    {
        if (string.IsNullOrWhiteSpace(response.Content))
        {
            return response.ErrorMessage ?? response.StatusDescription ?? response.StatusCode.ToString();
        }

        try
        {
            var token = JToken.Parse(response.Content);
            return token["message"]?.ToString()
                   ?? token["error_description"]?.ToString()
                   ?? token["error"]?.ToString()
                   ?? token["detail"]?.ToString()
                   ?? token["title"]?.ToString()
                   ?? response.Content;
        }
        catch (JsonReaderException)
        {
            return response.Content;
        }
    }

    private async Task<RestRequest> CreateAuthenticatedRequestAsync(string resource, Method method, CancellationToken cancellationToken)
    {
        var request = new RestRequest(resource, method);
        request.AddHeader("Authorization", $"Bearer {await GetAccessTokenAsync(cancellationToken)}");
        request.AddHeader("Accept", "application/json");
        return request;
    }

    private async Task<RestRequest> CreateMultipartMediaRequestAsync(
        string resource,
        Method method,
        JObject contentJson,
        byte[] fileBytes,
        string fileName,
        string fileContentType,
        string? locale,
        bool includeParentLocationRule,
        CancellationToken cancellationToken)
    {
        var request = await CreateAuthenticatedRequestAsync(resource, method, cancellationToken);
        request.AlwaysMultipartFormData = true;
        AddLanguageHeaders(request, locale);
        AddMinimalValidationHeader(request);
        if (includeParentLocationRule)
            request.AddHeader("x-epi-parent-location-rule", "Direct");

        request.AddParameter(new BodyParameter("content", contentJson.ToString(Formatting.None), ContentType.Json, DataFormat.None));
        ContentType mediaContentType = string.IsNullOrWhiteSpace(fileContentType) ? ContentType.Binary : fileContentType;
        request.AddFile("file", fileBytes, fileName, mediaContentType);
        return request;
    }

    private static string? GetHeaderValue(RestResponse response, string name) =>
        response.ContentHeaders?.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))?.Value?.ToString()
        ?? response.Headers?.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))?.Value?.ToString();

    private static void AddLanguageHeaders(RestRequest request, string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
        {
            return;
        }

        request.AddHeader("X-EPiServer-Language", locale);
        request.AddHeader("Accept-Language", locale);
    }
    
    private RestRequest BuildAuthorizationRequest()
    {
        var request = new RestRequest(ApiConstants.TokenResource, Method.Post);
        request.AddHeader("Content-Type", "application/x-www-form-urlencoded");
        request.AddParameter("client_id", _creds.Get(CredsNames.ClientId).Value);
        request.AddParameter("client_secret", _creds.Get(CredsNames.ClientSecret).Value);
        
        var connectionType = _creds.Get(CredsNames.ConnectionType).Value;
        if (connectionType == ConnectionTypes.UserCredentials)
        {
            var username = _creds.Get(CredsNames.Username)?.Value;
            var password = _creds.Get(CredsNames.Password)?.Value;

            if(!string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(password))
            {
                request.AddParameter("username", username);
                request.AddParameter("password", password);
                request.AddParameter("grant_type", "password");
                request.AddParameter("scope", ApiConstants.Scope);
            }

            return request;
        }

        request.AddParameter("grant_type", "client_credentials");
        request.AddParameter("scope", ResolveClientCredentialsScope(connectionType));

        return request;
    }

    private string ResolveClientCredentialsScope(string connectionType)
    {
        var configuredScopes = connectionType == ConnectionTypes.ClientCredentialsWithScopes
            ? _creds.Get(CredsNames.Scopes)?.Value
            : null;

        return string.IsNullOrWhiteSpace(configuredScopes)
            ? ApiConstants.ScopeForClientCredentials
            : ScopeHelper.Normalize(configuredScopes);
    }
}

public sealed record MediaDownloadResult(byte[] Bytes, string? ContentType, string? ContentDisposition);
