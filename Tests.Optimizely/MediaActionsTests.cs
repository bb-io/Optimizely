using System.Net;
using System.Text;
using Apps.Optimizely.Actions;
using Apps.Optimizely.Api;
using Apps.Optimizely.Constants;
using Apps.Optimizely.Models.Requests;
using Blackbird.Applications.Sdk.Common.Authentication;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Blackbird.Applications.Sdk.Common.Files;
using Blackbird.Applications.Sdk.Common.Invocation;
using Blackbird.Applications.SDK.Extensions.FileManagement.Interfaces;
using Newtonsoft.Json.Linq;
using RestSharp;

namespace Tests.Optimizely;

[TestClass]
public sealed class MediaActionsTests
{
    private const string BaseUrl = "https://cms.example.test";
    private const string DocxMimeType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    [DataTestMethod]
    [DataRow("", DisplayName = "Empty ContentId")]
    [DataRow("   ", DisplayName = "Whitespace ContentId")]
    public async Task DownloadMedia_BlankContentId_ThrowsMisconfigurationException(string contentId)
    {
        var actions = CreateActions(_ => throw new InvalidOperationException("No HTTP calls expected."), new FakeFileManagementClient());

        var ex = await Assert.ThrowsExceptionAsync<PluginMisconfigurationException>(
            () => actions.DownloadMedia(new DownloadMediaRequest { ContentId = contentId }));

        Assert.AreEqual("Media ID is required.", ex.Message);
    }

    [TestMethod]
    public async Task DownloadMedia_NoDownloadableUrl_ThrowsMisconfigurationException()
    {
        var actions = CreateActions(request =>
        {
            Assert.AreEqual("/api/episerver/v3.0/contentmanagement/99", request.Resource);
            return JsonResponse(request, HttpStatusCode.OK, """
            {
              "contentLink": { "id": 99, "guidValue": "guid-99", "url": null },
              "name": "Missing Url Media",
              "url": "",
              "previewUrl": "   "
            }
            """);
        }, new FakeFileManagementClient());

        var ex = await Assert.ThrowsExceptionAsync<PluginMisconfigurationException>(
            () => actions.DownloadMedia(new DownloadMediaRequest { ContentId = "99" }));

        StringAssert.Contains(ex.Message, "does not have a downloadable media URL");
    }

    [TestMethod]
    public async Task DownloadMedia_RelativeUrlWithoutExtensionInName_ResolvesUrlUsesAcceptAllAndPreservesDocxExtension()
    {
        var expectedBytes = Encoding.UTF8.GetBytes("PK-simulated-docx-binary");
        var fileManager = new FakeFileManagementClient();
        var client = new ScriptedClient(request =>
        {
            if (request.Resource == "/api/episerver/v3.0/contentmanagement/42")
            {
                return JsonResponse(request, HttpStatusCode.OK, """
                {
                  "contentLink": { "id": 42, "guidValue": "guid-42", "url": "/siteassets/handout.docx" },
                  "name": "Repair Kit Handout",
                  "url": "/siteassets/handout.docx"
                }
                """);
            }

            if (request.Resource == $"{BaseUrl}/siteassets/handout.docx")
            {
                return new RestResponse(request)
                {
                    StatusCode = HttpStatusCode.OK,
                    IsSuccessStatusCode = true,
                    ResponseStatus = ResponseStatus.Completed,
                    ContentType = DocxMimeType,
                    RawBytes = expectedBytes
                };
            }

            throw new InvalidOperationException($"Unexpected request: {request.Method} {request.Resource}");
        });
        var actions = CreateActions(client, fileManager);

        var output = await actions.DownloadMedia(new DownloadMediaRequest { ContentId = "42" });

        Assert.AreEqual(2, client.RecordedRequests.Count);
        var binaryRequest = client.RecordedRequests[1];
        Assert.AreEqual(Method.Get, binaryRequest.Method);
        Assert.AreEqual($"{BaseUrl}/siteassets/handout.docx", binaryRequest.Resource);
        Assert.AreEqual("*/*", binaryRequest.GetHeader("Accept"));
        Assert.IsNull(binaryRequest.GetHeader("X-EPiServer-Language"));

        CollectionAssert.AreEqual(expectedBytes, fileManager.UploadedBytes);
        Assert.AreEqual(DocxMimeType, fileManager.UploadedContentType);
        Assert.AreEqual("Repair-Kit-Handout.docx", fileManager.UploadedFileName);

        Assert.AreEqual("42", output.MediaId);
        Assert.AreEqual("guid-42", output.Guid);
        Assert.AreEqual("Repair Kit Handout", output.Name);
        Assert.AreEqual($"{BaseUrl}/siteassets/handout.docx", output.Url);
        Assert.AreEqual(DocxMimeType, output.ContentType);
        Assert.AreEqual("Repair-Kit-Handout.docx", output.File.Name);
        Assert.AreEqual(DocxMimeType, output.File.ContentType);
    }

