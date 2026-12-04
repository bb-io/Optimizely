using System.Net;
using Apps.Optimizely.Api;
using Apps.Optimizely.Constants;
using Blackbird.Applications.Sdk.Common.Authentication;
using Blackbird.Applications.Sdk.Common.Exceptions;
using RestSharp;

namespace Tests.Optimizely;

[TestClass]
public class LoginRedirectTests
{
    private const string BaseUrl = "https://example.com";
    private const string LoginPage = "<!DOCTYPE html><html><body><form action=\"/Util/Login\"></form></body></html>";

    [TestMethod]
    public async Task Get_languages_reports_login_redirect_instead_of_json_parse_error()
    {
        var client = new HtmlResponseClient(new Uri($"{BaseUrl}/Util/Login?ReturnUrl=%2Fapi%2Fepiserver%2Fv3.0%2Fsite"));

        var exception = await Assert.ThrowsExceptionAsync<PluginApplicationException>(() => client.GetLanguagesAsync());

        StringAssert.Contains(exception.Message, ApiConstants.SiteResource);
        StringAssert.Contains(exception.Message, "/Util/Login");
    }

    [TestMethod]
    public async Task Get_children_reports_html_page_instead_of_json_parse_error()
    {
        var client = new HtmlResponseClient(new Uri($"{BaseUrl}/api/episerver/v3.0/content/1/children"));

        var exception = await Assert.ThrowsExceptionAsync<PluginApplicationException>(() => client.GetChildrenAsync("1"));

        StringAssert.Contains(exception.Message, "/api/episerver/v3.0/content/1/children");
        StringAssert.Contains(exception.Message, "HTML");
    }

    private class HtmlResponseClient(Uri htmlResponseUri) : Client(
    [
        new AuthenticationCredentialsProvider(CredsNames.BaseUrl, BaseUrl),
        new AuthenticationCredentialsProvider(CredsNames.ClientId, "client-id"),
        new AuthenticationCredentialsProvider(CredsNames.ClientSecret, "client-secret"),
        new AuthenticationCredentialsProvider(CredsNames.ConnectionType, ConnectionTypes.ClientCredentials)
    ])
    {
        public override Task<RestResponse> ExecuteWithErrorHandling(RestRequest request)
        {
            var isTokenRequest = request.Resource == ApiConstants.TokenResource;
            return Task.FromResult(new RestResponse(request)
            {
                StatusCode = HttpStatusCode.OK,
                IsSuccessStatusCode = true,
                ResponseStatus = ResponseStatus.Completed,
                ResponseUri = isTokenRequest ? new Uri($"{BaseUrl}{ApiConstants.TokenResource}") : htmlResponseUri,
                ContentType = isTokenRequest ? "application/json" : "text/html",
                Content = isTokenRequest ? "{\"access_token\":\"token\"}" : LoginPage
            });
        }
    }
}
