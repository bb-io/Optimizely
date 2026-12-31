using Blackbird.Applications.Sdk.Common;

namespace Apps.Optimizely.Models.Entities;

public class ContentImage
{
    [Display("Content ID", Description = "Page or block that owns this image field.")]
    public string ContentId { get; set; } = string.Empty;

    public string Locale { get; set; } = string.Empty;

    [Display("Image field")]
    public string ImageField { get; set; } = string.Empty;

    [Display("Media ID")]
    public string MediaId { get; set; } = string.Empty;

    [Display("Media name")]
    public string MediaName { get; set; } = string.Empty;

    [Display("Image URL")]
    public string? Url { get; set; }
}