    [TestMethod]
    public async Task DownloadMedia_HtmlLoginRedirectOnBinaryDownload_ThrowsPluginApplicationException()
    {
        var actions = CreateActions(request =>
        {
            if (request.Resource == "/api/episerver/v3.0/contentmanagement/42")
            {
                return JsonResponse(request, HttpStatusCode.OK, """
                {
                  "contentLink": { "id": 42, "guidValue": "guid-42" },
                  "name": "Repair Kit Handout",
                  "url": "/siteassets/handout.docx"
                }
                """);
            }

            return new RestResponse(request)
            {
                StatusCode = HttpStatusCode.OK,
                IsSuccessStatusCode = true,
                ResponseStatus = ResponseStatus.Completed,
                ResponseUri = new Uri($"{BaseUrl}/Util/Login?ReturnUrl=%2Fsiteassets%2Fhandout.docx"),
                ContentType = "text/html",
                Content = "<!DOCTYPE html><html><body><form action=\"/Util/Login\"></form></body></html>"
            };
        }, new FakeFileManagementClient());

        var ex = await Assert.ThrowsExceptionAsync<PluginApplicationException>(
            () => actions.DownloadMedia(new DownloadMediaRequest { ContentId = "42" }));

        StringAssert.Contains(ex.Message, "/Util/Login");
    }

    [TestMethod]
    public async Task DownloadMedia_PropertyStringMimeTypeWithoutExtension_ExtractsMimeTypeAndAppendsDocxExtension()
    {
        var expectedBytes = Encoding.UTF8.GetBytes("PK-property-string-docx");
        var fileManager = new FakeFileManagementClient();
        var client = new ScriptedClient(request =>
        {
            if (request.Resource == "/api/episerver/v3.0/contentmanagement/11")
                return JsonResponse(request, HttpStatusCode.OK, $$"""
                {
                  "contentLink": { "id": 11, "guidValue": "guid-11" },
                  "contentType": ["Media", "GenericMedia"],
                  "mimeType": { "value": "{{DocxMimeType}}", "propertyDataType": "PropertyString" },
                  "name": "Handout",
                  "url": "/globalassets/handout"
                }
                """);

            if (request.Resource == $"{BaseUrl}/globalassets/handout")
                return new RestResponse(request)
                {
                    StatusCode = HttpStatusCode.OK,
                    IsSuccessStatusCode = true,
                    ResponseStatus = ResponseStatus.Completed,
                    ContentType = "application/octet-stream",
                    RawBytes = expectedBytes
                };

            throw new InvalidOperationException($"Unexpected request: {request.Method} {request.Resource}");
        });
        var actions = CreateActions(client, fileManager);

        var output = await actions.DownloadMedia(new DownloadMediaRequest { ContentId = "11" });

        Assert.AreEqual(DocxMimeType, output.ContentType);
        Assert.AreEqual("Handout.docx", output.File.Name);
        Assert.AreEqual(DocxMimeType, output.File.ContentType);
        Assert.AreEqual("Handout.docx", fileManager.UploadedFileName);
        Assert.AreEqual(DocxMimeType, fileManager.UploadedContentType);
        CollectionAssert.AreEqual(expectedBytes, fileManager.UploadedBytes);
    }

