using System.Text.RegularExpressions;
using Apps.Optimizely.Api;
using Apps.Optimizely.Models.Dtos;
using Apps.Optimizely.Models.Entities;
using Apps.Optimizely.Models.Roundtrip;
using Apps.Optimizely.Utils;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Apps.Optimizely.Services;

public class OptimizelyContentService
{
    private const int DefaultMaxDepth = 5;
    private const int ConcurrentFetchLimit = 5;
    private readonly Client _client;

    public OptimizelyContentService(Client client)
    {
        _client = client;
    }

    public async Task<List<ContentItemEntity>> SearchContentAsync(SearchContentFilters filters, CancellationToken cancellationToken = default)
    {
        var normalizedFilters = NormalizeFilters(filters);
        if (normalizedFilters.MaxDepth == 0 || normalizedFilters.MaxResults == 0)
        {
            return [];
        }

        var results = new List<ContentItemEntity>();
        var visitedIds = new HashSet<int> { normalizedFilters.RootContentId };
        var currentLevel = new List<int> { normalizedFilters.RootContentId };
        using var semaphore = new SemaphoreSlim(ConcurrentFetchLimit, ConcurrentFetchLimit);

        for (var depth = 0; depth < normalizedFilters.MaxDepth && currentLevel.Count > 0; depth++)
        {
            if (HasReachedMaxResults(results.Count, normalizedFilters.MaxResults))
            {
                break;
            }

            var childBatches = await FetchChildrenAsync(currentLevel, semaphore, cancellationToken);
            var nextLevel = new List<int>();

            foreach (var child in childBatches.SelectMany(batch => batch))
            {
                var childId = child.ContentLink?.Id;
                if (childId is null || childId <= 0 || !visitedIds.Add(childId.Value))
                {
                    continue;
                }

                if (MatchesFilters(child, normalizedFilters))
                {
                    results.Add(ContentItemEntity.FromDto(child));
                    if (HasReachedMaxResults(results.Count, normalizedFilters.MaxResults))
                    {
                        break;
                    }
                }

                if (depth + 1 < normalizedFilters.MaxDepth)
                {
                    nextLevel.Add(childId.Value);
                }
            }

            currentLevel = nextLevel;
        }

        return TrimResults(results, normalizedFilters.MaxResults);
    }

    public async Task<List<LanguageEntity>> GetLanguagesAsync(CancellationToken cancellationToken = default)
    {
        var languages = await _client.GetLanguagesAsync(cancellationToken);
        return languages
            .GroupBy(language => language.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => LanguageEntity.FromDto(group.First()))
            .OrderBy(language => language.DisplayName)
            .ToList();
    }

    public Task<JObject> GetContentAsync(string contentId, string? locale = null, CancellationToken cancellationToken = default)
        => _client.GetContentAsync(contentId, locale, cancellationToken);

    public async Task<OptimizelyLanguageDto> GetLanguageAsync(JObject content, string locale, CancellationToken cancellationToken = default)
    {
        var existingLanguage = content["existingLanguages"]?
            .Children()
            .Select(token => token.ToObject<OptimizelyLanguageDto>())
            .FirstOrDefault(language => language?.Name?.Equals(locale, StringComparison.OrdinalIgnoreCase) == true);

        if (existingLanguage is not null)
        {
            return existingLanguage;
        }

        var languages = await _client.GetLanguagesAsync(cancellationToken);
        var siteLanguage = languages.FirstOrDefault(language => language.Name?.Equals(locale, StringComparison.OrdinalIgnoreCase) == true)
                           ?? throw new InvalidOperationException($"Language '{locale}' was not found in Optimizely.");

        return new OptimizelyLanguageDto
        {
            Name = siteLanguage.Name,
            DisplayName = siteLanguage.DisplayName,
            Link = siteLanguage.EffectiveLink
        };
    }

    public async Task<DownloadedContent> GetDownloadContentAsync(string contentId, string? locale,
        IEnumerable<string>? referenceFields, Action<string> logWarning, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(contentId))
            throw new PluginMisconfigurationException("Content ID is required.");

