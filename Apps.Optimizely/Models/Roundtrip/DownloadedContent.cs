using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Apps.Optimizely.Models.Roundtrip;

public record DownloadedContent(
    [property: JsonProperty("contentId")] string ContentId,
    [property: JsonProperty("locale")] string Locale,
    [property: JsonProperty("content")] JObject Content,
    [property: JsonProperty("references")] IReadOnlyCollection<DownloadedReference> References,
    [property: JsonIgnore] IReadOnlyCollection<RoundtripReferenceField> ReferenceFields);

public record DownloadedReference(
    [property: JsonProperty("contentId")] string ContentId,
    [property: JsonProperty("referenceField")] string ReferenceField,
    [property: JsonProperty("content")] JObject Content);