    [TestMethod]
    public async Task DownloadMedia_SvgWithCharsetParameter_SucceedsAndNormalizesContentType()
    {
        const string svgBody = "<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>";
        var expectedBytes = Encoding.UTF8.GetBytes(svgBody);
        var fileManager = new FakeFileManagementClient();
        var client = new ScriptedClient(request =>
        {
            if (request.Resource == "/api/episerver/v3.0/contentmanagement/12")
                return JsonResponse(request, HttpStatusCode.OK, """
                {
                  "contentLink": { "id": 12, "guidValue": "guid-12" },
                  "contentType": ["Media", "ImageFile"],
                  "name": "logo.svg",
                  "url": "/globalassets/logo.svg"
                }
                """);

            if (request.Resource == $"{BaseUrl}/globalassets/logo.svg")
                return new RestResponse(request)
                {
                    StatusCode = HttpStatusCode.OK,
                    IsSuccessStatusCode = true,
                    ResponseStatus = ResponseStatus.Completed,
                    ContentType = "image/svg+xml; charset=utf-8",
                    Content = svgBody,
                    RawBytes = expectedBytes
                };

            throw new InvalidOperationException($"Unexpected request: {request.Method} {request.Resource}");
        });
        var actions = CreateActions(client, fileManager);

        var output = await actions.DownloadMedia(new DownloadMediaRequest { ContentId = "12" });

        Assert.AreEqual("image/svg+xml", output.ContentType);
        Assert.AreEqual("image/svg+xml", output.File.ContentType);
        Assert.AreEqual("logo.svg", output.File.Name);
        Assert.AreEqual("image/svg+xml", fileManager.UploadedContentType);
        CollectionAssert.AreEqual(expectedBytes, fileManager.UploadedBytes);
    }

    [TestMethod]
    public async Task DownloadMedia_NonMediaContentWithoutMimeType_ThrowsMisconfigurationExceptionWithoutBinaryDownload()
    {
        var client = new ScriptedClient(request =>
        {
            if (request.Resource == "/api/episerver/v3.0/contentmanagement/5")
                return JsonResponse(request, HttpStatusCode.OK, """
                {
                  "contentLink": { "id": 5, "guidValue": "guid-5" },
                  "contentType": ["Page", "StartPage"],
                  "name": "Start",
                  "url": "/en/"
                }
                """);

            throw new InvalidOperationException($"Unexpected request: {request.Method} {request.Resource}");
        });
        var actions = CreateActions(client, new FakeFileManagementClient());

        var ex = await Assert.ThrowsExceptionAsync<PluginMisconfigurationException>(
            () => actions.DownloadMedia(new DownloadMediaRequest { ContentId = "5" }));

        StringAssert.Contains(ex.Message, "not a downloadable media item");
        Assert.AreEqual(1, client.RecordedRequests.Count);
    }

    [TestMethod]
    public async Task DownloadMedia_NullMimeTypeOnNonMediaContent_ThrowsMisconfigurationExceptionWithoutInvalidOperationException()
    {
        var client = new ScriptedClient(request =>
        {
            if (request.Resource == "/api/episerver/v3.0/contentmanagement/6")
                return JsonResponse(request, HttpStatusCode.OK, """
                {
                  "contentLink": { "id": 6, "guidValue": "guid-6" },
                  "contentType": ["Page", "StartPage"],
                  "mimeType": null,
                  "name": "Start",
                  "url": "/en/"
                }
                """);

            throw new InvalidOperationException($"Unexpected request: {request.Method} {request.Resource}");
        });
        var actions = CreateActions(client, new FakeFileManagementClient());

        var ex = await Assert.ThrowsExceptionAsync<PluginMisconfigurationException>(
            () => actions.DownloadMedia(new DownloadMediaRequest { ContentId = "6" }));

        StringAssert.Contains(ex.Message, "not a downloadable media item");
        Assert.AreEqual(1, client.RecordedRequests.Count);
    }

