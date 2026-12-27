using Blackbird.Applications.Sdk.Common;

namespace Apps.Optimizely.Models.Responses;

public class UploadMediaOutput
{
    [Display("Media ID")]
    public string MediaId { get; set; } = string.Empty;

    [Display("GUID")]
    public string? Guid { get; set; }

    [Display("Name")]
    public string Name { get; set; } = string.Empty;

    [Display("URL")]
    public string? Url { get; set; }

    [Display("Preview URL")]
    public string? PreviewUrl { get; set; }

    [Display("Edit URL")]
    public string? EditUrl { get; set; }

    [Display("Status")]
    public string? Status { get; set; }
}
