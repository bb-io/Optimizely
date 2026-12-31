using Apps.Optimizely.Api;
using Apps.Optimizely.Models.Entities;
using Apps.Optimizely.Models.Requests;
using Apps.Optimizely.Models.Responses;
using Apps.Optimizely.Services;
using Apps.Optimizely.Utils;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Actions;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Blackbird.Applications.Sdk.Common.Invocation;
using Newtonsoft.Json.Linq;

namespace Apps.Optimizely.Actions;

[ActionList("Images")]
public class ImageActions(InvocationContext invocationContext) : Invocable(invocationContext)
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    protected virtual Client ApiClient => Client;

    [Action("Get content images", Description = "List image references on a page or block and its nested content areas, including the owner of each field.")]
    public async Task<GetContentImagesOutput> GetContentImages([ActionParameter] GetContentImagesRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.ContentId))
            throw new PluginMisconfigurationException("Content ID is required.");
        if (input.MaxDepth < 0)
            throw new PluginMisconfigurationException("Maximum reference depth must be zero or greater.");

        var areas = new OptimizelyFieldDiscoveryService().NormalizeReferenceFields(input.ReferenceFields).ToHashSet(IgnoreCase);
        var root = await ApiClient.GetContentAsync(input.ContentId.Trim(), input.Locale?.Trim());
        var locale = new OptimizelyRoundtripService().ResolveLocale(root, input.Locale?.Trim());
        var images = new List<ContentImage>();
        var media = new Dictionary<string, JObject>(IgnoreCase);
        var visited = new HashSet<string>(IgnoreCase) { GetId(root) };
        var queue = new Queue<(JObject Content, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.TryDequeue(out var current))
        {
            var (content, depth) = current;
            var ownerId = GetId(content);
            EnsureLocale(content, locale);
            foreach (var property in content.Properties().Where(p => IsField(p, "PropertyContentReference")))
            {
                if (ContentReferenceHelper.GetContentId(property.Value["value"]) is not { } id)
                    continue;
                if (!media.TryGetValue(id, out var asset))
                {
                    asset = await ApiClient.GetContentAsync(id);
                    media.Add(id, asset);
                }

                if (IsImage(asset))
                    images.Add(Describe(ownerId, locale, property.Name, asset));
            }

            if (depth >= (input.MaxDepth ?? 10))
                continue;

            // Translations omit shared areas. Only recover missing areas, never empty ones or master images.
            var fields = content.Properties().Where(p => IsField(p, "PropertyContentArea")).ToList();
            var master = (string?)content.SelectToken("masterLanguage.name");
            if (!string.IsNullOrWhiteSpace(master) && !IgnoreCase.Equals(master, locale) &&
                (areas.Count == 0 || areas.Any(name => content.Property(name, StringComparison.OrdinalIgnoreCase) == null)))
            {
                var source = await ApiClient.GetContentAsync(ownerId, master);
                fields.AddRange(source.Properties().Where(p => IsField(p, "PropertyContentArea") && content[p.Name] == null));
            }

            var children = fields.Where(p => areas.Count == 0 || areas.Contains(p.Name))
                .Select(p => p.Value["value"]).OfType<JArray>()
                .SelectMany(entries => entries.OfType<JObject>());
            foreach (var entry in children)
            {
                var childId = ContentReferenceHelper.GetContentId(entry["contentLink"]);
                if (childId == null || !visited.Add(childId))
                    continue;

                var child = await ApiClient.GetDiscoveryContentAsync(childId, locale);
                if (child == null)
                {
                    InvocationContext.Logger?.LogWarning($"Skipped unavailable content '{childId}' in '{locale}' referenced by '{ownerId}'.", []);
                    continue;
                }

                if (HasType(child, "Page") || HasType(child, "Block"))
                    queue.Enqueue((child, depth + 1));
            }
        }

        return new GetContentImagesOutput
        {
            Images = images,
            UniqueMediaIds = images.Select(image => image.MediaId).Distinct(IgnoreCase).ToArray()
        };
    }

    [Action("Update content image", Description = "Assign an existing image to a single image field on an existing page or block language version.")]
    public async Task<ContentImage> UpdateContentImage([ActionParameter] UpdateContentImageRequest input)
    {
        if (string.IsNullOrWhiteSpace(input.ContentId) || string.IsNullOrWhiteSpace(input.Locale) ||
            string.IsNullOrWhiteSpace(input.ImageField) || string.IsNullOrWhiteSpace(input.MediaId))
            throw new PluginMisconfigurationException("Content ID, locale, image field and media ID are required.");

        var locale = input.Locale.Trim();
        var owner = await ApiClient.GetContentAsync(input.ContentId.Trim(), locale);
        EnsureLocale(owner, locale);
        var ownerId = GetId(owner);
        var property = owner.Property(input.ImageField.Trim(), StringComparison.OrdinalIgnoreCase);
        if (property?.Value is not JObject field || (string?)field["propertyDataType"] != "PropertyContentReference")
            throw new PluginMisconfigurationException($"'{input.ImageField}' is not a single content reference on '{ownerId}' ({locale}). Check the field name and that it is culture-specific.");

        var asset = await ApiClient.GetContentAsync(input.MediaId.Trim());
        if (!IsImage(asset))
            throw new PluginMisconfigurationException($"Media '{input.MediaId}' is not an image.");

        var image = Describe(ownerId, locale, property.Name, asset);
        var previousId = ContentReferenceHelper.GetContentId(field["value"]);
        if (IgnoreCase.Equals(previousId, image.MediaId))
            return image;
        if (previousId != null && !IsImage(await ApiClient.GetContentAsync(previousId)))
            throw new PluginMisconfigurationException($"Field '{property.Name}' currently references non-image content.");

        // Send only the new identity. URLs, work IDs and GUIDs from the old reference must not be reused.
        var link = (JObject)asset["contentLink"]!;
        var replacement = new JObject { ["id"] = link["id"]!.DeepClone() };
        if (!string.IsNullOrWhiteSpace((string?)link["providerName"]))
            replacement["providerName"] = link["providerName"]!.DeepClone();

        await ApiClient.PatchContentAsync(ownerId, locale, new JObject
        {
            ["language"] = new JObject { ["name"] = locale },
            [property.Name] = new JObject { ["value"] = replacement }
        });

        var saved = await ApiClient.GetContentAsync(ownerId, locale);
        EnsureLocale(saved, locale);
        if (!IgnoreCase.Equals(ContentReferenceHelper.GetContentId(saved[property.Name]?["value"]), image.MediaId))
            throw new PluginApplicationException($"Optimizely did not return the requested image for '{property.Name}' on '{ownerId}' ({locale}) after the update.");

        return image;
    }

    private ContentImage Describe(string ownerId, string locale, string field, JObject asset)
        => new()
        {
            ContentId = ownerId,
            Locale = locale,
            ImageField = field,
            MediaId = GetId(asset),
            MediaName = (string?)asset["name"] ?? string.Empty,
            Url = ApiClient.NormalizeAbsoluteUrl((string?)asset["url"] ?? (string?)asset.SelectToken("contentLink.url"))
        };

    private static bool IsField(JProperty property, string type)
        => property.Value is JObject field && (string?)field["propertyDataType"] == type;

    private static string GetId(JObject content)
        => ContentReferenceHelper.GetContentId(content["contentLink"])
           ?? throw new PluginApplicationException("Optimizely returned content without an ID.");

    private static bool HasType(JObject content, string type)
        => content["contentType"] is JArray types && types.Any(t => IgnoreCase.Equals((string?)t, type));

    private static bool IsImage(JObject content)
    {
        var mime = content["mimeType"] is JObject field ? field["value"] : content["mimeType"];
        return HasType(content, "Image") || mime?.ToString().StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static void EnsureLocale(JObject content, string locale)
    {
        if (!IgnoreCase.Equals((string?)content.SelectToken("language.name"), locale))
            throw new PluginMisconfigurationException($"Content '{GetId(content)}' did not resolve to '{locale}'. Create the language version first.");
    }
}