    [TestMethod]
    public async Task DownloadMedia_NullMimeTypeOnMediaContent_FallsBackToBinaryContentType()
    {
        var expectedBytes = Encoding.UTF8.GetBytes("%PDF-1.7-null-mime");
        var fileManager = new FakeFileManagementClient();
        var client = new ScriptedClient(request =>
        {
            if (request.Resource == "/api/episerver/v3.0/contentmanagement/31")
                return JsonResponse(request, HttpStatusCode.OK, """
                {
                  "contentLink": { "id": 31, "guidValue": "guid-31" },
                  "contentType": ["Media", "GenericMedia"],
                  "mimeType": null,
                  "name": "Handout",
                  "url": "/globalassets/handout"
                }
                """);

            if (request.Resource == $"{BaseUrl}/globalassets/handout")
                return new RestResponse(request)
                {
                    StatusCode = HttpStatusCode.OK,
                    IsSuccessStatusCode = true,
                    ResponseStatus = ResponseStatus.Completed,
                    ContentType = "application/pdf",
                    RawBytes = expectedBytes
                };

            throw new InvalidOperationException($"Unexpected request: {request.Method} {request.Resource}");
        });
        var actions = CreateActions(client, fileManager);

        var output = await actions.DownloadMedia(new DownloadMediaRequest { ContentId = "31" });

        Assert.AreEqual("application/pdf", output.ContentType);
        Assert.AreEqual("Handout.pdf", output.File.Name);
        Assert.AreEqual("application/pdf", output.File.ContentType);
        CollectionAssert.AreEqual(expectedBytes, fileManager.UploadedBytes);
    }

    [TestMethod]
    public async Task DownloadMedia_PlainStringMimeTypeWithoutExtension_ExtractsMimeTypeAndAppendsPdfExtension()
    {
        var expectedBytes = Encoding.UTF8.GetBytes("%PDF-1.7-plain-string");
        var fileManager = new FakeFileManagementClient();
        var client = new ScriptedClient(request =>
        {
            if (request.Resource == "/api/episerver/v3.0/contentmanagement/30")
                return JsonResponse(request, HttpStatusCode.OK, """
                {
                  "contentLink": { "id": 30, "guidValue": "guid-30" },
                  "contentType": ["Media", "GenericMedia"],
                  "mimeType": "application/pdf",
                  "name": "SpecSheet",
                  "url": "/globalassets/specsheet"
                }
                """);

            if (request.Resource == $"{BaseUrl}/globalassets/specsheet")
                return new RestResponse(request)
                {
                    StatusCode = HttpStatusCode.OK,
                    IsSuccessStatusCode = true,
                    ResponseStatus = ResponseStatus.Completed,
                    ContentType = "application/octet-stream",
                    RawBytes = expectedBytes
                };

            throw new InvalidOperationException($"Unexpected request: {request.Method} {request.Resource}");
        });
        var actions = CreateActions(client, fileManager);

        var output = await actions.DownloadMedia(new DownloadMediaRequest { ContentId = "30" });

        Assert.AreEqual("application/pdf", output.ContentType);
        Assert.AreEqual("SpecSheet.pdf", output.File.Name);
        Assert.AreEqual("application/pdf", output.File.ContentType);
        Assert.AreEqual("SpecSheet.pdf", fileManager.UploadedFileName);
        Assert.AreEqual("application/pdf", fileManager.UploadedContentType);
        CollectionAssert.AreEqual(expectedBytes, fileManager.UploadedBytes);
    }

    [DataTestMethod]
    [DataRow(null, null, DisplayName = "Both null")]
    [DataRow("", "", DisplayName = "Both empty")]
    [DataRow("   ", "  ", DisplayName = "Both whitespace")]
    public async Task UploadMedia_MissingMediaIdAndParentId_ThrowsMisconfigurationException(string? mediaId, string? parentId)
    {
        var fileManager = new FakeFileManagementClient([1, 2, 3]);
        var actions = CreateActions(_ => throw new InvalidOperationException("No HTTP calls expected."), fileManager);

        var ex = await Assert.ThrowsExceptionAsync<PluginMisconfigurationException>(
            () => actions.UploadMedia(new UploadMediaRequest
            {
                File = new FileReference { Name = "handout.docx", ContentType = DocxMimeType },
                MediaId = mediaId,
                ParentId = parentId
            }));

        Assert.AreEqual("Provide either a Media ID to overwrite or a Parent folder ID to create a new media file.", ex.Message);
    }