        var content = await GetContentAsync(contentId, locale, cancellationToken);
        var rootId = ContentReferenceHelper.GetContentId(content["contentLink"]) ?? contentId;
        var resolvedLocale = new OptimizelyRoundtripService().ResolveLocale(content, locale);
        var selected = new OptimizelyFieldDiscoveryService().NormalizeReferenceFields(referenceFields);
        var references = new List<DownloadedReference>();
        var payloads = new List<RoundtripReferenceField>();
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rootId };
        var pending = new Queue<JObject>();
        pending.Enqueue(content);
        JObject? fallback = null;

        while (pending.TryDequeue(out var entry))
        {
            var isRoot = ReferenceEquals(entry, content);
            foreach (var path in selected)
            {
                var ids = GetReferenceIds(entry, path).ToArray();
                var source = entry;
                if (ids.Length == 0 && isRoot && !string.IsNullOrWhiteSpace(locale))
                {
                    fallback ??= await GetContentAsync(rootId, null, cancellationToken);
                    source = fallback;
                    ids = GetReferenceIds(source, path).ToArray();
                }
                if (ids.Length == 0)
                    continue;

                found.Add(path);
                if (isRoot && source[path] is JObject field)
                    payloads.Add(new RoundtripReferenceField { Path = path, Value = field });

                foreach (var id in ids.Where(visited.Add))
                {
                    var child = await GetReferenceContentAsync(id, resolvedLocale, cancellationToken);
                    var childId = ContentReferenceHelper.GetContentId(child["contentLink"]) ?? id;
                    references.Add(new DownloadedReference(childId, path, child));
                    pending.Enqueue(child);
                }
            }
        }

        // A selected path may first appear on a deeply nested block.
        foreach (var path in selected.Where(path => !found.Contains(path)))
            logWarning($"Reference field '{path}' has no entries on content '{rootId}' ({resolvedLocale}) or its referenced entries. Skipping it.");

        return new DownloadedContent(rootId, resolvedLocale, content, references, payloads);
    }

    private async Task<JObject> GetReferenceContentAsync(string referenceId, string? locale, CancellationToken cancellationToken)
    {
        var referenceSourceContent = await _client.GetContentAsync(referenceId, null, cancellationToken);
        return !string.IsNullOrWhiteSpace(locale) && HasLanguage(referenceSourceContent, locale)
            ? await _client.GetContentAsync(referenceId, locale, cancellationToken)
            : referenceSourceContent;
    }

    public async Task<IReadOnlyCollection<string>> GetReferenceFieldPathsAsync(JObject content, CancellationToken cancellationToken = default)
    {
        var fieldDiscoveryService = new OptimizelyFieldDiscoveryService();
        var fieldPaths = new HashSet<string>(fieldDiscoveryService.GetReferenceFieldPaths(content), StringComparer.OrdinalIgnoreCase);
        var referenceIds = fieldPaths
            .Where(path => content[path]?["propertyDataType"]?.ToString() == "PropertyContentArea")
            .SelectMany(path => GetReferenceIds(content, path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var referenceId in referenceIds)
        {
            if (await TryGetContentSkippingBrokenReferenceAsync(referenceId, cancellationToken) is { } referenceContent)
            {
                fieldPaths.UnionWith(fieldDiscoveryService.GetReferenceFieldPaths(referenceContent));
            }
        }

        return fieldPaths.OrderBy(path => path).ToArray();
    }

    private async Task<JObject?> TryGetContentSkippingBrokenReferenceAsync(string referenceId, CancellationToken cancellationToken)
    {
        try
        {
            return await _client.GetContentAsync(referenceId, null, cancellationToken);
        }
        catch (PluginApplicationException)
        {
            return null;
        }
    }

    public void FillEmptyProperties(JObject patch, JObject sourceContent, JObject targetContent)
    {
        foreach (var property in sourceContent.Properties())
        {
            if (patch[property.Name] is not null || IsExcludedFromCreatePayload(property.Name))
            {
                continue;
            }

            if (property.Value is not JObject sourceField ||
                sourceField["propertyDataType"]?.ToString() == "PropertyCategory" ||
                IsEmptyValue(sourceField["value"]))
            {
                continue;
            }

            if (targetContent[property.Name] is not JObject targetField || !IsEmptyValue(targetField["value"]))
            {
                continue;
            }

            patch[property.Name] = new JObject { ["value"] = sourceField["value"]!.DeepClone() };
        }
    }

    private static bool IsEmptyValue(JToken? value)
        => value is null ||
           value.Type == JTokenType.Null ||
           (value.Type == JTokenType.String && string.IsNullOrEmpty(value.Value<string>()));

    public IReadOnlyCollection<RoundtripReferenceField> FilterBranchSpecificReferenceFields(JObject targetContent, IEnumerable<RoundtripReferenceField> referenceFields)
    {
        return referenceFields
            .Where(referenceField => targetContent[referenceField.Path] is not null)
            .ToArray();
    }

    public async Task UpdateLanguageBranchAsync(string contentId, string locale, JObject patch, CancellationToken cancellationToken = default)
    {
        try
        {
            await _client.PatchContentAsync(contentId, locale, patch, cancellationToken);
        }
        catch (PluginApplicationException ex) when (RequiredPropertyErrorRegex.IsMatch(ex.Message))
        {
            var targetContent = await _client.GetContentAsync(contentId, locale, cancellationToken);
            var contentGuid = targetContent.SelectToken("contentLink.guidValue")?.ToString()
                              ?? throw new PluginMisconfigurationException($"Content '{contentId}' is missing contentLink.guidValue.");

            await _client.PutContentAsync(contentGuid, BuildReplaceLanguageBranchPayload(targetContent, patch), cancellationToken);
        }
    }

    private static readonly Regex RequiredPropertyErrorRegex = new("^Property '.+' is required\\.$", RegexOptions.Compiled);

    private static JObject BuildReplaceLanguageBranchPayload(JObject targetContent, JObject patch)
    {
        var payload = (JObject)targetContent.DeepClone();
        foreach (var propertyName in new[] { "existingLanguages", "masterLanguage", "url", "changed", "created", "saved", "startPublish", "stopPublish", "previewUrl", "editUrl" })
        {
            payload.Remove(propertyName);
        }

        payload.Merge(patch, new JsonMergeSettings
        {
            MergeArrayHandling = MergeArrayHandling.Replace,
            MergeNullValueHandling = MergeNullValueHandling.Merge
        });

        return payload;
    }

    public bool HasLanguage(JObject content, string locale)
    {
        return content["existingLanguages"]?
            .Children()
            .Any(token => token["name"]?.ToString().Equals(locale, StringComparison.OrdinalIgnoreCase) == true) == true;
    }

    public JObject BuildCreateLanguageBranchPayload(JObject sourceContent, RoundtripReferenceEntryDocument referenceEntry, string locale, OptimizelyLanguageDto language)
    {
        var payload = new JObject
        {
            ["contentLink"] = sourceContent["contentLink"]?.DeepClone(),
            ["name"] = referenceEntry.Fields.FirstOrDefault(field => field.Path == "name") is { } nameField
                ? JToken.FromObject(nameField.Value)
                : sourceContent["name"]?.DeepClone(),
            ["language"] = new JObject
            {
                ["link"] = language.EffectiveLink is null ? JValue.CreateNull() : JToken.FromObject(language.EffectiveLink),
                ["displayName"] = language.DisplayName,
                ["name"] = locale
            },
            ["contentType"] = sourceContent["contentType"]?.DeepClone(),
            ["parentLink"] = sourceContent["parentLink"]?.DeepClone(),
            ["routeSegment"] = sourceContent["routeSegment"]?.DeepClone(),
            ["status"] = sourceContent["status"]?.DeepClone()
        };

        foreach (var property in sourceContent.Properties())
        {
            if (IsExcludedFromCreatePayload(property.Name))
            {
                continue;
            }

            if (property.Value is not JObject fieldObject)
            {
                continue;
            }

            var propertyDataType = fieldObject["propertyDataType"]?.ToString();
            if (propertyDataType == "PropertyCategory")
            {
                continue;
            }

            var value = fieldObject["value"];
            if (value is null || value.Type == JTokenType.Null)
            {
                continue;
            }

            payload[property.Name] = new JObject { ["value"] = value.DeepClone() };
        }

        var patch = new OptimizelyRoundtripService().BuildPatch(new RoundtripContentDocument
        {
            ContentId = referenceEntry.ContentId,
            OriginalJson = referenceEntry.OriginalJson,
            Fields = referenceEntry.Fields
        }, language);

        foreach (var property in patch.Properties().Where(property => property.Name != "language"))
        {
            payload[property.Name] = property.Value.DeepClone();
        }

        return payload;
    }

    private static IEnumerable<string> GetReferenceIds(JObject content, string referenceField)
    {
        if (!JsonPathHelper.TryGetValue(content, $"{referenceField}.value", out var value))
            yield break;

        if (value is JObject obj && ContentReferenceHelper.GetContentId(obj) is { } singleReferenceId)
            yield return singleReferenceId;

        if (value is not JArray array)
            yield break;

        foreach (var item in array.OfType<JObject>())
        {
            var referenceId = ContentReferenceHelper.GetContentId(item["contentLink"]) ?? ContentReferenceHelper.GetContentId(item);
            if (referenceId != null)
                yield return referenceId;
        }
    }

    public JObject BuildCreateLanguageBranchPayload(JObject sourceContent, RoundtripContentDocument document, string locale, OptimizelyLanguageDto language)
        => BuildCreateLanguageBranchPayload(sourceContent, new RoundtripReferenceEntryDocument
        {
            ContentId = document.ContentId,
            OriginalJson = document.OriginalJson,
            Fields = document.Fields
        }, locale, language);

    // Commerce requires a unique SEO URL across all languages, so a branch must not reuse the source value.
    // Optimizely generates one for the new branch when it is omitted.
    private static bool IsExcludedFromCreatePayload(string propertyName)
    {
        return propertyName.Equals("seoUri", StringComparison.OrdinalIgnoreCase) ||
               propertyName is
            "contentLink" or
            "language" or
            "existingLanguages" or
            "masterLanguage" or
            "url" or
            "changed" or
            "created" or
            "startPublish" or
            "stopPublish" or
            "saved" or
            "previewUrl" or
            "editUrl" or
            "blackbirdReferenceField";
    }

    private async Task<List<OptimizelyContentSummaryDto>[]> FetchChildrenAsync(IEnumerable<int> parentIds, SemaphoreSlim semaphore, CancellationToken cancellationToken)
    {
        var fetchTasks = parentIds.Select(async parentId =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                return await _client.GetChildrenAsync(parentId.ToString(), cancellationToken);
            }
            finally
            {
                semaphore.Release();
            }
        });

        return await Task.WhenAll(fetchTasks);
    }

    private static NormalizedSearchContentFilters NormalizeFilters(SearchContentFilters filters)
    {
        if (string.IsNullOrWhiteSpace(filters.RootContentId) ||
            !int.TryParse(filters.RootContentId, out var rootContentId) ||
            rootContentId <= 0)
        {
            throw new PluginMisconfigurationException("Root content ID is required and must be a positive integer.");
        }

        if (filters.MaxDepth is < 0)
        {
            throw new PluginMisconfigurationException("Max depth must be zero or greater.");
        }

        if (filters.MaxResults is < 0)
        {
            throw new PluginMisconfigurationException("Max results must be zero or greater.");
        }

        return new NormalizedSearchContentFilters(
            rootContentId,
            filters.ContentReferenceGuid?.Trim(),
            filters.ContentType?.Trim(),
            filters.NameContains?.Trim(),
            filters.CategoryId,
            filters.Locale?.Trim(),
            filters.PublishedAfter,
            filters.PublishedBefore,
            filters.IncludeUnpublished ?? false,
            filters.MaxDepth ?? DefaultMaxDepth,
            filters.MaxResults);
    }

    private static bool MatchesFilters(OptimizelyContentSummaryDto content, NormalizedSearchContentFilters filters)
    {
        if (!string.IsNullOrWhiteSpace(filters.ContentReferenceGuid) &&
            !string.Equals(content.ContentLink?.GuidValue, filters.ContentReferenceGuid, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(filters.ContentType) &&
            (content.ContentType?.Any(type => type.Equals(filters.ContentType, StringComparison.OrdinalIgnoreCase)) != true))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(filters.NameContains) &&
            (content.Name?.Contains(filters.NameContains, StringComparison.OrdinalIgnoreCase) != true))
        {
            return false;
        }

        if (filters.CategoryId.HasValue &&
            (content.Category?.Value?.Contains(filters.CategoryId.Value) != true))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(filters.Locale) &&
            (content.ExistingLanguages?.Any(language => language.Name?.Contains(filters.Locale, StringComparison.OrdinalIgnoreCase) == true) != true))
        {
            return false;
        }

        if (filters.PublishedAfter.HasValue &&
            (!content.StartPublish.HasValue || content.StartPublish.Value < filters.PublishedAfter.Value))
        {
            return false;
        }

        if (filters.PublishedBefore.HasValue &&
            (!content.StartPublish.HasValue || content.StartPublish.Value > filters.PublishedBefore.Value))
        {
            return false;
        }

        if (!filters.IncludeUnpublished &&
            !string.Equals(content.Status, "Published", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static bool HasReachedMaxResults(int resultCount, int? maxResults)
        => maxResults.HasValue && resultCount >= maxResults.Value;

    private static List<ContentItemEntity> TrimResults(List<ContentItemEntity> results, int? maxResults)
        => maxResults.HasValue ? results.Take(maxResults.Value).ToList() : results;

    private sealed record NormalizedSearchContentFilters(
        int RootContentId,
        string? ContentReferenceGuid,
        string? ContentType,
        string? NameContains,
        int? CategoryId,
        string? Locale,
        DateTime? PublishedAfter,
        DateTime? PublishedBefore,
        bool IncludeUnpublished,
        int MaxDepth,
        int? MaxResults);
}

public record SearchContentFilters
{
    public string RootContentId { get; init; } = string.Empty;

    public string? ContentReferenceGuid { get; init; }

    public string? ContentType { get; init; }

    public string? NameContains { get; init; }

    public int? CategoryId { get; init; }

    public string? Locale { get; init; }

    public DateTime? PublishedAfter { get; init; }

    public DateTime? PublishedBefore { get; init; }

    public bool? IncludeUnpublished { get; init; }

    public int? MaxDepth { get; init; }

    public int? MaxResults { get; init; }
}
