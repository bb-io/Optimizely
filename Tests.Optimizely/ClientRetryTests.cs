using System.Net;
using Apps.Optimizely.Api;
using Apps.Optimizely.Constants;
using Blackbird.Applications.Sdk.Common.Authentication;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Newtonsoft.Json.Linq;
using RestSharp;

namespace Tests.Optimizely;

[TestClass]
public class ClientRetryTests
{
    private const string BaseUrl = "https://example.com";
    private const string ServerError = "{\"title\":\"An error occurred while processing your request.\"}";

    [TestMethod]
    public async Task Patch_content_succeeds_after_transient_server_error()
    {
        var client = new ScriptedClient(HttpStatusCode.InternalServerError, HttpStatusCode.NoContent);

        await client.PatchContentAsync("89__CatalogContent", "de-DE", new JObject());

        Assert.AreEqual(2, client.ContentCalls);
    }

    [TestMethod]
    public async Task Put_content_succeeds_after_transient_server_error()
    {
        var client = new ScriptedClient(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);

        await client.PutContentAsync(Guid.NewGuid().ToString(), new JObject());

        Assert.AreEqual(2, client.ContentCalls);
    }

    [TestMethod]
    public async Task Persistent_server_error_is_reported_after_retries()
    {
        var client = new ScriptedClient(Enumerable.Repeat(HttpStatusCode.InternalServerError, 10).ToArray());

        var exception = await Assert.ThrowsExceptionAsync<PluginApplicationException>(() =>
            client.PatchContentAsync("89__CatalogContent", "de-DE", new JObject()));

        Assert.AreEqual("An error occurred while processing your request.", exception.Message);
        Assert.AreEqual(4, client.ContentCalls);
    }

    [TestMethod]
    public async Task Bad_request_is_not_retried()
    {
        var client = new ScriptedClient(HttpStatusCode.BadRequest, HttpStatusCode.NoContent);

        await Assert.ThrowsExceptionAsync<PluginApplicationException>(() =>
            client.PatchContentAsync("89__CatalogContent", "de-DE", new JObject()));

        Assert.AreEqual(1, client.ContentCalls);
    }

    private sealed class ScriptedClient(params HttpStatusCode[] contentStatuses) : Client(
    [
        new AuthenticationCredentialsProvider(CredsNames.BaseUrl, BaseUrl),
        new AuthenticationCredentialsProvider(CredsNames.ClientId, "client-id"),
        new AuthenticationCredentialsProvider(CredsNames.ClientSecret, "client-secret"),
        new AuthenticationCredentialsProvider(CredsNames.ConnectionType, ConnectionTypes.ClientCredentials)
    ])
    {
        private readonly Queue<HttpStatusCode> _contentStatuses = new(contentStatuses);

        public int ContentCalls { get; private set; }

        protected override Task<RestResponse> SendAsync(RestRequest request, CancellationToken cancellationToken)
        {
            if (request.Resource == ApiConstants.TokenResource)
            {
                return Task.FromResult(CreateResponse(request, HttpStatusCode.OK, "{\"access_token\":\"token\"}"));
            }

            ContentCalls++;
            var status = _contentStatuses.Dequeue();
            return Task.FromResult(CreateResponse(request, status, (int)status >= 400 ? ServerError : string.Empty));
        }

        protected override TimeSpan GetRetryDelay(int retryAttempt, RestResponse response) => TimeSpan.Zero;

        private static RestResponse CreateResponse(RestRequest request, HttpStatusCode status, string content) => new(request)
        {
            StatusCode = status,
            IsSuccessStatusCode = (int)status is >= 200 and < 300,
            ResponseStatus = ResponseStatus.Completed,
            ContentType = "application/json",
            Content = content
        };
    }
}