    [TestMethod]
    public async Task UploadMedia_CreateWithoutLocale_PostsMultipartJsonAndDocxAndNormalizesUrls()
    {
        var docxBytes = Encoding.UTF8.GetBytes("PK-sv-handout");
        var fileManager = new FakeFileManagementClient(docxBytes);
        var client = new ScriptedClient(request =>
        {
            Assert.AreEqual(Method.Post, request.Method);
            Assert.AreEqual("/api/episerver/v3.0/contentmanagement/", request.Resource);
            return JsonResponse(request, HttpStatusCode.Created, """
            {
              "contentLink": { "id": 108, "guidValue": "guid-108" },
              "name": "Handout-SV.docx",
              "url": "/globalassets/handout-sv.docx",
              "previewUrl": "/EPiServer/CMS/Content/globalassets/handout-sv.docx,,108/?epieditmode=False",
              "editUrl": "/EPiServer/CMS/#context=epi.cms.contentdata:///108",
              "status": "Published"
            }
            """);
        });
        var actions = CreateActions(client, fileManager);

        var output = await actions.UploadMedia(new UploadMediaRequest
        {
            File = new FileReference { Name = "Handout-SV.docx" },
            ParentId = "2",
            ContentType = "GenericMedia",
            Status = "Published"
        });

        Assert.AreEqual(1, client.RecordedRequests.Count);
        var recorded = client.RecordedRequests[0];
        Assert.IsTrue(recorded.AlwaysMultipartFormData);
        Assert.AreEqual("minimal", recorded.GetHeader("x-epi-validation-mode"));
        Assert.AreEqual("Direct", recorded.GetHeader("x-epi-parent-location-rule"));
        Assert.IsNull(recorded.GetHeader("X-EPiServer-Language"));
        Assert.IsNull(recorded.GetHeader("Accept-Language"));

        Assert.IsNotNull(recorded.ContentBodyParameter);
        Assert.AreEqual(ContentType.Json, recorded.ContentBodyParameter.ContentType);
        var contentJson = JObject.Parse(recorded.ContentBodyParameter.Value!.ToString()!);
        Assert.AreEqual("Handout-SV.docx", contentJson["name"]?.ToString());
        Assert.AreEqual(2, contentJson["parentLink"]?["id"]?.Value<int>());
        Assert.AreEqual("GenericMedia", contentJson["contentType"]?[0]?.ToString());
        Assert.AreEqual("Published", contentJson["status"]?.ToString());
        Assert.IsNull(contentJson["language"]);

        Assert.IsNotNull(recorded.FilePart);
        Assert.AreEqual("file", recorded.FilePart.Name);
        Assert.AreEqual("Handout-SV.docx", recorded.FilePart.FileName);
        Assert.AreEqual(DocxMimeType, recorded.FilePart.ContentType.Value);
        CollectionAssert.AreEqual(docxBytes, recorded.FileBytes);

        Assert.AreEqual("108", output.MediaId);
        Assert.AreEqual("guid-108", output.Guid);
        Assert.AreEqual("Handout-SV.docx", output.Name);
        Assert.AreEqual($"{BaseUrl}/globalassets/handout-sv.docx", output.Url);
        Assert.AreEqual($"{BaseUrl}/EPiServer/CMS/Content/globalassets/handout-sv.docx,,108/?epieditmode=False", output.PreviewUrl);
        Assert.AreEqual($"{BaseUrl}/EPiServer/CMS/#context=epi.cms.contentdata:///108", output.EditUrl);
        Assert.AreEqual("Published", output.Status);
    }

    [TestMethod]
    public async Task UploadMedia_CreateWithLocale_IncludesLanguageJsonAndHeaders()
    {
        var docxBytes = Encoding.UTF8.GetBytes("PK-ko-handout");
        var fileManager = new FakeFileManagementClient(docxBytes);
        var client = new ScriptedClient(request => JsonResponse(request, HttpStatusCode.Created, """
        {
          "contentLink": { "id": 109, "guidValue": "guid-109" },
          "name": "Handout-KO.docx",
          "url": "/globalassets/handout-ko.docx",
          "status": "Published"
        }
        """));
        var actions = CreateActions(client, fileManager);

        await actions.UploadMedia(new UploadMediaRequest
        {
            File = new FileReference { Name = "Handout-KO.docx", ContentType = DocxMimeType },
            ParentId = "2",
            Locale = "ko"
        });

        var recorded = client.RecordedRequests.Single();
        Assert.AreEqual("ko", recorded.GetHeader("X-EPiServer-Language"));
        Assert.AreEqual("ko", recorded.GetHeader("Accept-Language"));
        var contentJson = JObject.Parse(recorded.ContentBodyParameter!.Value!.ToString()!);
        Assert.AreEqual("ko", contentJson["language"]?["name"]?.ToString());
    }

