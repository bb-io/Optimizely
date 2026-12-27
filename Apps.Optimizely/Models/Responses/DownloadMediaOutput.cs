using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Files;

namespace Apps.Optimizely.Models.Responses;

public class DownloadMediaOutput
{
    public FileReference File { get; set; } = default!;

    [Display("Media ID")]
    public string MediaId { get; set; } = string.Empty;

    [Display("GUID")]
    public string? Guid { get; set; }

    [Display("Name")]
    public string Name { get; set; } = string.Empty;

    [Display("URL")]
    public string? Url { get; set; }

    [Display("Content type")]
    public string? ContentType { get; set; }
}
