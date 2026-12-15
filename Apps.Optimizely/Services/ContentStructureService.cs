using System.Text.RegularExpressions;
using Apps.Optimizely.Models.Requests;
using Apps.Optimizely.Models.Responses;
using Apps.Optimizely.Utils;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Newtonsoft.Json.Linq;
using Mode = Apps.Optimizely.DataSourceHandlers.ReferenceDiscoveryDataHandler;

namespace Apps.Optimizely.Services;

public class ContentStructureService(Func<string, string?, Task<JObject?>> fetch)
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private const string DepthLimit = "Depth limit";
    private const string ItemLimit = "Item limit";
    private const string Missing = "Unavailable";
    private const string Invalid = "Missing reference ID";

    // The API describes storage types, not translation policy. Keep uncertain strings visible for review.
    private static readonly HashSet<string> ReviewNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "sku", "code", "feed", "validators", "satisfiedAction", "salesforceFieldName", "predefinedValue",
        "iframeSource", "contentAssetsIdStorage", "availability", "itemCondition", "shownSpecifications",
        "metadataAttribute", "weightBase", "lengthBase", "owner", "internalRangeName", "sourceName", "formEloquaFormName"
    };

    private static readonly Regex TechnicalField = new(
        @"(?:Id|ID|Guid|Url|Uri|Endpoint|Scripts?|Identifier|Code|Currency|Language|RetentionPeriod|ApplicableAnswers|LayoutOption|UTMCampaign|CookieWrite|Cta)$|Range(?:Metric|Imperial)?_",
        RegexOptions.CultureInvariant);

    public async Task<ContentStructureReport> AnalyzeAsync(AnalyzeContentStructureRequest input)
    {
        var ids = input.ContentIds?.Select(id => id?.Trim() ?? "").Distinct(IgnoreCase).ToArray() ?? [];
        if (ids.Length == 0 || ids.Any(string.IsNullOrEmpty))
            throw new PluginMisconfigurationException("Provide at least one content ID and remove any empty IDs.");

        var mode = input.ReferenceDiscovery ?? Mode.ContentAreas;
        var maxDepth = input.MaxDepth ?? 10;
        var maxItems = input.MaxReferencedItems ?? 500;
        var locale = string.IsNullOrWhiteSpace(input.Locale) ? null : input.Locale.Trim();
        var discovery = new OptimizelyFieldDiscoveryService();
        var selected = discovery.NormalizeReferenceFields(input.ReferenceFields).ToHashSet(IgnoreCase);
        var excluded = discovery.NormalizeReferenceFields(input.ExcludedReferenceFields).ToHashSet(IgnoreCase);
        var providers = (input.ExcludedProviders ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToHashSet(IgnoreCase);
        if (mode is not (Mode.Selected or Mode.ContentAreas or Mode.All))
            throw new PluginMisconfigurationException("Choose a valid reference discovery mode.");
        if (mode == Mode.Selected && selected.Count == 0)
            throw new PluginMisconfigurationException("Provide reference fields when using Selected fields.");
        if (maxDepth < 0 || maxItems < 0)
            throw new PluginMisconfigurationException("Maximum reference depth and maximum referenced items must be zero or greater.");

        var report = new ContentStructureReport
        {
            Settings = new { locale, mode, maxDepth, maxReferencedItems = maxItems, selected, excluded, providers, skipUnavailableReferences = input.SkipUnavailableReferences == true }
        };
        var cache = new Dictionary<string, DiscoveryItem?>(IgnoreCase);
        var items = new Dictionary<string, DiscoveryItem>(IgnoreCase);
        var references = new HashSet<string>(IgnoreCase);
        var warnings = new HashSet<string>();
        var skipped = new List<DiscoverySkip>();

        async Task<DiscoveryItem?> LoadAsync(string id, string? language)
        {
            var key = Key(id, language);
            if (cache.TryGetValue(key, out var cached))
                return cached;

            var json = await fetch(id, language);
            var item = json is null ? null : ReadDiscoveryItem(json);
            cache[key] = item;
            if (item != null)
            {
                var resolved = Key(item.Id, item.Locale);
                cache[resolved] = item;
                items[resolved] = item;
            }
            return item;
        }

        foreach (var rootId in ids)
        {
            var root = await LoadAsync(rootId, locale);
            var result = new RootCoverage(rootId, root?.Id, root?.Locale);
            report.Roots.Add(result);
            if (root == null)
            {
                if (input.SkipUnavailableReferences != true)
                    throw new PluginApplicationException($"Root content '{rootId}' was not found.");

                result.Complete = false;
                warnings.Add($"Root content '{rootId}' was not found.");
                continue;
            }

            var language = locale ?? root.Locale;
            var seen = new Dictionary<string, string>(IgnoreCase) { [root.Id] = "Resolved", [rootId] = "Resolved" };
            var queue = new Queue<(DiscoveryItem Item, int Depth)>();
            queue.Enqueue((root, 0));
            var attempted = 0;
            while (queue.TryDequeue(out var current))
            {
                var (parent, depth) = current;
                if (language != null && !IgnoreCase.Equals(language, parent.Locale))
                {
                    warnings.Add($"Content '{parent.Id}' used '{parent.Locale ?? "unknown"}' instead of '{language}' for root '{rootId}'.");
                    result.Complete = false;
                }

                foreach (var link in parent.Links)
                {
                    var target = link.TargetId;
                    string status;
                    if (excluded.Contains(link.Field))
                        status = "Excluded field";
                    else if (link.Provider != null && providers.Contains(link.Provider))
                        status = "Excluded provider";
                    else if ((mode == Mode.Selected && !selected.Contains(link.Field)) || (mode == Mode.ContentAreas && !link.IsArea))
                        status = "Outside discovery mode";
                    else if (target == null)
                        status = Invalid;
                    else if (seen.TryGetValue(target, out var previous))
                        status = previous == Missing ? Missing : "Already visited";
                    else if (depth >= maxDepth)
                        status = DepthLimit;
                    else if (attempted >= maxItems)
                        status = ItemLimit;
                    else
                    {
                        attempted++;
                        var child = await LoadAsync(target, language);
                        if (child == null && language != null)
                            child = await LoadAsync(target, null);

                        if (child == null && input.SkipUnavailableReferences != true)
                            throw new PluginApplicationException($"Reference '{target}' in '{parent.Id}' field '{link.Field}' was not found.");

                        status = child == null ? Missing : "Resolved";
                        seen[target] = status;
                        if (child != null)
                        {
                            seen[child.Id] = status;
                            references.Add(Key(child.Id, child.Locale));
                            queue.Enqueue((child, depth + 1));
                            result.References++;
                        }
                    }

                    report.Links.Add(new(rootId, parent.Id, link.Field, target, depth + 1, status));
                    if (status is DepthLimit or ItemLimit or Missing or Invalid)
                    {
                        result.Complete = false;
                        result.SkippedLinks++;
                        skipped.Add(new(rootId, parent.Id, link.Field, target, status));
                    }
                }
            }
        }

        return Summarize(report, items.Values, references.Count, skipped, warnings, mode == Mode.Selected ? selected : []);
    }

    private static DiscoveryItem ReadDiscoveryItem(JObject content)
    {
        var id = ContentReferenceHelper.GetContentId(content["contentLink"])
                 ?? throw new PluginApplicationException("Optimizely returned content without an ID.");
        var locale = (string?)content.SelectToken("language.name") ?? (string?)content.SelectToken("masterLanguage.name");
        var types = content["contentType"];
        var item = new DiscoveryItem(id, locale, (types is JArray ? types.Last : types)?.ToString() ?? "Unknown", [], []);
        CollectFields(item, content, "");
        return item;
    }

    private static void CollectFields(DiscoveryItem item, JObject container, string prefix)
    {
        foreach (var property in container.Properties())
        {
            if (property.Value is not JObject field)
                continue;

            var path = prefix + property.Name;
            var type = (string?)field["propertyDataType"];
            var value = field["value"];
            if (type == "PropertyBlock" || (type is null && value is null))
            {
                CollectFields(item, field, path + ".");
                continue;
            }

            var populated = value is not null && value.Type != JTokenType.Null &&
                            (value is not JArray array || array.Count > 0) &&
                            (value.Type != JTokenType.String || !string.IsNullOrWhiteSpace((string?)value));
            var area = type == "PropertyContentArea" ||
                       type is null && value is JArray entries && entries.OfType<JObject>().Any(x => x["contentLink"] is JObject);
            if (area || type is "PropertyContentReference" or "PropertyContentReferenceList" ||
                value is JObject single && single["id"] != null ||
                value is JArray values && values.OfType<JObject>().Any(x => x["contentLink"] is JObject || x["id"] != null))
            {
                item.Fields.Add(new(path, type ?? "Reference", "Reference", populated));
                if (!populated)
                    continue;

                IEnumerable<JToken> targets = value is JArray list ? list : [value!];
                foreach (var target in targets)
                {
                    var link = target as JObject;
                    link = link?["contentLink"] as JObject ?? link;
                    item.Links.Add(new(path, ContentReferenceHelper.GetContentId(link), (string?)link?["providerName"], area));
                }
                continue;
            }

            var textArray = value is JArray strings && strings.Count > 0 && strings.All(x => x.Type == JTokenType.String);
            if (type is not ("PropertyLongString" or "PropertyString" or "PropertyXhtmlString" or "PropertyUrl") && value?.Type != JTokenType.String && !textArray)
                continue;

            var review = ReviewNames.Contains(property.Name) || TechnicalField.IsMatch(property.Name) || type == "PropertyUrl" ||
                         (populated && !textArray && (value!.Type != JTokenType.String || Guid.TryParse(value.ToString(), out _) ||
                                        Uri.TryCreate(value.ToString(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "tel"));
            item.Fields.Add(new(path + ".value", type ?? (textArray ? "StringArray" : "String"), review ? "Review" : "Text", populated));
        }
    }

    private static ContentStructureReport Summarize(ContentStructureReport report, IReadOnlyCollection<DiscoveryItem> items,
        int referenceCount, List<DiscoverySkip> skipped, HashSet<string> warnings, IEnumerable<string> selected)
    {
        var fields = items.SelectMany(item => item.Fields.Select(field => (item, field)));
        report.Fields = fields.GroupBy(x => (x.field.Path, x.field.Type, x.field.Kind))
            .OrderBy(g => g.Key.Path, StringComparer.Ordinal).ThenBy(g => g.Key.Type)
            .Select(g => new FieldCoverage(g.Key.Path, g.Key.Type, g.Key.Kind, g.Count(), g.Count(x => x.field.Populated),
                g.OrderByDescending(x => x.field.Populated).First().item.Id, Paths(g.Select(x => x.item.ContentType))))
            .ToArray();
        report.Items = items.Select(x => new ItemCoverage(x.Id, x.Locale, x.ContentType)).ToArray();
        var referencePaths = Paths(report.Fields.Where(f => f.Kind == "Reference").Select(f => f.Path));
        var review = Paths(report.Fields.Where(f => f.Kind == "Review").Select(f => f.Path));
        foreach (var field in selected.Except(referencePaths, IgnoreCase))
            warnings.Add($"Selected reference field '{field}' was not found on any analyzed item.");

        foreach (var group in skipped.GroupBy(s => s.Reason))
            warnings.Add($"{group.Key} affected {group.Count()} reference links. See skipped references for details.");

        report.Summary = new AnalyzeContentStructureOutput
        {
            RootsRequested = report.Roots.Count,
            RootsAnalyzed = report.Roots.Count(r => r.ContentId != null),
            DiscoveryComplete = report.Roots.All(r => r.Complete),
            IncompleteRootIds = report.Roots.Where(r => !r.Complete).Select(r => r.RequestedId).ToArray(),
            UnavailableRootIds = report.Roots.Where(r => r.ContentId == null).Select(r => r.RequestedId).ToArray(),
            ReferencedItemsDownloaded = referenceCount,
            ReferenceFields = referencePaths,
            FollowedReferenceFields = Paths(report.Links.Where(l => l.Status is "Resolved" or "Already visited").Select(l => l.Field)),
            LocalizableFields = Paths(report.Fields.Where(f => f.Kind == "Text").Select(f => f.Path).Except(review)),
            PopulatedLocalizableFields = Paths(report.Fields.Where(f => f.Kind == "Text" && f.Populated > 0).Select(f => f.Path).Except(review)),
            FieldsToReview = review,
            DepthLimitReached = skipped.Any(s => s.Reason == DepthLimit),
            ItemLimitReached = skipped.Any(s => s.Reason == ItemLimit),
            ExcludedLinks = report.Links.Count(l => l.Status is "Excluded field" or "Excluded provider" or "Outside discovery mode"),
            SkippedReferences = skipped.ToArray(),
            Warnings = warnings.ToArray()
        };
        return report;
    }

    private static string Key(string id, string? locale) => $"{id}\n{locale}";
    private static string[] Paths(IEnumerable<string> paths) => paths.Distinct().Order(StringComparer.Ordinal).ToArray();
}

internal record DiscoveryField(string Path, string Type, string Kind, bool Populated);
internal record DiscoveryLink(string Field, string? TargetId, string? Provider, bool IsArea);
internal record DiscoveryItem(string Id, string? Locale, string ContentType, List<DiscoveryField> Fields, List<DiscoveryLink> Links);

public class ContentStructureReport
{
    public required object Settings { get; init; }
    public AnalyzeContentStructureOutput Summary { get; set; } = null!;
    public List<RootCoverage> Roots { get; } = [];
    public List<LinkCoverage> Links { get; } = [];
    public FieldCoverage[] Fields { get; set; } = [];
    public ItemCoverage[] Items { get; set; } = [];
}

public record RootCoverage(string RequestedId, string? ContentId, string? Locale)
{
    public bool Complete { get; set; } = true;
    public int References { get; set; }
    public int SkippedLinks { get; set; }
}

public record LinkCoverage(string RootId, string ParentId, string Field, string? TargetId, int Depth, string Status);
public record FieldCoverage(string Path, string Type, string Kind, int Occurrences, int Populated, string ExampleId, string[] ContentTypes);
public record ItemCoverage(string Id, string? Locale, string ContentType);