    [TestMethod]
    public async Task UploadMedia_MediaIdAndParentIdBothSet_MediaIdWinsAndPatchesThenFetchesUpdatedMetadata()
    {
        var updatedBytes = Encoding.UTF8.GetBytes("PK-overwritten-docx");
        var fileManager = new FakeFileManagementClient(updatedBytes);
        var client = new ScriptedClient(request =>
        {
            if (request.Method == Method.Patch && request.Resource == "/api/episerver/v3.0/contentmanagement/108")
                return new RestResponse(request)
                {
                    StatusCode = HttpStatusCode.NoContent,
                    IsSuccessStatusCode = true,
                    ResponseStatus = ResponseStatus.Completed
                };

            if (request.Method == Method.Get && request.Resource == "/api/episerver/v3.0/contentmanagement/108")
                return JsonResponse(request, HttpStatusCode.OK, """
                {
                  "contentLink": { "id": 108, "guidValue": "guid-108" },
                  "name": "Handout-SV-Updated.docx",
                  "url": "/globalassets/handout-sv-updated.docx",
                  "previewUrl": "/EPiServer/CMS/Content/globalassets/handout-sv-updated.docx,,108/?epieditmode=False",
                  "editUrl": "/EPiServer/CMS/#context=epi.cms.contentdata:///108",
                  "status": "Published"
                }
                """);

            throw new InvalidOperationException($"Unexpected request: {request.Method} {request.Resource}");
        });
        var actions = CreateActions(client, fileManager);

        var output = await actions.UploadMedia(new UploadMediaRequest
        {
            File = new FileReference { Name = "Handout-SV.docx", ContentType = DocxMimeType },
            MediaId = "108",
            ParentId = "2",
            Name = "Handout-SV-Updated",
            Status = "Published"
        });

        Assert.AreEqual(2, client.RecordedRequests.Count);
        var patchRequest = client.RecordedRequests[0];
        Assert.AreEqual(Method.Patch, patchRequest.Method);
        Assert.AreEqual("/api/episerver/v3.0/contentmanagement/108", patchRequest.Resource);
        Assert.IsTrue(patchRequest.AlwaysMultipartFormData);
        Assert.AreEqual("minimal", patchRequest.GetHeader("x-epi-validation-mode"));
        Assert.IsNull(patchRequest.GetHeader("x-epi-parent-location-rule"));
        Assert.IsNull(patchRequest.GetHeader("X-EPiServer-Language"));

        var patchJson = JObject.Parse(patchRequest.ContentBodyParameter!.Value!.ToString()!);
        Assert.AreEqual("Handout-SV-Updated", patchJson["name"]?.ToString());
        Assert.AreEqual("Published", patchJson["status"]?.ToString());
        Assert.IsNull(patchJson["parentLink"]);
        Assert.IsNull(patchJson["language"]);

        Assert.AreEqual("Handout-SV-Updated.docx", patchRequest.FilePart!.FileName);
        Assert.AreEqual(DocxMimeType, patchRequest.FilePart.ContentType.Value);
        CollectionAssert.AreEqual(updatedBytes, patchRequest.FileBytes);

        var getRequest = client.RecordedRequests[1];
        Assert.AreEqual(Method.Get, getRequest.Method);
        Assert.AreEqual("/api/episerver/v3.0/contentmanagement/108", getRequest.Resource);

        Assert.AreEqual("108", output.MediaId);
        Assert.AreEqual("guid-108", output.Guid);
        Assert.AreEqual("Handout-SV-Updated.docx", output.Name);
        Assert.AreEqual($"{BaseUrl}/globalassets/handout-sv-updated.docx", output.Url);
        Assert.AreEqual($"{BaseUrl}/EPiServer/CMS/Content/globalassets/handout-sv-updated.docx,,108/?epieditmode=False", output.PreviewUrl);
        Assert.AreEqual($"{BaseUrl}/EPiServer/CMS/#context=epi.cms.contentdata:///108", output.EditUrl);
        Assert.AreEqual("Published", output.Status);
    }

    private static TestMediaActions CreateActions(Func<RestRequest, RestResponse> handler, IFileManagementClient fileManagementClient)
        => CreateActions(new ScriptedClient(handler), fileManagementClient);

