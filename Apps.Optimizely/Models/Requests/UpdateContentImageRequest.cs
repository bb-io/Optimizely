using Apps.Optimizely.DataSourceHandlers;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Dynamic;

namespace Apps.Optimizely.Models.Requests;

public class UpdateContentImageRequest : ContentRequest
{
    [DataSource(typeof(LanguageDataSourceHandler))]
    public string Locale { get; set; } = string.Empty;

    [Display("Image field", Description = "Single image reference on the owning page or block, for example pageImage or image.")]
    public string ImageField { get; set; } = string.Empty;

    [Display("Media ID", Description = "The new image's media ID or GUID from Upload media.")]
    [DataSource(typeof(ContentDataSourceHandler))]
    public string MediaId { get; set; } = string.Empty;
}
