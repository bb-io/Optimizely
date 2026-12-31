using Apps.Optimizely.Models.Entities;
using Blackbird.Applications.Sdk.Common;

namespace Apps.Optimizely.Models.Responses;

public class GetContentImagesOutput
{
    [Display("Images", Description = "One entry per owning content item and image field, including reused images.")]
    public List<ContentImage> Images { get; set; } = [];

    [Display("Unique media IDs", Description = "Process each image once, then update all matching image fields.")]
    public string[] UniqueMediaIds { get; set; } = [];
}
