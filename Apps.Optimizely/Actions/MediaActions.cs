using System.Net.Http.Headers;
using System.Net.Mime;
using Apps.Optimizely.Api;
using Apps.Optimizely.Models.Requests;
using Apps.Optimizely.Models.Responses;
using Apps.Optimizely.Utils;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Actions;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Blackbird.Applications.Sdk.Common.Invocation;
using Blackbird.Applications.Sdk.Utils.Extensions.Files;
using Blackbird.Applications.SDK.Extensions.FileManagement.Interfaces;
using Newtonsoft.Json.Linq;

namespace Apps.Optimizely.Actions;

[ActionList("Media")]
public class MediaActions(InvocationContext invocationContext, IFileManagementClient fileManagementClient) : Invocable(invocationContext)
{
    private static readonly Dictionary<string, string> MimeTypesByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".doc"] = "application/msword",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".xls"] = "application/vnd.ms-excel",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".ppt"] = "application/vnd.ms-powerpoint",
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
        [".txt"] = "text/plain",
        [".csv"] = "text/csv",
        [".json"] = "application/json",
        [".xml"] = "application/xml",
        [".html"] = "text/html",
        [".htm"] = "text/html",
        [".zip"] = "application/zip"
    };

    private static readonly Dictionary<string, string> ExtensionsByMimeType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ".docx",
        ["application/msword"] = ".doc",
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ".xlsx",
        ["application/vnd.ms-excel"] = ".xls",
        ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = ".pptx",
        ["application/vnd.ms-powerpoint"] = ".ppt",
        ["application/pdf"] = ".pdf",
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/gif"] = ".gif",
        ["image/webp"] = ".webp",
        ["image/svg+xml"] = ".svg",
        ["text/plain"] = ".txt",
        ["text/csv"] = ".csv",
        ["application/json"] = ".json",
        ["application/xml"] = ".xml",
        ["text/html"] = ".html",
        ["application/zip"] = ".zip"
    };

    protected virtual Client ApiClient => Client;

    [Action("Download media", Description = "Download the binary file for an Optimizely media item.")]
    public async Task<DownloadMediaOutput> DownloadMedia([ActionParameter] DownloadMediaRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.ContentId))
            throw new PluginMisconfigurationException("Media ID is required.");

        var requestedId = input.ContentId.Trim();
        var content = await ApiClient.GetContentAsync(requestedId, input.Locale);

        var mimeToken = content["mimeType"];
        var cmsMimeType = mimeToken is JObject mimeObject
            ? mimeObject["value"]?.ToString()
            : mimeToken is JValue { Value: not null } ? mimeToken.ToString() : null;

        if (content["contentType"] is JArray contentTypes &&
            contentTypes.Count > 0 &&
            !contentTypes.Any(t => string.Equals(t.ToString(), "Media", StringComparison.OrdinalIgnoreCase)) &&
            string.IsNullOrWhiteSpace(cmsMimeType))
            throw new PluginMisconfigurationException($"Content '{requestedId}' is not a downloadable media item.");

        var rawUrl = FirstNonEmpty(
            content["url"]?.ToString(),
            content.SelectToken("contentLink.url")?.ToString(),
            content["previewUrl"]?.ToString());

        if (string.IsNullOrWhiteSpace(rawUrl))
            throw new PluginMisconfigurationException($"Content '{requestedId}' does not have a downloadable media URL.");

        var absoluteUrl = ApiClient.NormalizeAbsoluteUrl(rawUrl) ?? rawUrl;
        var mediaDownload = await ApiClient.DownloadMediaBytesAsync(absoluteUrl, input.Locale);

        var cmsName = content["name"]?.ToString();
        var dispositionFileName = ExtractDispositionFileName(mediaDownload.ContentDisposition);
        var urlFileName = ExtractUrlFileName(absoluteUrl);
        var initialContentType = ResolveContentType(mediaDownload.ContentType, cmsMimeType, dispositionFileName ?? urlFileName ?? cmsName);
        var fileName = ResolveDownloadFileName(cmsName, dispositionFileName, urlFileName, initialContentType, requestedId);
        var finalContentType = ResolveContentType(mediaDownload.ContentType, cmsMimeType, fileName);

        await using var stream = new MemoryStream(mediaDownload.Bytes);
        var file = await fileManagementClient.UploadAsync(stream, finalContentType, fileName);

        return new DownloadMediaOutput
        {
            File = file,
            MediaId = content.SelectToken("contentLink.id")?.ToString() ?? requestedId,
            Guid = content.SelectToken("contentLink.guidValue")?.ToString(),
            Name = string.IsNullOrWhiteSpace(cmsName) ? fileName : cmsName,
            Url = absoluteUrl,
            ContentType = finalContentType
        };
    }

    [Action("Upload media", Description = "Upload a binary file to create a new Optimizely media item or overwrite an existing one by ID.")]
    public async Task<UploadMediaOutput> UploadMedia([ActionParameter] UploadMediaRequest input)
    {
        if (input.File is null || string.IsNullOrWhiteSpace(input.File.Name))
            throw new PluginMisconfigurationException("File is required.");
        if (string.IsNullOrWhiteSpace(input.MediaId) && string.IsNullOrWhiteSpace(input.ParentId))
            throw new PluginMisconfigurationException("Provide either a Media ID to overwrite or a Parent folder ID to create a new media file.");

        await using var fileStream = await fileManagementClient.DownloadAsync(input.File);
        var fileBytes = await fileStream.GetByteData();

        var mediaName = string.IsNullOrWhiteSpace(input.Name) ? input.File.Name : input.Name.Trim();
        var uploadFileName = ResolveUploadFileName(mediaName, input.File.Name);
        var fileContentType = ResolveContentType(input.File.ContentType, null, uploadFileName);

        JObject resultJson;
        if (!string.IsNullOrWhiteSpace(input.MediaId))
        {
            var mediaId = input.MediaId.Trim();
            var contentJson = new JObject { ["name"] = mediaName };
            if (!string.IsNullOrWhiteSpace(input.Locale))
                contentJson["language"] = new JObject { ["name"] = input.Locale.Trim() };
            if (!string.IsNullOrWhiteSpace(input.Status))
                contentJson["status"] = input.Status.Trim();

            await ApiClient.PatchMediaMultipartAsync(mediaId, contentJson, fileBytes, uploadFileName, fileContentType, input.Locale);
            resultJson = await ApiClient.GetContentAsync(mediaId, input.Locale);
        }
        else
        {
            var parentId = input.ParentId!.Trim();
            var contentJson = new JObject
            {
                ["name"] = mediaName,
                ["parentLink"] = BuildContentLink(parentId)
            };
            if (!string.IsNullOrWhiteSpace(input.ContentType))
                contentJson["contentType"] = new JArray(input.ContentType.Trim());
            if (!string.IsNullOrWhiteSpace(input.Locale))
                contentJson["language"] = new JObject { ["name"] = input.Locale.Trim() };
            if (!string.IsNullOrWhiteSpace(input.Status))
                contentJson["status"] = input.Status.Trim();

            resultJson = await ApiClient.CreateMediaMultipartAsync(contentJson, fileBytes, uploadFileName, fileContentType, input.Locale);
        }

        return new UploadMediaOutput
        {
            MediaId = resultJson.SelectToken("contentLink.id")?.ToString() ?? input.MediaId?.Trim() ?? string.Empty,
            Guid = resultJson.SelectToken("contentLink.guidValue")?.ToString(),
            Name = resultJson["name"]?.ToString() ?? mediaName,
            Url = ApiClient.NormalizeAbsoluteUrl(FirstNonEmpty(resultJson["url"]?.ToString(), resultJson.SelectToken("contentLink.url")?.ToString())),
            PreviewUrl = ApiClient.NormalizeAbsoluteUrl(resultJson["previewUrl"]?.ToString()),
            EditUrl = ApiClient.NormalizeAbsoluteUrl(resultJson["editUrl"]?.ToString()),
            Status = resultJson["status"]?.ToString()
        };
    }

    private static JObject BuildContentLink(string contentId)
    {
        if (int.TryParse(contentId, out var numericId))
            return new JObject { ["id"] = numericId };
        if (Guid.TryParse(contentId, out var guid))
            return new JObject { ["guidValue"] = guid.ToString() };

        return new JObject { ["id"] = contentId };
    }

    private static string ResolveUploadFileName(string mediaName, string originalFileName)
    {
        var originalExt = Path.GetExtension(originalFileName);
        if (string.IsNullOrWhiteSpace(originalExt))
            return mediaName;
        if (mediaName.EndsWith(originalExt, StringComparison.OrdinalIgnoreCase))
            return mediaName;

        return $"{FileNameSanitizer.Sanitize(mediaName, originalFileName)}{originalExt}";
    }

    private static string ResolveDownloadFileName(
        string? cmsName,
        string? dispositionFileName,
        string? urlFileName,
        string contentType,
        string fallbackId)
    {
        var baseName = FirstNonEmpty(cmsName, dispositionFileName, urlFileName, fallbackId) ?? fallbackId;
        var sanitized = FileNameSanitizer.Sanitize(baseName, fallbackId);

        var expectedExtension = FirstNonEmpty(
            Path.GetExtension(dispositionFileName),
            Path.GetExtension(urlFileName),
            ExtensionsByMimeType.TryGetValue(contentType, out var mimeExt) ? mimeExt : null);

        if (string.IsNullOrWhiteSpace(expectedExtension))
            return sanitized;

        var currentExtension = Path.GetExtension(sanitized);
        if (!string.IsNullOrWhiteSpace(currentExtension) && MimeTypesByExtension.ContainsKey(currentExtension))
            return sanitized;

        return $"{sanitized}{expectedExtension}";
    }

    private static string ResolveContentType(string? headerContentType, string? cmsMimeType, string? fileName)
    {
        var normalizedHeader = NormalizeMimeType(headerContentType);
        if (!string.IsNullOrWhiteSpace(normalizedHeader) &&
            !string.Equals(normalizedHeader, MediaTypeNames.Application.Octet, StringComparison.OrdinalIgnoreCase))
            return normalizedHeader;

        var normalizedCms = NormalizeMimeType(cmsMimeType);
        if (!string.IsNullOrWhiteSpace(normalizedCms) &&
            !string.Equals(normalizedCms, MediaTypeNames.Application.Octet, StringComparison.OrdinalIgnoreCase))
            return normalizedCms;

        var extension = string.IsNullOrWhiteSpace(fileName) ? null : Path.GetExtension(fileName);
        if (!string.IsNullOrWhiteSpace(extension) && MimeTypesByExtension.TryGetValue(extension, out var mapped))
            return mapped;

        return MediaTypeNames.Application.Octet;
    }

    private static string? NormalizeMimeType(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
            return null;

        var semicolonIndex = mimeType.IndexOf(';');
        var value = semicolonIndex >= 0 ? mimeType[..semicolonIndex] : mimeType;
        return value.Trim();
    }

    private static string? ExtractDispositionFileName(string? contentDisposition)
    {
        if (string.IsNullOrWhiteSpace(contentDisposition))
            return null;
        if (!ContentDispositionHeaderValue.TryParse(contentDisposition, out var parsed))
            return null;

        var candidate = FirstNonEmpty(parsed.FileNameStar, parsed.FileName)?.Trim().Trim('"');
        return string.IsNullOrWhiteSpace(candidate) ? null : Path.GetFileName(candidate);
    }

    private static string? ExtractUrlFileName(string url)
    {
        var path = Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? Uri.UnescapeDataString(uri.AbsolutePath)
            : url.Split('?')[0];
        var fileName = Path.GetFileName(path);
        return string.IsNullOrWhiteSpace(fileName) ? null : fileName;
    }

    private static string? FirstNonEmpty(params string?[] candidates) =>
        candidates.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate))?.Trim();
}