    private static TestMediaActions CreateActions(Client client, IFileManagementClient fileManagementClient)
    {
        var context = new InvocationContext
        {
            AuthenticationCredentialsProviders =
            [
                new AuthenticationCredentialsProvider(CredsNames.BaseUrl, BaseUrl),
                new AuthenticationCredentialsProvider(CredsNames.ClientId, "client-id"),
                new AuthenticationCredentialsProvider(CredsNames.ClientSecret, "client-secret"),
                new AuthenticationCredentialsProvider(CredsNames.ConnectionType, ConnectionTypes.ClientCredentials)
            ]
        };
        return new TestMediaActions(context, fileManagementClient, client);
    }

    private static RestResponse JsonResponse(RestRequest request, HttpStatusCode status, string json) => new(request)
    {
        StatusCode = status,
        IsSuccessStatusCode = (int)status is >= 200 and < 300,
        ResponseStatus = ResponseStatus.Completed,
        ContentType = "application/json",
        Content = json
    };

    private sealed class TestMediaActions(InvocationContext invocationContext, IFileManagementClient fileManagementClient, Client apiClient)
        : MediaActions(invocationContext, fileManagementClient)
    {
        protected override Client ApiClient => apiClient;
    }

    private sealed class FakeFileManagementClient(byte[]? downloadBytes = null) : IFileManagementClient
    {
        public byte[] UploadedBytes { get; private set; } = [];
        public string? UploadedContentType { get; private set; }
        public string? UploadedFileName { get; private set; }

        public Task<Stream> DownloadAsync(FileReference reference)
            => Task.FromResult<Stream>(new MemoryStream(downloadBytes ?? []));

        public Task<FileReference> UploadAsync(Stream stream, string contentType, string fileName)
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            UploadedBytes = copy.ToArray();
            UploadedContentType = contentType;
            UploadedFileName = fileName;
            return Task.FromResult(new FileReference { Name = fileName, ContentType = contentType });
        }
    }

    private sealed class ScriptedClient(Func<RestRequest, RestResponse> handler) : Client(
    [
        new AuthenticationCredentialsProvider(CredsNames.BaseUrl, BaseUrl),
        new AuthenticationCredentialsProvider(CredsNames.ClientId, "client-id"),
        new AuthenticationCredentialsProvider(CredsNames.ClientSecret, "client-secret"),
        new AuthenticationCredentialsProvider(CredsNames.ConnectionType, ConnectionTypes.ClientCredentials)
    ])
    {
        public List<RecordedRequest> RecordedRequests { get; } = [];

        protected override Task<RestResponse> SendAsync(RestRequest request, CancellationToken cancellationToken)
        {
            if (request.Resource == ApiConstants.TokenResource)
                return Task.FromResult(JsonResponse(request, HttpStatusCode.OK, "{\"access_token\":\"test-token\"}"));

            RecordedRequests.Add(RecordedRequest.From(request));
            return Task.FromResult(handler(request));
        }

        protected override TimeSpan GetRetryDelay(int retryAttempt, RestResponse response) => TimeSpan.Zero;
    }

    private sealed record RecordedRequest(
        Method Method,
        string Resource,
        bool AlwaysMultipartFormData,
        IReadOnlyDictionary<string, string?> Headers,
        BodyParameter? ContentBodyParameter,
        FileParameter? FilePart,
        byte[] FileBytes)
    {
        public string? GetHeader(string name)
            => Headers.TryGetValue(name, out var value) ? value : null;

        public static RecordedRequest From(RestRequest request)
        {
            var headers = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Parameters.Where(p => p.Type == ParameterType.HttpHeader))
                headers[header.Name!] = header.Value?.ToString();

            var contentPart = request.Parameters.OfType<BodyParameter>().FirstOrDefault(p => p.Name == "content");
            var filePart = request.Files.FirstOrDefault(f => f.Name == "file");
            byte[] fileBytes = [];
            if (filePart is not null)
            {
                using var stream = filePart.GetFile();
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                fileBytes = ms.ToArray();
            }

            return new RecordedRequest(
                request.Method,
                request.Resource,
                request.AlwaysMultipartFormData,
                headers,
                contentPart,
                filePart,
                fileBytes);
        }
    }
}
