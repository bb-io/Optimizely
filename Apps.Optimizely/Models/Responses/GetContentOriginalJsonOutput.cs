using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Files;

namespace Apps.Optimizely.Models.Responses;

public class GetContentOriginalJsonOutput
{
    [Display("JSON file")]
    public FileReference Content { get; set; } = default!;

    [Display("Original content ID")]
    public string ContentId { get; set; } = string.Empty;

    [Display("Locale")]
    public string Locale { get; set; } = string.Empty;
}
